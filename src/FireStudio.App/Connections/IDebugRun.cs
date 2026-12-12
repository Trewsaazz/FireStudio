using FireStudio.Bridge;

namespace FireStudio.App.Connections;

// How a debug run's transaction behaves (docs/plans/procedure-trigger-debugger.md, sections 7 and 9).
// LockWaitSeconds null waits for no lock; 0 waits as long as it takes.
public sealed record DebugRunOptions(
    TransactionIsolation Isolation = TransactionIsolation.ReadCommitted,
    bool ReadOnly = false,
    int? LockWaitSeconds = null);

// What a ReadAsync call found: the rows it read, whether the block has ended (it ran to its end, a
// Firebird error ended it, or it was stopped) and the error, when there was one. The rows read before an
// error are still delivered, so the last trace row says exactly where it happened.
public sealed record DebugRead(IReadOnlyList<object?[]> Rows, bool Ended, CoreException? Error);

// A selectable EXECUTE BLOCK running on a connection of its own, in a transaction that is never
// committed. The block hands out one row at a time and stands still between reads, so while the
// client does not read, the engine is paused right after the last row it gave. There is no commit
// anywhere on this interface: Dispose rolls everything back, closes the cursor and the connection.
public interface IDebugRun : IDisposable
{
    // The block's result columns.
    IReadOnlyList<ResultColumn> Columns { get; }

    // Whether the block has ended. Control statements still run after an error, until Dispose.
    bool IsEnded { get; }

    // Maximum statements a remote server ran ahead of the client during the probe (0 on embedded).
    int RunAhead => 0;

    // Reads rows one at a time, exactly, until stopAfter says a row is the last wanted, maxRows were
    // read, the block ended, an error ended it, or `pause` is cancelled (checked between rows; the engine
    // then stands paused after the last row read). stopAfter runs on a worker thread, once per row.
    Task<DebugRead> ReadAsync(Func<object?[], bool>? stopAfter, int maxRows, CancellationToken pause);

    // Runs a statement in the paused block's own transaction: it sees what the block did so far, and
    // the block sees what it does (a context variable set here is read there). Nothing is committed.
    // Throws CoreException when Firebird rejects it.
    Task<QueryResultData> ControlAsync(string sql, CancellationToken cancellationToken = default);

    // Reads USER_SESSION and USER_TRANSACTION context variables for this run from MON$CONTEXT_VARIABLES
    // in a fresh read-only transaction on the debug attachment.
    Task<QueryResultData> ReadContextVariablesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new QueryResultData { Columns = [], Rows = [] });

    // Stops a statement the engine is running at this moment (a long query between two rows), ending
    // the block. Does nothing while the block is paused. Never throws.
    void Stop();
}
