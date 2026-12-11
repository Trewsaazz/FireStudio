using System.IO;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Tests.Features.Scripts;

public sealed class ScriptAnalyzerTests
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;

    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "fs-scripts");

    private static string At(params string[] parts) => Path.GetFullPath(Path.Combine([Folder, .. parts]));

    // Opens files from a dictionary (full path -> text); anything else is "not found".
    private static Func<string, CancellationToken, Task<TextReader>> Files(params (string Path, string Text)[] files)
    {
        var map = files.ToDictionary(file => file.Path, file => file.Text, StringComparer.OrdinalIgnoreCase);
        return (path, _) => map.TryGetValue(path, out var text)
            ? Task.FromResult<TextReader>(new StringReader(text))
            : throw new FileNotFoundException(path);
    }

    private static Task<ScriptAnalysis> Analyze(string text, bool track = false, string? baseDirectory = null,
        Func<string, CancellationToken, Task<TextReader>>? open = null) =>
        ScriptAnalyzer.AnalyzeAsync(new ScriptSource.Text(text, 0, baseDirectory), open ?? Files(), track, Token);

    [Fact]
    public async Task Counts_AMixedScript()
    {
        var analysis = await Analyze("""
            create table t (id int);
            insert into t values (1);
            insert into t values (2);
            select * from t;
            set autoddl on;
            commit;
            grant select on t to public;
            execute procedure p;
            savepoint s;
            """);

        Assert.Equal(new ScriptCounts(Statements: 9, Ddl: 2, Dml: 3, Queries: 1, Commands: 2, ChangingData: 5), analysis.Counts);
    }

    [Theory]
    [InlineData("update or insert into t values (1) matching (id)", 0, 1)]
    [InlineData("merge into t using u on t.id = u.id when matched then delete", 0, 1)]
    [InlineData("execute block as begin end", 0, 1)]
    [InlineData("with x as (select 1 from rdb$database) select * from x", 0, 0)]
    [InlineData("set generator g to 5", 1, 0)]
    [InlineData("set statistics index ix", 1, 0)]
    [InlineData("comment on table t is 'x'", 1, 0)]
    [InlineData("revoke all on t from public", 1, 0)]
    [InlineData("recreate view v as select 1 from rdb$database", 1, 0)]
    public async Task Counts_EachKindOfStatement(string sql, int ddl, int dml)
    {
        var counts = (await Analyze(sql)).Counts;

        Assert.Equal(1, counts.Statements);
        Assert.Equal(ddl, counts.Ddl);
        Assert.Equal(dml, counts.Dml);
    }

    [Fact]
    public async Task Counts_FollowInput_NestedToo()
    {
        var open = Files(
            (At("sub", "a.sql"), "insert into t values (1); input 'b.sql';"),
            (At("sub", "b.sql"), "delete from t;"));

        var analysis = await Analyze("select 1; input 'sub/a.sql'; select 2;", baseDirectory: Folder, open: open);

        Assert.Equal(new ScriptCounts(Statements: 6, Ddl: 0, Dml: 2, Queries: 2, Commands: 2, ChangingData: 2), analysis.Counts);
    }

    [Fact]
    public async Task Counts_SkipAnInputLoop_AMissingFile_AndARelativePathWithNowhereToLook()
    {
        var open = Files(
            (At("a.sql"), "select 1; input 'b.sql';"),
            (At("b.sql"), "select 2; input 'a.sql';"));

        var loop = await ScriptAnalyzer.AnalyzeAsync(new ScriptSource.File(At("a.sql")), open, false, Token);
        Assert.Equal(4, loop.Counts.Statements); // a: select, input; b: select, input (a again: skipped)

        var missing = await Analyze("input 'nope.sql'; select 1", baseDirectory: Folder);
        Assert.Equal(2, missing.Counts.Statements);

        var nowhere = await Analyze("input 'a.sql'; select 1", open: open); // No base directory.
        Assert.Equal(2, nowhere.Counts.Statements);
    }

    [Fact]
    public async Task Counts_StatementsAlreadySplit_AndAFile()
    {
        const string text = "select 1; insert into t values (1)";

        var split = await ScriptAnalyzer.AnalyzeAsync(new ScriptSource.Statements(SqlScript.Split(text), text), Files(), false, Token);
        Assert.Equal(new ScriptCounts(2, 0, 1, 1, 0, 1), split.Counts);

        var file = await ScriptAnalyzer.AnalyzeAsync(new ScriptSource.File(At("x.sql")), Files((At("x.sql"), text)), false, Token);
        Assert.Equal(new ScriptCounts(2, 0, 1, 1, 0, 1), file.Counts);
    }

    [Fact]
    public async Task NewObjects_DmlOnATableCreatedEarlier_IsFlagged_WithLines()
    {
        var analysis = await Analyze("create table t (id int);\n\ninsert into t values (1);", track: true);

        var risk = Assert.Single(analysis.DmlOnNewObjects);
        Assert.Equal(new DmlOnNewObject("T", null, 1, null, 3), risk);
    }

    [Theory]
    [InlineData("alter table t add c int; update t set c = 1")]
    [InlineData("create view v as select 1 from rdb$database; select * from v", "V")]
    [InlineData("recreate table t (id int); delete from t")]
    [InlineData("create global temporary table t (id int); insert into t values (1)")]
    [InlineData("create table \"T\" (id int); insert into t values (1)")]
    public async Task NewObjects_AreFlagged_PerKindOfDdl(string script, string expectedName = "T")
    {
        var analysis = await Analyze(script, track: true);

        Assert.Equal(expectedName, Assert.Single(analysis.DmlOnNewObjects).ObjectName);
    }

    [Theory]
    [InlineData("create table \"t\" (id int); insert into t values (1)")]              // t is T, "t" is another table
    [InlineData("create table t (id int); commit; insert into t values (1)")]         // committed in between
    [InlineData("create table t (id int); rollback; insert into t values (1)")]
    [InlineData("create table t (id int); set autoddl on; insert into t values (1)")] // AUTODDL commits it
    [InlineData("create table a (id int); create index ix on a (id)")]                 // DDL builds on DDL
    [InlineData("create procedure p as begin end; execute procedure p")]
    [InlineData("create table t (id int); connect 'x.fdb'; insert into t values (1)")] // Another database
    [InlineData("insert into t values (1); select * from t")]                          // Nothing created
    public async Task NewObjects_AreNotFlagged(string script)
    {
        Assert.Empty((await Analyze(script, track: true)).DmlOnNewObjects);
    }

    [Fact]
    public async Task NewObjects_WhileAutoDdlIsOn_AreNotRecorded_UntilItIsOffAgain()
    {
        var analysis = await Analyze(
            "set autoddl on; create table a (id int); insert into a values (1); set autoddl off; create table b (id int); insert into b values (1)",
            track: true);

        Assert.Equal("B", Assert.Single(analysis.DmlOnNewObjects).ObjectName);
    }

    [Fact]
    public async Task NewObjects_AreReportedOncePerObject()
    {
        var analysis = await Analyze("create table t (id int); insert into t values (1); insert into t values (2); select * from t", track: true);

        Assert.Single(analysis.DmlOnNewObjects);
    }

    [Fact]
    public async Task NewObjects_NotTracked_AreNotLookedFor()
    {
        Assert.Empty((await Analyze("create table t (id int); insert into t values (1)", track: false)).DmlOnNewObjects);
    }

    [Fact]
    public async Task NewObjects_RememberTheFilesTheyAreIn()
    {
        var open = Files(
            (At("main.sql"), "input 'make.sql';\ninsert into t values (1);"),
            (At("make.sql"), "-- header\ncreate table t (id int);"));

        var analysis = await ScriptAnalyzer.AnalyzeAsync(new ScriptSource.File(At("main.sql")), open, true, Token);

        Assert.Equal(new DmlOnNewObject("T", At("make.sql"), 2, At("main.sql"), 2), Assert.Single(analysis.DmlOnNewObjects));
    }

    [Fact]
    public async Task AnEmptyScript_HasNothing()
    {
        var analysis = await Analyze("  -- nothing\n", track: true);

        Assert.Equal(new ScriptCounts(0, 0, 0, 0, 0, 0), analysis.Counts);
        Assert.Empty(analysis.DmlOnNewObjects);
    }

    [Fact]
    public async Task Cancelling_StopsTheAnalysis()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ScriptAnalyzer.AnalyzeAsync(new ScriptSource.Text("select 1; select 2"), Files(), false, cancel.Token));
    }

    [Fact]
    public async Task StartAt_CountsOnlyRemainingStatements_AndRespectsTerminator()
    {
        const string sql = "create table t (id int);\nset term ^ ;\ncreate procedure p as begin end^\ninsert into t values (1)^";
        var start = sql.IndexOf("create procedure", StringComparison.Ordinal);
        var pos = new ScriptPosition([new ScriptFrame(null, start, 3, 1, "^")]);

        var analysis = await ScriptAnalyzer.AnalyzeAsync(new ScriptSource.Text(sql), Files(), trackNewObjects: true, Token, pos);

        Assert.Equal(2, analysis.Counts.Statements);
        Assert.Equal(1, analysis.Counts.Ddl);
        Assert.Equal(1, analysis.Counts.Dml);
        Assert.Empty(analysis.DmlOnNewObjects);
    }

    [Fact]
    public async Task StartAt_WithNestedInputFrame_ResumesFromInnerAndOuterFrames()
    {
        var open = Files(
            (At("main.sql"), "input 'sub.sql';\nselect 2;"),
            (At("sub.sql"), "select 1;\ninsert into a values (1);"));
        var subText = "select 1;\ninsert into a values (1);";
        var subStart = subText.IndexOf("insert", StringComparison.Ordinal);
        var mainAfterInput = "input 'sub.sql';\nselect 2;".IndexOf("select 2", StringComparison.Ordinal);
        var pos = new ScriptPosition([
            new ScriptFrame(At("main.sql"), mainAfterInput, 2, 1, ";"),
            new ScriptFrame(At("sub.sql"), subStart, 2, 1, ";"),
        ]);

        var analysis = await ScriptAnalyzer.AnalyzeAsync(new ScriptSource.File(At("main.sql")), open, trackNewObjects: false, Token, pos);

        Assert.Equal(2, analysis.Counts.Statements);
        Assert.Equal(1, analysis.Counts.Dml);
        Assert.Equal(1, analysis.Counts.Queries);
    }
}
