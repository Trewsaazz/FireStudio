using FireStudio.App.Features.SqlEditor;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.SqlEditor;

// One checking pass over a SQL text: what gets prepared, in which order, and where problems show.
public sealed class SqlCheckerTests
{
    private readonly List<string> _prepared = [];

    // Answers for statements that start with a given text; anything else prepares cleanly.
    private readonly Dictionary<string, SqlProblem> _answers = [];

    private readonly SqlChecker _checker = new();

    private static SqlProblem Problem(SqlProblemKind kind, int line = 0, int column = 0, string message = "Token unknown") =>
        new() { Kind = kind, Line = line, Column = column, Message = message, SqlCode = kind == SqlProblemKind.Syntax ? -104 : -204 };

    private Task<SqlCheckResult?> PassAsync(string text, int caret = 0, bool ddlInTransaction = false) =>
        _checker.CheckAsync(text, caret, ddlInTransaction, (sql, _) =>
        {
            _prepared.Add(sql);
            return Task.FromResult<SqlProblem?>(_answers.FirstOrDefault(answer => sql.StartsWith(answer.Key, StringComparison.Ordinal)).Value);
        }, TestContext.Current.CancellationToken);

    [Fact]
    public async Task AValidScript_HasNoProblems_AndEachStatementIsPreparedOnce()
    {
        const string text = "select 1 from rdb$database;\nselect 2 from rdb$database;";

        var first = await PassAsync(text);
        var second = await PassAsync(text + "\n");

        Assert.Empty(first!.Problems);
        Assert.True(first.IsComplete);
        Assert.Empty(second!.Problems);
        Assert.Equal(["select 1 from rdb$database", "select 2 from rdb$database"], _prepared);
    }

    [Fact]
    public async Task ASyntaxError_UnderlinesTheTokenFirebirdNames()
    {
        const string text = "select 1 from rdb$database;\nselect 2\n  form rdb$database;";
        _answers["select 2"] = Problem(SqlProblemKind.Syntax, line: 2, column: 3,
            message: "Dynamic SQL Error\nSQL error code = -104\nToken unknown - line 2, column 3\nform");

        var problem = Assert.Single((await PassAsync(text))!.Problems);

        Assert.Equal(text.IndexOf("form", StringComparison.Ordinal), problem.Start);
        Assert.Equal(4, problem.Length);
        Assert.Equal("Token unknown - line 2, column 3\nform", problem.Message);
        Assert.Equal(SqlProblemKind.Syntax, problem.Kind);
        Assert.Equal(text.IndexOf("select 2", StringComparison.Ordinal), problem.StatementStart);
    }

    [Fact]
    public async Task AProblemWithoutAPosition_UnderlinesTheStatementsFirstWord()
    {
        const string text = "  execute procedure nowhere";
        _answers["execute"] = Problem(SqlProblemKind.UnknownObject);

        var problem = Assert.Single((await PassAsync(text))!.Problems);

        Assert.Equal(2, problem.Start);
        Assert.Equal("execute".Length, problem.Length);
    }

    [Fact]
    public async Task Positions_AreUtf8Columns()
    {
        const string text = "select 'é😀' as a, nope from rdb$database";
        _answers["select"] = Problem(SqlProblemKind.UnknownObject, line: 1, column: 23);

        var problem = Assert.Single((await PassAsync(text))!.Problems);

        Assert.Equal(text.IndexOf("nope", StringComparison.Ordinal), problem.Start);
    }

    [Fact]
    public async Task AfterDdlInTheScript_UnknownObjectsAreNotShown_ButSyntaxErrorsAre()
    {
        const string text = "select * from early;\ncreate table t (i int);\ninsert into t values (1);\nselec 1";
        _answers["select * from early"] = Problem(SqlProblemKind.UnknownObject, 1, 15);
        _answers["insert"] = Problem(SqlProblemKind.UnknownObject, 1, 13);
        _answers["selec"] = Problem(SqlProblemKind.Syntax, 1, 1);

        var problems = (await PassAsync(text))!.Problems;

        Assert.Equal([text.IndexOf("early", StringComparison.Ordinal), text.IndexOf("selec 1", StringComparison.Ordinal)],
            problems.Select(problem => problem.Start));
    }

