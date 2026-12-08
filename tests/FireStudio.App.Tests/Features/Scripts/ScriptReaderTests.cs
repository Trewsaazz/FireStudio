using System.IO;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Tests.Features.Scripts;

public sealed class ScriptReaderTests
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;

    // Every input of SqlScriptTests, and the cases a chunk boundary could get wrong: doubled quotes,
    // alternative strings, numbers with exponents, comments, SET TERM with longer terminators,
    // PSQL bodies, CRLF, and text cut off in the middle of a string or comment.
    private static readonly string[] Corpus =
    [
        "select 'a;b' from t;\n-- skip; this\nselect \"x;y\" from u /* ; */;\nselect 3 from v",
        "  select 1;\n\n-- note\nselect 2 ;",
        "create or alter procedure add_one (x integer) returns (y integer)\nas\n  declare variable step integer = 1;\nbegin\n  y = case when x is null then 0 else x + step end;\n  if (y > 10) then\n  begin\n    y = 10;\n  end\n  suspend;\nend;\nselect 1 from rdb$database;",
        "execute block as declare i int = 0; begin i = 1; end; select 1 from rdb$database",
        "recreate trigger t for orders before insert as begin new.id = 1; end",
        "create function f (x int) returns int external name 'm!f' engine udr; alter trigger t inactive; select 1 from rdb$database;",
        "set term ^ ;\ncreate procedure p as begin exit; end^\nselect 1 from rdb$database^\nset term ; ^\nselect 2 from rdb$database;",
        "select 1;\n\nselect 2;",
        "-- header\nselect 1;",
        "  -- nothing\n/* here */ ;",
        "",
        "-- only comments\n/* x */",
        "select 'it''s; fine' from t; select 2",
        "select q'{a;b}' from t; select q'[c;d]' from u; select 3",
        "select 1 --x;\n; select 2",
        "select 1;;;select 2;",
        "select 1\r\n;\r\nselect 2\r\n",
        "set term !! ; select 1!! set term ; !! select 2;",
        "set term ^^ ;\nselect 1 from a^^\nselect 2 from b^^\nset term ; ^^\nselect 3;",
        "set term $$$ ; select 1$$$ set term ; $$$ select 2;",
        "create trigger t as begin if (a) then begin b; end end; select 1;",
        "select case when 1=1 then 2 end from t; select 3;",
        "select 'unterminated",
        "select 1; select /* unterminated",
        "select 2e+5 from t; select 3.5e-2; select .5; select 0xFF;",
        "select x'0A;' ; select 2;",
        "select :p1, ? from t; select 2",
        "select 'é😀;' from x; select 2",
        "select \"a\"\"b;c\" from t; select 2;",
        "select 1 /* a; b */ ; /* c */ select 2 -- d",
        "execute block as begin end; execute block as begin begin end end; select 1",
        "create package p as begin procedure a; end; select 1;",
    ];

    public static TheoryData<int> ChunkSizes => [1, 2, 3, 7, 64, 4096];

    private static async Task<List<ScriptStatement>> ReadAll(string text, int chunkSize, string? file = null, long baseOffset = 0, int baseLine = 1, int baseColumn = 1)
    {
        using var reader = new ScriptReader(new StringReader(text), file, baseOffset, baseLine, baseColumn, chunkSize: chunkSize);
        List<ScriptStatement> statements = [];
        while (await reader.ReadAsync(Token) is { } statement)
            statements.Add(statement);
        return statements;
    }

    [Theory]
    [MemberData(nameof(ChunkSizes))]
    public async Task Reader_GivesWhatSplitGives_AtEveryChunkSize(int chunkSize)
    {
        foreach (var text in Corpus)
        {
            var expected = SqlScript.Split(text).Select(s => (s.Start, s.Text, s.Stop)).ToList();

            var actual = (await ReadAll(text, chunkSize)).Select(s => ((int)s.Start, s.Text, (int)s.Stop)).ToList();

            Assert.True(expected.SequenceEqual(actual),
                $"chunk size {chunkSize}, text: {text}{Environment.NewLine}expected: {string.Join(" | ", expected)}{Environment.NewLine}actual:   {string.Join(" | ", actual)}");
        }
    }

    [Fact]
    public async Task Line_AndColumn_AreWhereTheStatementBegins()
    {
        const string text = "select 1;\r\nselect 2;\r\n\r\n  select 3;\n-- note\n\tselect 4";

        var statements = await ReadAll(text, chunkSize: 5);

        Assert.Equal([(1, 1), (2, 1), (4, 3), (6, 2)], statements.Select(s => (s.Line, s.Column)));
    }

    [Fact]
    public async Task Line_AndColumn_StartWhereTheTextDoesInALargerSource()
    {
        const string text = "select 1;\nselect 2;";

        var statements = await ReadAll(text, chunkSize: 4, baseOffset: 1000, baseLine: 10, baseColumn: 5);

        Assert.Equal([(10, 5), (11, 1)], statements.Select(s => (s.Line, s.Column)));
        Assert.Equal([1000L, 1010L], statements.Select(s => s.Start));
        Assert.Equal([1009L, 1019L], statements.Select(s => s.Stop));
    }

    [Fact]
    public async Task EveryStatement_CarriesItsFile()
    {
        var statements = await ReadAll("select 1; select 2", chunkSize: 3, file: "C:\\scripts\\a.sql");

        Assert.All(statements, s => Assert.Equal("C:\\scripts\\a.sql", s.File));
        Assert.Null((await ReadAll("select 1", chunkSize: 3)).Single().File);
    }

    [Fact]
    public async Task Terminator_AndPosition_FollowTheStatementsRead()
    {
        const string text = "select 1; set term ^ ; select 2^ select 3^ set term ; ^ select 4;";
        using var reader = new ScriptReader(new StringReader(text), chunkSize: 6);

        Assert.Equal(";", reader.Terminator);
        Assert.Equal(0, reader.Position);

        var one = await reader.ReadAsync(Token);
        Assert.Equal("select 1", one!.Text);
        Assert.Equal(";", reader.Terminator);
        Assert.Equal(one.Stop, reader.Position);

        var two = await reader.ReadAsync(Token); // SET TERM was applied on the way.
        Assert.Equal("select 2", two!.Text);
        Assert.Equal("^", reader.Terminator);
        Assert.Equal(text.IndexOf("select 2^", StringComparison.Ordinal) + "select 2^".Length, reader.Position);

        Assert.Equal("select 3", (await reader.ReadAsync(Token))!.Text);
        Assert.Equal("^", reader.Terminator);

        var four = await reader.ReadAsync(Token);
        Assert.Equal("select 4", four!.Text);
        Assert.Equal(";", reader.Terminator);
        Assert.Equal(text.Length, reader.Position);

        Assert.Null(await reader.ReadAsync(Token));
        Assert.Null(await reader.ReadAsync(Token)); // And stays at the end.
    }

    [Fact]
    public async Task ABaseTerminator_IsWhereReadingStarts()
    {
        using var reader = new ScriptReader(new StringReader("select 1; select 2^ select 3"), terminator: "^", chunkSize: 4);

        Assert.Equal(["select 1; select 2", "select 3"], await ReadTexts(reader));
    }

    private static async Task<List<string>> ReadTexts(ScriptReader reader)
    {
        List<string> texts = [];
        while (await reader.ReadAsync(Token) is { } statement)
            texts.Add(statement.Text);
        return texts;
    }

    [Fact]
    public async Task AStatementLongerThanTheChunk_IsReadWhole()
    {
        var value = new string('x', 300_000);
        var text = $"insert into t values ('{value}'); select 2;";

        var statements = await ReadAll(text, chunkSize: 1000);

        Assert.Equal([$"insert into t values ('{value}')", "select 2"], statements.Select(s => s.Text));
    }

    [Fact]
    public async Task Memory_StaysFlat_InTheSizeOfTheScript()
    {
        const int count = 200_000;
        using var reader = new ScriptReader(new GeneratedScript(count), chunkSize: 64 * 1024);

        var read = 0;
        string? last = null;
        while (await reader.ReadAsync(Token) is { } statement)
        {
            read++;
            last = statement.Text;
        }

        Assert.Equal(count, read);
        Assert.Equal($"insert into t values ({count - 1})", last);
        // A chunk, plus the unread rest of the one before (a statement and a few characters).
        Assert.True(reader.MaxBufferLength <= 64 * 1024 + 200, $"the buffer held {reader.MaxBufferLength} characters");
    }

    [Fact]
    public async Task Cancelling_StopsTheRead()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        using var reader = new ScriptReader(new StringReader("select 1; select 2"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await reader.ReadAsync(cancel.Token));
    }

    [Fact]
    public void Dispose_DisposesTheTextReader()
    {
        var text = new TrackingReader();

        new ScriptReader(text).Dispose();

        Assert.True(text.IsDisposed);
    }

    [Fact]
    public void AChunkSizeBelowOne_IsRefused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScriptReader(new StringReader(""), chunkSize: 0));

    // "insert into t values (n);\n" for n in 0..count-1, made as it is read: never a big string.
    private sealed class GeneratedScript(int count) : TextReader
    {
        private int _next;
        private string _pending = string.Empty;
        private int _pendingAt;

        public override int Read(char[] buffer, int index, int count1)
        {
            var written = 0;
            while (written < count1)
            {
                if (_pendingAt == _pending.Length)
                {
                    if (_next == count)
                        break;
                    _pending = $"insert into t values ({_next++});\n";
                    _pendingAt = 0;
                }
                var take = Math.Min(count1 - written, _pending.Length - _pendingAt);
                _pending.CopyTo(_pendingAt, buffer, index + written, take);
                _pendingAt += take;
                written += take;
            }
            return written;
        }
    }

    private sealed class TrackingReader : StringReader
    {
        public TrackingReader() : base(string.Empty) { }

        public bool IsDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }
}
