using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Scripts;

[Collection(nameof(CoreRuntimeTests))]
public sealed class ScriptRunnerDatabaseTests : IDisposable
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"firestudio-script-e2e-{Guid.NewGuid():N}");
    private readonly List<SessionScriptConnection> _connections = [];
    private readonly FirebirdConnector _connector = new();

    public ScriptRunnerDatabaseTests()
    {
        Directory.CreateDirectory(_tempDir);
        CoreRuntime.Initialize((_, _, _) => { });
    }

    public void Dispose()
    {
        foreach (var connection in _connections)
            connection.Dispose();
        CoreRuntime.Shutdown();
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    private string TempDb(string name = "main.fdb") => Path.Combine(_tempDir, name);

    private static ConnectionSettings SettingsFor(string path, string user = "SYSDBA", string charset = "UTF8") => new()
    {
        Database = path,
        User = user,
        Charset = charset,
    };

    private async Task<SessionScriptConnection> OpenEngineAsync(bool engine12, string name = "main.fdb")
    {
        var path = TempDb(name);
        IDatabaseSession session;
        if (engine12)
        {
            var fixture = Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb");
            File.Copy(fixture, path, overwrite: true);
            session = await _connector.ConnectAsync(SettingsFor(path), Token);
        }
        else
        {
            session = await _connector.CreateDatabaseAsync(SettingsFor(path), 16384, null, Token);
        }

        var connection = new SessionScriptConnection(session, Path.GetFileName(path), isProduction: false, ownsSession: true);
        _connections.Add(connection);
        return connection;
    }

    // Minimal IScriptHost backed by real FirebirdConnector and real disk files.
    private sealed class RealScriptHost(
        FirebirdConnector connector,
        List<SessionScriptConnection> connections,
        Func<ScriptConnectRequest, Task<IScriptConnection?>>? onConnect = null,
        Func<ScriptCreateRequest, Task<IScriptConnection?>>? onCreate = null) : IScriptHost
    {
        public OneTransactionChoice OneTransactionAnswer { get; set; } = OneTransactionChoice.RunAnyway;
        public Queue<ErrorDecision> ErrorDecisions { get; } = new();
        public List<ScriptLogEntry> Entries { get; } = [];

        public Task<bool> ConfirmProductionRunAsync(IScriptConnection connection, ScriptAnalysis analysis, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> ConfirmProductionCommitAsync(IScriptConnection connection, CancellationToken ct) => Task.FromResult(true);
        public Task<OneTransactionChoice> ConfirmOneTransactionAsync(IReadOnlyList<DmlOnNewObject> risks, CancellationToken ct) => Task.FromResult(OneTransactionAnswer);
        public Task<ErrorDecision> DecideOnErrorAsync(ScriptLogEntry failure, CancellationToken ct) =>
            Task.FromResult(ErrorDecisions.Count > 0 ? ErrorDecisions.Dequeue() : new ErrorDecision.Stop());
        public Task<EndChoice?> ChooseAtEndAsync(IScriptConnection connection, int failures, bool allowLeaveOpen, CancellationToken ct) =>
            Task.FromResult<EndChoice?>(EndChoice.Rollback);

        public async Task<IScriptConnection?> ConnectAsync(ScriptConnectRequest request, CancellationToken ct)
        {
            if (onConnect is not null)
                return await onConnect(request);
            var session = await connector.ConnectAsync(new ConnectionSettings
            {
                Host = request.Location.Host,
                Port = request.Location.Port,
                Database = request.Location.Database,
                User = request.User ?? "SYSDBA",
                Password = request.Password,
                Role = request.Role,
                Charset = request.Charset,
            }, ct);
            var conn = new SessionScriptConnection(session, Path.GetFileName(request.Location.Database), false, ownsSession: true);
            connections.Add(conn);
            return conn;
        }

        public async Task<IScriptConnection?> CreateDatabaseAsync(ScriptCreateRequest request, CancellationToken ct)
        {
            if (onCreate is not null)
                return await onCreate(request);
            var session = await connector.CreateDatabaseAsync(new ConnectionSettings
            {
                Host = request.Location.Host,
                Port = request.Location.Port,
                Database = request.Location.Database,
                User = request.User ?? "SYSDBA",
                Password = request.Password,
                Role = request.Role,
                Charset = request.Charset,
            }, request.PageSize, request.DefaultCharset, ct);
            var conn = new SessionScriptConnection(session, Path.GetFileName(request.Location.Database), false, ownsSession: true);
            connections.Add(conn);
            return conn;
        }

        public async Task<bool> DropDatabaseAsync(IScriptConnection connection, CancellationToken ct)
        {
            var sessionConn = (SessionScriptConnection)connection;
            // Drop through a dedicated check? SessionScriptConnection wraps IDatabaseSession; expose drop via re-opening or direct field?
            // Use the session stored in connections or pass session directly. Wait: SessionScriptConnection doesn't expose IDatabaseSession,
            // so tests that drop pass a host or disconnect + drop via session!
            throw new NotSupportedException("Use a host that holds the session for DropDatabaseAsync.");
        }

        public Task<TextWriter?> OpenOutputAsync(string fullPath, CancellationToken ct) =>
            Task.FromResult<TextWriter?>(File.CreateText(fullPath));

        public Task<TextReader> OpenInputAsync(string fullPath, CancellationToken ct) =>
            Task.FromResult<TextReader>(new StreamReader(fullPath));

        public void OnStatement(ScriptLogEntry entry) => Entries.Add(entry);
        public void OnResult(ScriptResultSet result) { }
        public void OnProgress(ScriptProgress progress) { }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IsqlCompatible_CreatesInsertsSelects_AndAnotherSessionSeesTheRow(bool engine12)
    {
        var conn = await OpenEngineAsync(engine12);
        var host = new RealScriptHost(_connector, _connections);
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.IsqlCompatible, AtEnd = ScriptAtEnd.CommitIfNoErrors });

        var outcome = await runner.RunAsync(conn,
            new ScriptSource.Text("create table t (id int); insert into t values (1); select id from t;"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome.End);
        Assert.Equal(3, outcome.Completed);
        Assert.Equal(0, outcome.Failed);
        Assert.Equal(1, Convert.ToInt32(Assert.Single(outcome.LastRows!.Rows)[0]));
        Assert.Equal(ScriptEndAction.Committed, outcome.EndAction);

        using var verify = await _connector.ConnectAsync(SettingsFor(TempDb()), Token);
        var rows = (await verify.ExecuteAsync("select id from t", cancellationToken: Token)).Rows;
        Assert.Equal(1, Convert.ToInt32(Assert.Single(rows)[0]));
    }

    [Fact]
    public async Task FileOutput_DrainsCursorAcrossPreviewPages()
    {
        var connection = await OpenEngineAsync(false);
        var path = Path.Combine(_tempDir, "output.sql");
        await File.WriteAllTextAsync(path, "output rows.csv; select 1 as id from rdb$database union all select 2 from rdb$database order by 1; output;", Token);
        var runner = new ScriptRunner(new RealScriptHost(_connector, _connections), new ScriptOptions { RowsPerResult = 1 });
        var result = await runner.RunAsync(connection, new ScriptSource.File(path), null, Token);
        Assert.Equal(0, result.Failed);
        Assert.Equal(new[] { "ID", "1", "2" }, await File.ReadAllLinesAsync(Path.Combine(_tempDir, "rows.csv"), Token));
    }

    [Fact]
    public async Task FileRun_EmbeddedInsertBenchmark()
    {
        const int rows = 5000;
        var connection = await OpenEngineAsync(false);
        var host = new RealScriptHost(_connector, _connections);
        var options = new ScriptOptions { Mode = ScriptMode.OneTransaction, WarnDmlOnNewObjects = false, OnError = ScriptOnError.Stop };
        var setup = new ScriptRunner(host, options);
        var ddl = await setup.RunAsync(connection, new ScriptSource.Text("create table bench (id integer primary key);"), null, Token);
        Assert.Equal(0, ddl.Failed);
        var path = Path.Combine(_tempDir, "benchmark.sql");
        await File.WriteAllLinesAsync(path, Enumerable.Range(1, rows).Select(i => $"insert into bench values ({i});"), Token);
        var source = new ScriptSource.File(path, AnalyzeBeforeRun: true);
        var runner = new ScriptRunner(host, options);
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var result = await runner.RunAsync(connection, source, null, Token);
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        Assert.Equal(0, result.Failed);
        using var verify = await _connector.ConnectAsync(SettingsFor(TempDb()), Token);
        var actual = (await verify.ExecuteAsync("select count(*) from bench", cancellationToken: Token)).Rows.Single();
        Assert.Equal(rows, Convert.ToInt32(actual[0]));
        var rate = rows / result.Elapsed.TotalSeconds;
        var report = $"HEADLESS {rows} inserts; {new FileInfo(path).Length} bytes; analysis + execution + commit {result.Elapsed.TotalSeconds:F3} s; " +
            $"{rate:F0} inserts/s; allocated {allocated} bytes ({allocated / rows} per insert)";
        TestContext.Current.TestOutputHelper!.WriteLine(report);
        // Opt-in gate (Release only, quiet machine): FIRESTUDIO_BENCHMARK_MIN_RATE=2000.
        if (double.TryParse(Environment.GetEnvironmentVariable("FIRESTUDIO_BENCHMARK_MIN_RATE"), out var minimum))
            Assert.True(rate >= minimum, report);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task FileRun_NestedFailure_PreservesCommittedWork(bool engine12, bool leaveOpen)
    {
        var connection = await OpenEngineAsync(engine12);
        var root = Path.Combine(_tempDir, "root.sql");
        var child = Path.Combine(_tempDir, "child.sql");
        await File.WriteAllTextAsync(root,
            "create table file_rows (id int primary key); insert into file_rows values (1); commit; input child.sql;", Token);
        await File.WriteAllTextAsync(child,
            "insert into file_rows values (2);\ninsert into file_rows values (1);", Token);

        var runner = new ScriptRunner(new RealScriptHost(_connector, _connections),
            new ScriptOptions
            {
                OnError = ScriptOnError.Stop,
                AtEnd = leaveOpen ? ScriptAtEnd.LeaveOpen : ScriptAtEnd.CommitIfNoErrors,
            });
        var outcome = await runner.RunAsync(connection, new ScriptSource.File(root), null, Token);

        Assert.Equal(ScriptRunEnd.Stopped, outcome.End);
        Assert.Equal(child, outcome.FirstFailure?.Statement?.File);
        Assert.Equal(2, outcome.FirstFailure?.Statement?.Line);
        Assert.Equal(leaveOpen ? ScriptEndAction.LeftOpen : ScriptEndAction.RolledBack, outcome.EndAction);
        Assert.Equal(leaveOpen, connection.InTransaction);
        using var verify = await _connector.ConnectAsync(SettingsFor(TempDb()), Token);
        var rows = (await verify.ExecuteAsync("select id from file_rows", cancellationToken: Token)).Rows;
        Assert.Equal(1, Convert.ToInt32(Assert.Single(rows)[0]));
        if (leaveOpen)
        {
            await connection.CommitAsync(false, Token);
            var committed = (await verify.ExecuteAsync("select id from file_rows order by id", cancellationToken: Token)).Rows;
            Assert.Equal(new[] { 1, 2 }, committed.Select(row => Convert.ToInt32(row[0])));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneTransaction_DmlOnNewTable_FailsWith335544580_AndSucceedsWhenSwitched(bool engine12)
    {
        var conn1 = await OpenEngineAsync(engine12, "one1.fdb");
        var host1 = new RealScriptHost(_connector, _connections) { OneTransactionAnswer = OneTransactionChoice.RunAnyway };
        var runner1 = new ScriptRunner(host1, new ScriptOptions
        {
            Mode = ScriptMode.OneTransaction,
            OnError = ScriptOnError.Stop,
            WarnDmlOnNewObjects = true,
        });

        var outcome1 = await runner1.RunAsync(conn1,
            new ScriptSource.Text("create table t (id int); insert into t values (1);"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Stopped, outcome1.End);
        Assert.Contains(335544580L, outcome1.FirstFailure!.Error!.GdsCodes);

        var conn2 = await OpenEngineAsync(engine12, "one2.fdb");
        var host2 = new RealScriptHost(_connector, _connections) { OneTransactionAnswer = OneTransactionChoice.UseIsqlCompatible };
        var runner2 = new ScriptRunner(host2, new ScriptOptions
        {
            Mode = ScriptMode.OneTransaction,
            OnError = ScriptOnError.Stop,
            WarnDmlOnNewObjects = true,
        });

        var outcome2 = await runner2.RunAsync(conn2,
            new ScriptSource.Text("create table t (id int); insert into t values (1);"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome2.End);
        Assert.Equal(2, outcome2.Completed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HarmlessDrops_AreIgnoredWhenEnabled_AndFailWhenDisabled(bool engine12)
    {
        const string drops = "drop table no_such; drop view no_such; drop procedure no_such; drop generator no_such;";

        var conn1 = await OpenEngineAsync(engine12, "drop1.fdb");
        var runner1 = new ScriptRunner(new RealScriptHost(_connector, _connections), new ScriptOptions
        {
            Mode = ScriptMode.IsqlCompatible,
            IgnoreHarmlessErrors = true,
            OnError = ScriptOnError.Continue,
        });
        var outcome1 = await runner1.RunAsync(conn1, new ScriptSource.Text(drops), null, Token);

        Assert.Equal(0, outcome1.Failed);
        Assert.Equal(4, outcome1.Completed);
        Assert.All(runner1.Log, e => Assert.Equal(ScriptEntryStatus.Ignored, e.Status));

        var conn2 = await OpenEngineAsync(engine12, "drop2.fdb");
        var runner2 = new ScriptRunner(new RealScriptHost(_connector, _connections), new ScriptOptions
        {
            Mode = ScriptMode.IsqlCompatible,
            IgnoreHarmlessErrors = false,
            OnError = ScriptOnError.Continue,
        });
        var outcome2 = await runner2.RunAsync(conn2, new ScriptSource.Text(drops), null, Token);

        Assert.Equal(4, outcome2.Failed);
        Assert.All(runner2.Log, e => Assert.Equal(ScriptEntryStatus.Failed, e.Status));
    }

    [Fact]
    public async Task Pause_DuplicateKey_RetrySucceeds_AndEarlierWorkRemains()
    {
        var conn = await OpenEngineAsync(engine12: false);
        var host = new RealScriptHost(_connector, _connections);
        host.ErrorDecisions.Enqueue(new ErrorDecision.Retry("insert into t values (2)"));
        var runner = new ScriptRunner(host, new ScriptOptions
        {
            Mode = ScriptMode.IsqlCompatible,
            OnError = ScriptOnError.Pause,
            AtEnd = ScriptAtEnd.CommitIfNoErrors,
        });

        var outcome = await runner.RunAsync(conn,
            new ScriptSource.Text("create table t (id int primary key); insert into t values (1); insert into t values (1);"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome.End);
        Assert.Equal(0, outcome.Failed);
        Assert.Equal(ScriptEndAction.Committed, outcome.EndAction);

        using var verify = await _connector.ConnectAsync(SettingsFor(TempDb()), Token);
        var rows = (await verify.ExecuteAsync("select id from t order by id", cancellationToken: Token)).Rows;
        Assert.Equal([1, 2], rows.Select(r => Convert.ToInt32(r[0])).ToList());
    }

    [Fact]
    public async Task CreateDatabase_Connect_AndDropDatabase_WorkEndToEnd()
    {
        var aPath = TempDb("a.fdb");
        var bPath = TempDb("b.fdb");
        using var sessionA = await _connector.CreateDatabaseAsync(SettingsFor(aPath), 16384, null, Token);
        await sessionA.ExecuteAsync("create table a_tbl (id int)", cancellationToken: Token);
        var connA = new SessionScriptConnection(sessionA, "a.fdb", false, ownsSession: false);

        IDatabaseSession? activeSession = sessionA;
        SessionScriptConnection? lastConn = null;
        var host = new DropCapableHost(_connector, _connections, () => activeSession!, s => activeSession = s, c => lastConn = c);

        var runner1 = new ScriptRunner(host, new ScriptOptions
        {
            Mode = ScriptMode.IsqlCompatible,
            OnError = ScriptOnError.Stop,
            AtEnd = ScriptAtEnd.CommitIfNoErrors,
        });

        var outcome1 = await runner1.RunAsync(connA,
            new ScriptSource.Text($"create database '{bPath}' user 'SYSDBA' page_size 8192 default character set WIN1252; create table x (id int); insert into x values (42); commit;"),
            null, Token);

        var connB = lastConn!;
        Assert.Equal(ScriptRunEnd.Completed, outcome1.End);
        Assert.Same(connB, outcome1.Connection);
        Assert.True(File.Exists(bPath));

        var props = await activeSession!.GetPropertiesAsync(Token);
        Assert.Equal(8192, props.PageSize);
        Assert.Equal("WIN1252", props.CharacterSet);
        var bRows = (await activeSession.ExecuteAsync("select id from x", cancellationToken: Token)).Rows;
        Assert.Equal(42, Convert.ToInt32(Assert.Single(bRows)[0]));

        // Connect back to a.fdb and insert into a_tbl.
        var runner2 = new ScriptRunner(host, new ScriptOptions
        {
            Mode = ScriptMode.IsqlCompatible,
            OnError = ScriptOnError.Continue,
            AtEnd = ScriptAtEnd.CommitIfNoErrors,
        });
        var outcome2 = await runner2.RunAsync(connB,
            new ScriptSource.Text($"connect '{aPath}' user 'SYSDBA'; insert into a_tbl values (7); commit;"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome2.End);
        var aRows = (await sessionA.ExecuteAsync("select id from a_tbl", cancellationToken: Token)).Rows;
        Assert.Equal(7, Convert.ToInt32(Assert.Single(aRows)[0]));

        // Close connB so b.fdb has no other attachment, then open a fresh session and drop it.
        connB.Dispose();
        var sessionB2 = await _connector.ConnectAsync(SettingsFor(bPath), Token);
        var connB2 = new SessionScriptConnection(sessionB2, "b.fdb", false, ownsSession: true);
        _connections.Add(connB2);
        activeSession = sessionB2;

        var runner3 = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Continue });
        var outcome3 = await runner3.RunAsync(connB2,
            new ScriptSource.Text("drop database; select 1 from rdb$database;"),
            null, Token);

        Assert.Null(outcome3.Connection);
        Assert.False(File.Exists(bPath));
        Assert.Equal(ScriptEntryStatus.Succeeded, runner3.Log[0].Status);
        Assert.Equal(ScriptEntryStatus.Failed, runner3.Log[1].Status);
        Assert.Equal(Strings.Script_NoDatabase, runner3.Log[1].Message);
    }

    private sealed class DropCapableHost(
        FirebirdConnector connector,
        List<SessionScriptConnection> connections,
        Func<IDatabaseSession> getSession,
        Action<IDatabaseSession> setSession,
        Action<SessionScriptConnection> setConn) : IScriptHost
    {
        public Task<bool> ConfirmProductionRunAsync(IScriptConnection connection, ScriptAnalysis analysis, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> ConfirmProductionCommitAsync(IScriptConnection connection, CancellationToken ct) => Task.FromResult(true);
        public Task<OneTransactionChoice> ConfirmOneTransactionAsync(IReadOnlyList<DmlOnNewObject> risks, CancellationToken ct) => Task.FromResult(OneTransactionChoice.RunAnyway);
        public Task<ErrorDecision> DecideOnErrorAsync(ScriptLogEntry failure, CancellationToken ct) => Task.FromResult<ErrorDecision>(new ErrorDecision.Stop());
        public Task<EndChoice?> ChooseAtEndAsync(IScriptConnection connection, int failures, bool allowLeaveOpen, CancellationToken ct) =>
            Task.FromResult<EndChoice?>(EndChoice.Commit);

        public async Task<IScriptConnection?> ConnectAsync(ScriptConnectRequest request, CancellationToken ct)
        {
            var session = await connector.ConnectAsync(new ConnectionSettings
            {
                Host = request.Location.Host,
                Port = request.Location.Port,
                Database = request.Location.Database,
                User = request.User ?? "SYSDBA",
                Password = request.Password,
                Role = request.Role,
                Charset = request.Charset,
            }, ct);
            var conn = new SessionScriptConnection(session, Path.GetFileName(request.Location.Database), false, ownsSession: true);
            connections.Add(conn);
            setSession(session);
            setConn(conn);
            return conn;
        }

        public async Task<IScriptConnection?> CreateDatabaseAsync(ScriptCreateRequest request, CancellationToken ct)
        {
            var session = await connector.CreateDatabaseAsync(new ConnectionSettings
            {
                Host = request.Location.Host,
                Port = request.Location.Port,
                Database = request.Location.Database,
                User = request.User ?? "SYSDBA",
                Password = request.Password,
                Role = request.Role,
                Charset = request.Charset,
            }, request.PageSize, request.DefaultCharset, ct);
            var conn = new SessionScriptConnection(session, Path.GetFileName(request.Location.Database), false, ownsSession: true);
            connections.Add(conn);
            setSession(session);
            setConn(conn);
            return conn;
        }

        public async Task<bool> DropDatabaseAsync(IScriptConnection connection, CancellationToken ct)
        {
            await getSession().DropDatabaseAsync(ct);
            return true;
        }

        public Task<TextWriter?> OpenOutputAsync(string fullPath, CancellationToken ct) =>
            Task.FromResult<TextWriter?>(File.CreateText(fullPath));

        public Task<TextReader> OpenInputAsync(string fullPath, CancellationToken ct) =>
            Task.FromResult<TextReader>(new StreamReader(fullPath));

        public void OnStatement(ScriptLogEntry entry) { }
        public void OnResult(ScriptResultSet result) { }
        public void OnProgress(ScriptProgress progress) { }
    }

    [Fact]
    public async Task Input_WithNestedFilesAndSetTermProcedure_RunsAllStatementsWithFileAndLine()
    {
        var conn = await OpenEngineAsync(engine12: false);
        var subDir = Path.Combine(_tempDir, "sub");
        Directory.CreateDirectory(subDir);
        var mainPath = Path.Combine(_tempDir, "main.sql");
        var onePath = Path.Combine(subDir, "one.sql");
        var twoPath = Path.Combine(subDir, "two.sql");

        await File.WriteAllTextAsync(mainPath, "create table t (id int);\ninput 'sub/one.sql';\nselect id from t;", Token);
        await File.WriteAllTextAsync(onePath, "set term ^ ;\ncreate procedure add_row (v int) as\nbegin\n  insert into t values (:v);\nend^\nset term ; ^\ninput 'two.sql';", Token);
        await File.WriteAllTextAsync(twoPath, "-- comment\nexecute procedure add_row(99);", Token);

        var runner = new ScriptRunner(new RealScriptHost(_connector, _connections), new ScriptOptions
        {
            Mode = ScriptMode.IsqlCompatible,
            OnError = ScriptOnError.Stop,
            AtEnd = ScriptAtEnd.CommitIfNoErrors,
        });

        var outcome = await runner.RunAsync(conn, new ScriptSource.File(mainPath), null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome.End);
        Assert.Equal(99, Convert.ToInt32(Assert.Single(outcome.LastRows!.Rows)[0]));

        var execEntry = Assert.Single(runner.Log, e => e.Statement?.Text.StartsWith("execute procedure", StringComparison.OrdinalIgnoreCase) == true);
        Assert.Equal(twoPath, execEntry.Statement!.File);
        Assert.Equal(2, execEntry.Statement.Line);
    }

    [Fact]
    public async Task CommitRetainAndRollback_BehaveAsInIsql()
    {
        var conn = await OpenEngineAsync(engine12: false);
        var runner = new ScriptRunner(new RealScriptHost(_connector, _connections), new ScriptOptions
        {
            Mode = ScriptMode.IsqlCompatible,
            OnError = ScriptOnError.Stop,
            AtEnd = ScriptAtEnd.LeaveOpen,
        });

        var outcome = await runner.RunAsync(conn,
            new ScriptSource.Text("create table t (id int); insert into t values (1); commit retain; insert into t values (2); rollback; select id from t;"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome.End);
        Assert.Equal(1, Convert.ToInt32(Assert.Single(outcome.LastRows!.Rows)[0]));
    }
}