    [Fact]
    public async Task DdlRunInTheTabsOpenTransaction_HidesUnknownObjectsEverywhere()
    {
        _answers["select"] = Problem(SqlProblemKind.UnknownObject, 1, 15);

        var problems = (await PassAsync("select * from made_in_this_transaction", ddlInTransaction: true))!.Problems;

        Assert.Empty(problems);
    }

    [Theory]
    [InlineData("commit")]
    [InlineData("rollback work")]
    [InlineData("set transaction snapshot")]
    [InlineData("set sql dialect 3")]
    [InlineData("set names utf8")]
    [InlineData("set autoddl on")]
    [InlineData("set stats on")]
    [InlineData("set time on")]
    [InlineData("show tables")]
    [InlineData("input 'other.sql'")]
    [InlineData("output 'result.txt'")]
    [InlineData("connect 'other.fdb'")]
    [InlineData("create database 'new.fdb'")]
    [InlineData("drop database")]
    public async Task ClientAndTransactionStatements_AreNeverPrepared(string statement)
    {
        await PassAsync(statement);

        Assert.Empty(_prepared);
    }

    [Theory]
    [InlineData("set generator g to 5")]
    [InlineData("set statistics index ix_orders")]
    [InlineData("set time zone 'UTC'")]
    [InlineData("savepoint s1")]
    public async Task SetStatementsTheServerKnows_AreChecked(string statement)
    {
        await PassAsync(statement);

        Assert.Equal([statement], _prepared);
    }

    [Fact]
    public async Task TheStatementAtTheCaret_IsCheckedFirst_ThenOutward()
    {
        const string text = "select 1 from a;\nselect 2 from a;\nselect 3 from a;\nselect 4 from a;\nselect 5 from a;";

        await PassAsync(text, caret: text.IndexOf("select 3", StringComparison.Ordinal) + 3);

        Assert.Equal(["3", "2", "4", "1", "5"], _prepared.Select(sql => sql["select ".Length..][..1]));
    }

    [Fact]
    public async Task APass_PreparesAtMost100Statements_AndTheNextPassGoesOn()
    {
        var text = string.Join(";\n", Enumerable.Range(1, 105).Select(i => $"select {i} from rdb$database"));

        var first = await PassAsync(text);
        Assert.Equal(SqlChecker.MaxPreparesPerPass, _prepared.Count);
        Assert.False(first!.IsComplete);

        var second = await PassAsync(text);
        Assert.Equal(105, _prepared.Count);
        Assert.True(second!.IsComplete);
    }

    [Fact]
    public async Task ACancelledPass_StopsBetweenPrepares_AndReturnsNothing()
    {
        using var cancel = new CancellationTokenSource();
        var text = "select 1 from a;\nselect 2 from a;\nselect 3 from a";

        var result = await _checker.CheckAsync(text, 0, false, (sql, _) =>
        {
            _prepared.Add(sql);
            cancel.Cancel();
            return Task.FromResult<SqlProblem?>(null);
        }, cancel.Token);

        Assert.Null(result);
        Assert.Single(_prepared);
    }

    [Fact]
    public async Task VeryLongStatementsAndTexts_AreNotChecked()
    {
        var longStatement = "select '" + new string('x', SqlChecker.MaxStatementLength) + "' from rdb$database";
        await PassAsync(longStatement + ";\nselect 1 from rdb$database");
        Assert.Equal(["select 1 from rdb$database"], _prepared);

        _prepared.Clear();
        var huge = string.Concat(Enumerable.Repeat("select 1 from rdb$database;\n", SqlChecker.MaxTextLength / 20));
        var result = await PassAsync(huge);
        Assert.Empty(_prepared);
        Assert.Empty(result!.Problems);
    }

    [Fact]
    public async Task Forget_PreparesEverythingAgain()
    {
        const string text = "select 1 from rdb$database";
        await PassAsync(text);

        _checker.Forget();
        await PassAsync(text);

        Assert.Equal(2, _prepared.Count);
    }
}
