using System.Globalization;
using System.IO;
using System.Text;
using FireStudio.App.Connections;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Scripts;

// OUTPUT and file-run failure handling, on the fake host and fake sessions.
public sealed class ScriptRunnerOutputTests
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;
    private static readonly string Folder = Path.GetTempPath();

    private static QueryResultData Rows(int count, bool truncated = false) => new()
    {
        Columns = [new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer }],
        Rows = Enumerable.Range(1, count).Select(i => new object?[] { (long)i }).ToList(),
        Truncated = truncated,
        StatementType = ResultStatementType.Select,
    };

    private static (FakeSession Session, SessionScriptConnection Connection) MakeConnection()
    {
        var session = new FakeSession { Query = (sql, _) => sql.StartsWith("select", StringComparison.Ordinal) ? Rows(1) : FakeSession.DefaultQueryResult(sql) };
        return (session, new SessionScriptConnection(session, "main.fdb", isProduction: false, ownsSession: false));
    }

    private static ScriptOptions Each(ScriptOnError onError = ScriptOnError.Stop) =>
        new() { Mode = ScriptMode.EachStatement, OnError = onError, WarnDmlOnNewObjects = false };

    private sealed class ThrowingWriter : StringWriter
    {
        public bool Disposed { get; private set; }

        public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default) =>
            Task.FromException(new IOException("disk full"));

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    // Cancels the run as soon as the first line is written.
    private sealed class CancellingWriter(CancellationTokenSource source) : StringWriter
    {
        public bool Disposed { get; private set; }

        public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            source.Cancel();
            return base.WriteLineAsync(buffer, CancellationToken.None);
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    // Serves its text, then fails like a disk that went away.
    private sealed class FailingReader(string text) : TextReader
    {
        private int _position;

        public override int Read(Span<char> buffer)
        {
            if (_position >= text.Length)
                throw new IOException("read error");
            var count = Math.Min(buffer.Length, text.Length - _position);
            text.AsSpan(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Read(buffer.Span));
    }

    [Fact]
    public async Task OutputWriteFailure_StopsTheRun_AndDoesNotReplayTheStatement()
    {
        var (session, connection) = MakeConnection();
        var path = Path.GetFullPath("o.csv", Folder);
        var writer = new ThrowingWriter();
        var host = new FakeScriptHost { OutputFactory = _ => writer };
        var runner = new ScriptRunner(host, Each());

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("output o.csv; select 1; select 2;", BaseDirectory: Folder), null, Token);

        Assert.Equal(ScriptRunEnd.Stopped, outcome.End);
        Assert.Null(outcome.ContinueAt);
        Assert.Equal(["select 1"], session.ExecutedSql);
        Assert.Contains(runner.Log, e => e.Status == ScriptEntryStatus.Failed &&
            e.Message == string.Format(CultureInfo.CurrentCulture, Strings.Script_OutputFailed, path, "disk full"));
        Assert.True(writer.Disposed);
    }

    [Theory]
    [InlineData("root.sql")]
    [InlineData("ROOT.SQL")]
    [InlineData("sub\\..\\root.sql")]
    public async Task Output_NamingTheRunningFile_IsRefused_InAnySpelling(string spelling)
    {
        var (_, connection) = MakeConnection();
        var root = Path.GetFullPath("root.sql", Folder);
        var host = new FakeScriptHost();
        host.Files[root] = $"output '{spelling}'; select 1;";
        var runner = new ScriptRunner(host, Each());

        var outcome = await runner.RunAsync(connection, new ScriptSource.File(root), null, Token);

        Assert.Equal(ScriptRunEnd.Stopped, outcome.End);
        Assert.Equal(Strings.Script_OutputIsInput, outcome.FirstFailure?.Message);
        Assert.Empty(host.Outputs);
    }

    [Fact]
    public async Task Output_ReplacementDeclined_FailsTheStatement()
    {
        var (_, connection) = MakeConnection();
        var runner = new ScriptRunner(new FakeScriptHost { OutputDeclined = true }, Each());

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("output o.csv; select 1;", BaseDirectory: Folder), null, Token);

        Assert.Equal(ScriptRunEnd.Stopped, outcome.End);
        Assert.Equal(Strings.Script_OutputDeclined, outcome.FirstFailure?.Message);
    }

    [Fact]
    public async Task Output_OpenFailure_FailsTheStatementWithTheReason()
    {
        var (_, connection) = MakeConnection();
        var host = new FakeScriptHost { OutputOpenFailure = new IOException("access denied") };
        var runner = new ScriptRunner(host, Each());

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("output o.csv; select 1;", BaseDirectory: Folder), null, Token);

        Assert.Equal("access denied", outcome.FirstFailure?.Message);
    }

    [Fact]
    public async Task Output_RelativePathWithoutBaseDirectory_Fails()
    {
        var (_, connection) = MakeConnection();
        var runner = new ScriptRunner(new FakeScriptHost(), Each());

        var outcome = await runner.RunAsync(connection, new ScriptSource.Text("output rel.csv; select 1;"), null, Token);

        Assert.Equal(Strings.Script_OutputNeedsBase, outcome.FirstFailure?.Message);
    }

    [Fact]
    public async Task CommitFailureOnTheConnection_LeavesTheOutcomeUnknown_AndClearsContinue()
    {
        var session = new FakeSession
        {
            TransactionCommitFailure = new CoreException("connection lost", CoreErrorKind.Connection),
        };
        var connection = new SessionScriptConnection(session, "main.fdb", isProduction: false, ownsSession: false);
        var runner = new ScriptRunner(new FakeScriptHost(),
            new ScriptOptions { Mode = ScriptMode.OneTransaction, AtEnd = ScriptAtEnd.CommitIfNoErrors, WarnDmlOnNewObjects = false });

        var outcome = await runner.RunAsync(connection, new ScriptSource.Text("insert into t values (1);"), null, Token);

        Assert.Equal(ScriptEndAction.Unknown, outcome.EndAction);
        Assert.Null(outcome.ContinueAt);
        Assert.False(session.LastTransaction!.Committed);
    }

    [Fact]
    public async Task ReadFailureBetweenStatements_StopsAndSettlesTheTransaction()
    {
        var session = new FakeSession();
        var connection = new SessionScriptConnection(session, "main.fdb", isProduction: false, ownsSession: false);
        var root = Path.GetFullPath("big.sql", Folder);
        // More than one read chunk, so the failure comes after statements have run.
        var text = string.Concat(Enumerable.Repeat("insert into t values (1);\n", 6000));
        // A failure means CommitIfNoErrors asks what to do with the open transaction; here: roll back.
        var host = new FakeScriptHost
        {
            InputFactory = path => path == root ? new FailingReader(text) : null,
            DefaultEndChoice = EndChoice.Rollback,
        };
        var runner = new ScriptRunner(host,
            new ScriptOptions { Mode = ScriptMode.OneTransaction, AtEnd = ScriptAtEnd.CommitIfNoErrors, WarnDmlOnNewObjects = false });

        var outcome = await runner.RunAsync(connection, new ScriptSource.File(root), null, Token);

        Assert.Equal(ScriptRunEnd.Stopped, outcome.End);
        Assert.Equal("read error", outcome.FirstFailure?.Message);
        Assert.True(outcome.Completed > 0);
        Assert.Equal(1, Assert.Single(host.EndQuestions).Failures);
        Assert.Equal(ScriptEndAction.RolledBack, outcome.EndAction);
        Assert.True(session.LastTransaction!.RolledBack);
        Assert.False(session.LastTransaction.Committed);
        Assert.Null(outcome.ContinueAt);
    }

    [Fact]
    public async Task CancelledWhileStreamingOutput_EndsCancelled_AndClosesWriterAndCursor()
    {
        var (session, connection) = MakeConnection();
        session.Query = (sql, _) => Rows(2, truncated: true);
        session.MoreRows = _ => [[3L], [4L]];
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var writer = new CancellingWriter(cancel);
        var runner = new ScriptRunner(new FakeScriptHost { OutputFactory = _ => writer }, Each());

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("output o.csv; select 1; select 2;", BaseDirectory: Folder), null, cancel.Token);

        Assert.Equal(ScriptRunEnd.Cancelled, outcome.End);
        Assert.True(writer.Disposed);
        Assert.Equal(1, Assert.Single(session.Cursors).DisposeCount);
        Assert.Equal(["select 1"], session.ExecutedSql);
    }

    // ---- ScriptOutput formatting ----

    private static async Task<string[]> WriteAsync(object?[] row, params string[] columns)
    {
        var data = new QueryResultData
        {
            Columns = columns.Select(name => new ResultColumn { Name = name }).ToList(),
            Rows = [row],
        };
        using var cursor = new FakeQueryCursor(data, []);
        var writer = new StringWriter { NewLine = "\n" };
        await ScriptOutput.WriteAsync(writer, cursor, Token);
        return writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public async Task Output_Null_LiteralNullText_AndEmptyString_AreDistinct()
    {
        var lines = await WriteAsync([null, "NULL", ""], "A", "B", "C");

        Assert.Equal(["A,B,C", "NULL,\"NULL\",\"\""], lines);
    }

    [Fact]
    public async Task Output_QuotesCommasQuotesAndNewlines()
    {
        var lines = await WriteAsync(["a,b", "say \"hi\"", "x\ny"], "A", "B", "C");

        Assert.Equal("\"a,b\",\"say \"\"hi\"\"\",\"x", lines[1]);
        Assert.Equal("y\"", lines[2]);
    }

    [Fact]
    public async Task Output_FormatsBinaryNumbersAndDatesInvariantly()
    {
        using var culture = new CultureScope("de-DE");
        var instant = new DateTime(2026, 12, 11, 8, 30, 0, DateTimeKind.Unspecified);

        var lines = await WriteAsync([new byte[] { 0xDE, 0xAD }, 1234.5m, instant], "BIN", "NUM", "WHEN");

        Assert.Equal("DEAD,1234.5," + instant.ToString("O", CultureInfo.InvariantCulture), lines[1]);
    }
}
