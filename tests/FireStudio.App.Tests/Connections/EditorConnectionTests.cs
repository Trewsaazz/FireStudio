using FireStudio.App.Connections;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Connections;

public sealed class EditorConnectionTests : IDisposable
{
    private readonly FakeSession _main = new();
    private readonly FakeSession _another = new();
    private readonly EditorConnection _editor;

    public EditorConnectionTests()
    {
        _main.Another = _another;
        _editor = new EditorConnection(_main);
    }

    public void Dispose() => _editor.Dispose();

    private static QueryResultData Rows(int count) => new()
    {
        Columns = [new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer }],
        Rows = Enumerable.Range(1, count).Select(i => new object[] { (long)i }).ToList(),
        Truncated = false,
    };

    [Fact]
    public async Task Execute_OpensTheEditorSessionOnce()
    {
        await _editor.ExecuteAsync("select 1 from rdb$database", 1000, CancellationToken.None);
        await _editor.ExecuteAsync("select 2 from rdb$database", 1000, CancellationToken.None);

        Assert.Equal(1, _main.OpenAnotherCalls);
        Assert.Equal(["select 1 from rdb$database", "select 2 from rdb$database"], _another.ExecutedSql);
        Assert.Empty(_main.ExecutedSql);
    }

    [Fact]
    public async Task Execute_OpenFails_ThrowsAndOpensAgainNextTime()
    {
        _main.OpenAnotherFailure = new CoreException("too many connections", CoreErrorKind.Connection);

        var error = await Assert.ThrowsAsync<CoreException>(() => _editor.ExecuteAsync("select 1 from rdb$database", 1000, CancellationToken.None));
        Assert.Equal("too many connections", error.Message);

        _main.OpenAnotherFailure = null;
        await _editor.ExecuteAsync("select 1 from rdb$database", 1000, CancellationToken.None);

        Assert.Equal(2, _main.OpenAnotherCalls);
        Assert.Single(_another.ExecutedSql);
    }

    [Fact]
    public async Task Cancel_WhileWaiting_LeavesTheRunningStatementAlone()
    {
        _another.Pending = new TaskCompletionSource<QueryResultData>();
        using var stopA = new CancellationTokenSource();
        using var stopB = new CancellationTokenSource();

        var a = _editor.ExecuteAsync("select a from rdb$database", 1000, stopA.Token);
        var b = _editor.ExecuteAsync("select b from rdb$database", 1000, stopB.Token);
        await stopB.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => b);
        Assert.False(a.IsCompleted);
        Assert.Equal(0, _another.CancelledCount);
        Assert.Equal(["select a from rdb$database"], _another.ExecutedSql);

        _another.Pending.SetResult(Rows(3));
        Assert.Equal(3, (await a).Rows.Count);
    }

    [Fact]
    public async Task Cancel_WhileRunning_CancelsIt()
    {
        _another.Pending = new TaskCompletionSource<QueryResultData>();
        using var stop = new CancellationTokenSource();

        var running = _editor.ExecuteAsync("select 1 from rdb$database", 1000, stop.Token);
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.Equal(1, _another.CancelledCount);
    }

    [Fact]
    public async Task Execute_AfterACancelledStatement_RunsTheNextOne()
    {
        _another.Pending = new TaskCompletionSource<QueryResultData>();
        using var stop = new CancellationTokenSource();
        var running = _editor.ExecuteAsync("select 1 from rdb$database", 1000, stop.Token);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);

        _another.Pending = null;
        var result = await _editor.ExecuteAsync("select 2 from rdb$database", 1000, CancellationToken.None);

        Assert.NotNull(result);
    }

    [Fact]
    public async Task Dispose_CancelsTheRunningStatementAndClosesTheSession()
    {
        _another.Pending = new TaskCompletionSource<QueryResultData>();
        var running = _editor.ExecuteAsync("select 1 from rdb$database", 1000, CancellationToken.None);

        _editor.Dispose();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        await _editor.Closed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(1, _another.CancelledCount);
        Assert.Equal(1, _another.DisposeCount);
    }

    [Fact]
    public async Task Dispose_ClosesTheSessionOnlyOnceTheRunningStatementHasEnded()
    {
        // Closing a connection while another thread is inside a statement on it is unsafe, and
        // waiting for it would block the UI thread: Dispose returns at once and closes it later.
        var pending = new TaskCompletionSource<QueryResultData>();
        _another.Pending = pending;
        _another.PendingIgnoresCancel = true;
        var running = _editor.ExecuteAsync("select 1 from rdb$database", 1000, CancellationToken.None);

        _editor.Dispose();
        Assert.Equal(0, _another.DisposeCount);

        pending.SetResult(Rows(1));
        await running;
        await _editor.Closed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(1, _another.DisposeCount);
    }

    private static QueryResultData FirstBatch(int count) => new()
    {
        Columns = [new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer }],
        Rows = Enumerable.Range(1, count).Select(i => new object[] { (long)i }).ToList(),
        Truncated = true,
    };

    private static IReadOnlyList<object?[]> MoreRows(int from, int count) =>
        Enumerable.Range(from, count).Select(i => new object?[] { (long)i }).ToList();

    [Fact]
    public async Task OpenQuery_RunsOnTheEditorSessionAndFetchesTheRest()
    {
        _another.Query = (_, _) => FirstBatch(2);
        _another.MoreRows = _ => MoreRows(3, 3);

        using var cursor = await _editor.OpenQueryAsync("select id from t", 2, CancellationToken.None);

        Assert.Equal(["select id from t"], _another.ExecutedSql);
        Assert.Equal(2, cursor.First.Rows.Count);
        Assert.False(cursor.IsFinished);

        var rest = await cursor.FetchAsync(10, TestContext.Current.CancellationToken);
        Assert.Equal([3L, 4L, 5L], rest.Select(row => (long)row[0]!));
        Assert.True(cursor.IsFinished);
    }

    [Fact]
    public async Task OpenQuery_FetchWaitsForARunningStatement()
    {
        _another.Query = (_, _) => FirstBatch(2);
        _another.MoreRows = _ => MoreRows(3, 1);
        using var cursor = await _editor.OpenQueryAsync("select id from t", 2, CancellationToken.None);
        _another.Pending = new TaskCompletionSource<QueryResultData>();

        var running = _editor.ExecuteAsync("select 1 from rdb$database", 1000, CancellationToken.None);
        var fetching = cursor.FetchAsync(10, TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        Assert.False(fetching.IsCompleted);
        Assert.Empty(_another.Cursors[0].FetchCounts);

        _another.Pending.SetResult(Rows(1));
        await running;
        Assert.Single(await fetching);
    }

    [Fact]
    public async Task OpenQuery_CancelWhileFetching_EndsTheFetch_AndTheQueryStaysOpen()
    {
        _another.Query = (_, _) => FirstBatch(2);
        using var cursor = await _editor.OpenQueryAsync("select id from t", 2, CancellationToken.None);
        _another.Cursors[0].FetchPending = new TaskCompletionSource();
        using var stop = new CancellationTokenSource();

        var fetching = cursor.FetchAsync(int.MaxValue, stop.Token);
        await stop.CancelAsync();

        Assert.Empty(await fetching);
        Assert.Equal(1, _another.Cursors[0].FetchCancelledCount);
        Assert.False(cursor.IsFinished);
    }

    [Fact]
    public async Task OpenQuery_DisposingTheCursorClosesIt()
    {
        _another.Query = (_, _) => FirstBatch(2);
        var cursor = await _editor.OpenQueryAsync("select id from t", 2, CancellationToken.None);

        cursor.Dispose();
        await _editor.WhenReleased;

        Assert.Equal(1, _another.Cursors[0].DisposeCount);
        Assert.True(cursor.IsFinished);
    }

    [Fact]
    public async Task Dispose_CancelsARunningFetch()
    {
        _another.Query = (_, _) => FirstBatch(2);
        using var cursor = await _editor.OpenQueryAsync("select id from t", 2, CancellationToken.None);
        _another.Cursors[0].FetchPending = new TaskCompletionSource();

        var fetching = cursor.FetchAsync(int.MaxValue, TestContext.Current.CancellationToken);
        _editor.Dispose();

        await fetching;
        Assert.Equal(1, _another.Cursors[0].FetchCancelledCount);
        await _editor.Closed;
        Assert.Equal(1, _another.DisposeCount);
    }

    [Fact]
    public void Dispose_BeforeAnyRun_OpensNothing()
    {
        _editor.Dispose();

        Assert.Equal(0, _main.OpenAnotherCalls);
        Assert.Equal(0, _main.DisposeCount);
    }

    [Fact]
    public async Task BeginTransaction_StartsItOnTheEditorSession_WithTheIsolation()
    {
        using var transaction = await _editor.BeginTransactionAsync(TransactionIsolation.Snapshot, CancellationToken.None);
        await transaction.ExecuteAsync("insert into t values (1)", 1000, CancellationToken.None);

        var native = Assert.Single(_another.Transactions);
        Assert.Equal(TransactionIsolation.Snapshot, native.Isolation);
        Assert.Equal(["insert into t values (1)"], native.ExecutedSql);
        Assert.Empty(_main.Transactions);
        Assert.True(transaction.IsOpen);
    }

    [Fact]
    public async Task Transaction_OpenQuery_PassesDdlInOwnTransactionThrough()
    {
        using var transaction = await _editor.BeginTransactionAsync(TransactionIsolation.ReadCommitted, CancellationToken.None);

        using (await transaction.OpenQueryAsync("create table t (i integer)", 1000, ddlInOwnTransaction: true, CancellationToken.None))
        using (await transaction.OpenQueryAsync("insert into t values (1)", 1000, CancellationToken.None))
        {
        }

        var native = Assert.Single(_another.Transactions);
        Assert.Equal([true, false], native.DdlInOwnTransaction);
        Assert.True(transaction.IsOpen);
    }

    [Fact]
    public async Task Transaction_StatementWaitsForAnotherTabsStatement()
    {
        using var transaction = await _editor.BeginTransactionAsync(TransactionIsolation.ReadCommitted, CancellationToken.None);
        _another.Pending = new TaskCompletionSource<QueryResultData>();

        var other = _editor.ExecuteAsync("select a from rdb$database", 1000, CancellationToken.None);
        var mine = transaction.ExecuteAsync("insert into t values (1)", 1000, CancellationToken.None);

        Assert.False(mine.IsCompleted);
        Assert.Empty(_another.LastTransaction!.ExecutedSql);
        _another.Pending.SetResult(Rows(1));
        await other;
        await mine;
        Assert.Single(_another.LastTransaction.ExecutedSql);
    }

    [Fact]
    public async Task Transaction_CancelWhileRunning_StopsTheStatement_AndStaysOpen()
    {
        using var transaction = await _editor.BeginTransactionAsync(TransactionIsolation.ReadCommitted, CancellationToken.None);
        var native = _another.LastTransaction!;
        native.Pending = new TaskCompletionSource<QueryResultData>();
        using var stop = new CancellationTokenSource();

        var running = transaction.ExecuteAsync("update t set i = 2", 1000, stop.Token);
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.Equal(1, native.CancelledCount);
        Assert.True(transaction.IsOpen);
    }

    [Fact]
    public async Task Transaction_OpenQuery_FetchesTheRestThroughTheEditorConnection()
    {
        using var transaction = await _editor.BeginTransactionAsync(TransactionIsolation.ReadCommitted, CancellationToken.None);
        var native = _another.LastTransaction!;
        native.Query = (_, _) => FirstBatch(2);
        native.MoreRows = [[3L], [4L]];

        using var cursor = await transaction.OpenQueryAsync("select id from t", 2, CancellationToken.None);
        var rest = await cursor.FetchAsync(10, CancellationToken.None);

        Assert.Equal(2, rest.Count);
        Assert.Single(native.Cursors);
    }

    [Fact]
    public async Task Transaction_Commit_EndsIt()
    {
        using var transaction = await _editor.BeginTransactionAsync(TransactionIsolation.ReadCommitted, CancellationToken.None);

        await transaction.CommitAsync(CancellationToken.None);

        Assert.True(_another.LastTransaction!.Committed);
        Assert.False(transaction.IsOpen);
        await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.ExecuteAsync("select 1 from rdb$database", 1000, CancellationToken.None));
    }

    [Fact]
    public async Task Transaction_CommitFails_StaysOpen()
    {
        using var transaction = await _editor.BeginTransactionAsync(TransactionIsolation.ReadCommitted, CancellationToken.None);
        _another.LastTransaction!.CommitFailure = new CoreException("deadlock", CoreErrorKind.Database);

        await Assert.ThrowsAsync<CoreException>(() => transaction.CommitAsync(CancellationToken.None));

        Assert.True(transaction.IsOpen);
    }

    [Fact]
    public async Task Transaction_Rollback_EndsIt()
    {
        using var transaction = await _editor.BeginTransactionAsync(TransactionIsolation.ReadCommitted, CancellationToken.None);

        await transaction.RollbackAsync(CancellationToken.None);

        Assert.True(_another.LastTransaction!.RolledBack);
        Assert.False(transaction.IsOpen);
    }

    [Fact]
    public async Task Transaction_Dispose_RollsItBackWithoutWaiting()
    {
        var transaction = await _editor.BeginTransactionAsync(TransactionIsolation.ReadCommitted, CancellationToken.None);
        _another.Pending = new TaskCompletionSource<QueryResultData>();
        var running = _editor.ExecuteAsync("select a from rdb$database", 1000, CancellationToken.None);

        transaction.Dispose();

        Assert.False(transaction.IsOpen);
        Assert.Equal(0, _another.LastTransaction!.DisposeCount);
        _another.Pending.SetResult(Rows(1));
        await running;
        await _editor.WhenReleased;
        Assert.Equal(1, _another.LastTransaction.DisposeCount);
    }

    [Fact]
    public async Task Dispose_LosesTheOpenTransactions()
    {
        var transaction = await _editor.BeginTransactionAsync(TransactionIsolation.ReadCommitted, CancellationToken.None);

        _editor.Dispose();

        Assert.True(transaction.IsLost);
        Assert.False(transaction.IsOpen);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transaction.ExecuteAsync("select 1 from rdb$database", 1000, CancellationToken.None));
        transaction.Dispose();
    }

    [Fact]
    public async Task DisposingAFinishedQuery_ReleasesItAtOnce_WithoutWaitingForItsTurn()
    {
        _another.Query = (_, _) => Rows(2);
        var finished = await _editor.OpenQueryAsync("select id from t", 10, CancellationToken.None);
        _another.Pending = new TaskCompletionSource<QueryResultData>();
        var running = _editor.ExecuteAsync("select a from rdb$database", 1000, CancellationToken.None);

        finished.Dispose();

        Assert.True(_editor.WhenReleased.IsCompleted);
        Assert.Equal(1, _another.Cursors.Single().DisposeCount);
        _another.Pending.SetResult(Rows(1));
        await running;
    }
}
