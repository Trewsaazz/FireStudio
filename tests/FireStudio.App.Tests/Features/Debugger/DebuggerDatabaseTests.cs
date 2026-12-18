using System.Diagnostics;
using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Debugger;

// A debug run on a real database through the bridge and both embedded engines: it never commits, on any way
// out (running to the end, an error, Dispose while paused, Stop), it stands paused exactly, and it can be
// stopped, made to wait for a lock, and read fast enough. Temporary databases only.
[Collection(nameof(CoreRuntimeTests))]
public sealed class DebuggerDatabaseTests : IDisposable
{
    private readonly List<string> _files = [];
    private readonly List<IDatabaseSession> _sessions = [];

    public DebuggerDatabaseTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        foreach (var session in _sessions)
            session.Dispose();
        CoreRuntime.Shutdown();
        foreach (var file in _files)
            File.Delete(file);
    }

    public static TheoryData<string> Engines => ["Engine13", "Engine12"];

    private async Task<IDatabaseSession> Open(string engine)
    {
        var path = Path.Combine(Path.GetTempPath(), $"firestudio-debugger-test-{Guid.NewGuid():N}.fdb");
        _files.Add(path);
        var settings = new ConnectionSettings { Database = path, User = "SYSDBA" };
        if (engine == "Engine12")
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), path);
        else
            DatabaseConnection.Create(settings).Dispose();

        var session = await new FirebirdConnector().ConnectAsync(settings, TestContext.Current.CancellationToken);
        _sessions.Add(session);
        await session.ExecuteAsync("create table t (i integer)", cancellationToken: TestContext.Current.CancellationToken);
        return session;
    }

    private static async Task<long> Count(IDatabaseSession session) =>
        (long)(await session.ExecuteAsync("select count(*) from t", cancellationToken: TestContext.Current.CancellationToken)).Rows[0][0]!;

    // Inserts a row, then hands out one trace row, three times.
    private const string ThreeInserts =
        "execute block returns (k integer) as declare i integer = 1; begin "
        + "while (i <= 3) do begin insert into t values (:i); k = i; suspend; i = i + 1; end end";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task RunningToTheEnd_CommitsNothing(string engine)
    {
        var session = await Open(engine);
        using (var run = await session.StartDebugRunAsync(ThreeInserts, [], new DebugRunOptions(), Token))
        {
            var all = await run.ReadAsync(null, 100, CancellationToken.None);

            Assert.Equal([1L, 2L, 3L], all.Rows.Select(row => Convert.ToInt64(row[0])));
            Assert.True(all.Ended);
            Assert.Null(all.Error);
            Assert.True(run.IsEnded);
            // The block's own work is visible to its control statements, though not to anyone else.
            Assert.Equal(3L, Convert.ToInt64((await run.ControlAsync("select count(*) from t", Token)).Rows[0][0]));
            Assert.Equal(0L, await Count(session));
        }

        Assert.Equal(0L, await Count(session));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task DisposingWhilePaused_RollsBack_AndTheBlockStoodStillMeanwhile(string engine)
    {
        var session = await Open(engine);
        var run = await session.StartDebugRunAsync(ThreeInserts, [], new DebugRunOptions(), Token);

        var first = await run.ReadAsync(null, 1, CancellationToken.None);

        Assert.Single(first.Rows);
        Assert.False(first.Ended);
        // Paused right after the first SUSPEND: one row inserted, not two (no read-ahead).
        Assert.Equal(1L, Convert.ToInt64((await run.ControlAsync("select count(*) from t", Token)).Rows[0][0]));

        run.Dispose();

        Assert.Equal(0L, await Count(session));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task AnError_DeliversTheRowsBeforeIt_KeepsTheTransaction_AndCommitsNothing(string engine)
    {
        var session = await Open(engine);
        using (var run = await session.StartDebugRunAsync(
            "execute block returns (k integer) as declare z integer = 0; begin "
            + "insert into t values (1); k = 1; suspend; insert into t values (2); k = 2; suspend; k = 1 / z; suspend; end",
            [], new DebugRunOptions(), Token))
        {
            var read = await run.ReadAsync(null, 100, CancellationToken.None);

            Assert.Equal([1L, 2L], read.Rows.Select(row => Convert.ToInt64(row[0])));
            Assert.True(read.Ended);
            Assert.NotNull(read.Error);
            Assert.Equal(CoreErrorKind.Database, read.Error!.Kind);
            Assert.Contains("At block line", read.Error.Message);
            // The transaction outlives the error: control statements still see the block's work.
            Assert.Equal(2L, Convert.ToInt64((await run.ControlAsync("select count(*) from t", Token)).Rows[0][0]));
        }

        Assert.Equal(0L, await Count(session));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task StopAfter_PausesRightAtTheRowItChose_AndPauseStopsBetweenRows(string engine)
    {
        var session = await Open(engine);
        using var run = await session.StartDebugRunAsync(ThreeInserts, [], new DebugRunOptions(), Token);

        var upToTwo = await run.ReadAsync(row => Convert.ToInt64(row[0]) == 2, 100, CancellationToken.None);

        Assert.Equal(2, upToTwo.Rows.Count);
        Assert.Equal(2L, Convert.ToInt64((await run.ControlAsync("select count(*) from t", Token)).Rows[0][0]));

        using var paused = new CancellationTokenSource();
        paused.Cancel();
        var none = await run.ReadAsync(null, 100, paused.Token);

        Assert.Empty(none.Rows);
        Assert.False(none.Ended);
        Assert.Equal(2L, Convert.ToInt64((await run.ControlAsync("select count(*) from t", Token)).Rows[0][0]));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Stop_EndsAStatementTheEngineIsRunning_AndNothingIsCommitted(string engine)
    {
        var session = await Open(engine);
        using var run = await session.StartDebugRunAsync(
            "execute block returns (k integer) as declare i bigint = 0; begin "
            + "insert into t values (1); while (i < 4000000000) do i = i + 1; k = 1; suspend; end",
            [], new DebugRunOptions(), Token);

        var reading = run.ReadAsync(null, 10, CancellationToken.None);
        await Task.Delay(300, Token);
        var stopped = Stopwatch.StartNew();
        run.Stop();
        var read = await reading.WaitAsync(TimeSpan.FromSeconds(30), Token);

        Assert.True(stopped.Elapsed < TimeSpan.FromSeconds(10), $"Stop took {stopped.Elapsed}");
        Assert.True(read.Ended);
        Assert.Equal(CoreErrorKind.Cancelled, read.Error!.Kind);
        // The cancelled statement undid its own work (Firebird's statement savepoint), but the transaction lives on.
        Assert.Equal(0L, Convert.ToInt64((await run.ControlAsync("select count(*) from t", Token)).Rows[0][0]));

        run.Dispose();

        Assert.Equal(0L, await Count(session));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task TheBlocksInputs_AreBoundInOrder_NullsIncluded(string engine)
    {
        var session = await Open(engine);
        using var run = await session.StartDebugRunAsync(
            "execute block (a integer = ?, b varchar(10) = ?, c integer = ?) returns (k varchar(40)) as begin "
            + "k = a || '/' || b || '/' || coalesce(c, -1); suspend; end",
            ["7", "text", null], new DebugRunOptions(), Token);

        var read = await run.ReadAsync(null, 10, CancellationToken.None);

        Assert.Equal("7/text/-1", read.Rows.Single()[0]);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Stop_EndsALongStoredProcedureTheBlockCalls(string engine)
    {
        var session = await Open(engine);
        await session.ExecuteAsync(
            "create procedure spin as declare variable i bigint = 0; begin while (i < 4000000000) do i = i + 1; end", cancellationToken: Token);
        using var run = await session.StartDebugRunAsync(
            "execute block returns (k integer) as begin execute procedure spin; k = 1; suspend; end", [], new DebugRunOptions(), Token);

        var reading = run.ReadAsync(null, 10, CancellationToken.None);
        await Task.Delay(300, Token);
        var stopped = Stopwatch.StartNew();
        run.Stop();
        var read = await reading.WaitAsync(TimeSpan.FromSeconds(30), Token);

        Assert.True(stopped.Elapsed < TimeSpan.FromSeconds(10), $"Stop took {stopped.Elapsed}");
        Assert.Equal(CoreErrorKind.Cancelled, read.Error!.Kind);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task AReadOnlyRun_RefusesToChangeAnything(string engine)
    {
        var session = await Open(engine);
        using var run = await session.StartDebugRunAsync(ThreeInserts, [], new DebugRunOptions(ReadOnly: true), Token);

        var read = await run.ReadAsync(null, 10, CancellationToken.None);

        Assert.Empty(read.Rows);
        Assert.NotNull(read.Error);
        Assert.Contains("read-only", read.Error!.Message);
        Assert.Equal(0L, await Count(session));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ALockWait_WaitsForAnotherTransactionsLock_AndWithoutOneFailsAtOnce(string engine)
    {
        var session = await Open(engine);
        await session.ExecuteAsync("insert into t values (1)", cancellationToken: Token);
        using var holder = await session.BeginTransactionAsync(Token);
        await holder.ExecuteAsync("update t set i = 2 where i = 1", cancellationToken: Token);
        const string block = "execute block returns (k integer) as begin update t set i = 3 where i = 1; k = 1; suspend; end";

        using (var impatient = await session.StartDebugRunAsync(block, [], new DebugRunOptions(), Token))
        {
            var started = Stopwatch.StartNew();
            var read = await impatient.ReadAsync(null, 10, CancellationToken.None);

            Assert.True(read.Error!.HasCode(335544451), $"Codes: {string.Join(", ", read.Error.GdsCodes)}"); // isc_update_conflict
            Assert.True(started.Elapsed < TimeSpan.FromSeconds(1), $"It waited {started.Elapsed}");
        }

        using (var patient = await session.StartDebugRunAsync(block, [], new DebugRunOptions(LockWaitSeconds: 1), Token))
        {
            var started = Stopwatch.StartNew();
            var read = await patient.ReadAsync(null, 10, CancellationToken.None);

            Assert.True(read.Error!.HasCode(335544451), $"Codes: {string.Join(", ", read.Error.GdsCodes)}"); // The same update conflict, but only after the wait.
            Assert.True(started.Elapsed >= TimeSpan.FromMilliseconds(900), $"It waited only {started.Elapsed}");
        }
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ABlockThatDoesNotPrepare_FailsToStart_AndLeavesNoConnectionBehind(string engine)
    {
        var session = await Open(engine);

        var ex = await Assert.ThrowsAsync<CoreException>(() =>
            session.StartDebugRunAsync("execute block returns (k integer) as begin k = nothing_here; suspend; end", [], new DebugRunOptions(), Token));

        Assert.Equal(CoreErrorKind.Database, ex.Kind);
        // The attachment that failed was closed again: the database can be dropped while only this one is open.
        await session.DropDatabaseAsync(Token);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ReadingRowsOneByOne_CostsLittleThroughTheBridge(string engine)
    {
        var session = await Open(engine);
        const int rows = 1_000_000;
        using var run = await session.StartDebugRunAsync(
            $"execute block returns (k integer) as declare i integer = 1; begin while (i <= {rows}) do begin k = i; suspend; i = i + 1; end end",
            [], new DebugRunOptions(), Token);

        // Like "continue to a breakpoint that is the last row": every row read exactly, one at a time.
        var timer = Stopwatch.StartNew();
        var read = await run.ReadAsync(row => Convert.ToInt64(row[0]) == rows, rows, CancellationToken.None);
        timer.Stop();

        TestContext.Current.SendDiagnosticMessage(
            $"{engine}: {rows} rows read one at a time in {timer.Elapsed.TotalSeconds:F2} s ({rows / timer.Elapsed.TotalSeconds:F0} rows/s)");
        Assert.Equal(rows, read.Rows.Count);
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(30), $"Reading {rows} rows took {timer.Elapsed}");
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ReadContextVariables_ReadsSessionAndTransactionVariables_AndRefreshesLive(string engine)
    {
        var session = await Open(engine);
        using var run = await session.StartDebugRunAsync(ThreeInserts, [], new DebugRunOptions(), Token);
        await run.ReadAsync(null, 1, CancellationToken.None);

        await run.ControlAsync("select rdb$set_context('USER_SESSION', 'MY_SESS', 'hello') from rdb$database", Token);
        await run.ControlAsync("select rdb$set_context('USER_TRANSACTION', 'MY_TX', 'v1') from rdb$database", Token);

        var first = await run.ReadContextVariablesAsync(Token);
        var vars1 = first.Rows.ToDictionary(r => ($"{r[0]}", $"{r[1]}"), r => $"{r[2]}");
        Assert.Equal("hello", vars1[("USER_SESSION", "MY_SESS")]);
        Assert.Equal("v1", vars1[("USER_TRANSACTION", "MY_TX")]);

        // Refreshing takes a fresh MON$ snapshot and sees the updated value.
        await run.ControlAsync("select rdb$set_context('USER_TRANSACTION', 'MY_TX', 'v2') from rdb$database", Token);
        var second = await run.ReadContextVariablesAsync(Token);
        var vars2 = second.Rows.ToDictionary(r => ($"{r[0]}", $"{r[1]}"), r => $"{r[2]}");
        Assert.Equal("v2", vars2[("USER_TRANSACTION", "MY_TX")]);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task DescribeFunctionAndPackage_WorkThroughBridge(string engine)
    {
        var session = await Open(engine);
        await session.ExecuteAsync(
            "create function double_it (n integer) returns integer as begin return n * 2; end", cancellationToken: Token);
        await session.ExecuteAsync(
            "create package pkg_dbg as begin function inc (n integer) returns integer; end", cancellationToken: Token);
        await session.ExecuteAsync(
            "create package body pkg_dbg as begin function inc (n integer) returns integer as begin return n + 1; end end", cancellationToken: Token);

        var fn = await session.DescribeFunctionAsync("DOUBLE_IT", cancellationToken: Token);
        Assert.Equal("INTEGER", fn.ReturnType);
        Assert.Single(fn.Inputs);
        Assert.Equal("N", fn.Inputs[0].Name);
        var viewer = new PsqlSourceDocumentViewModel(new ActiveConnection(session, null), "example.fdb", DatabaseObjectType.Function, "DOUBLE_IT");
        await viewer.LoadAsync();
        Assert.Equal(fn.Source, viewer.Body);
        Assert.Contains("return n * 2", viewer.Body, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(viewer.DebugTarget);

        var pkg = await session.DescribePackageAsync("PKG_DBG", Token);
        Assert.True(pkg.ValidBody);
        Assert.Single(pkg.Routines);
        Assert.Equal("INC", pkg.Routines[0].Name);

        var pkgFn = await session.DescribeFunctionAsync("INC", "PKG_DBG", Token);
        Assert.Equal("PKG_DBG", pkgFn.Package);
        Assert.Equal("INTEGER", pkgFn.ReturnType);
    }

    [Fact]
    public async Task LegacyUdfViewer_ShowsTheStoredDeclarationOnFirebird3()
    {
        var session = await Open("Engine12");
        await session.ExecuteAsync("declare external function example_xor integer, integer returns integer by value " +
            "entry_point 'IB_UDF_bin_xor' module_name 'ib_udf'", cancellationToken: Token);

        var viewer = new PsqlSourceDocumentViewModel(new ActiveConnection(session, null), "example.fdb", DatabaseObjectType.Function, "EXAMPLE_XOR");
        await viewer.LoadAsync();

        Assert.Null(viewer.ErrorMessage);
        Assert.Contains("DECLARE EXTERNAL FUNCTION", viewer.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("EXAMPLE_XOR", viewer.Body);
        Assert.Contains("RETURNS INTEGER BY VALUE", viewer.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ENTRY_POINT 'IB_UDF_bin_xor'", viewer.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("MODULE_NAME 'ib_udf'", viewer.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Null(viewer.DebugTarget);
        Assert.False(viewer.CanSetBreakpoints);
    }
}
