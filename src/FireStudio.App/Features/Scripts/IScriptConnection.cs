using FireStudio.App.Connections;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Scripts;

// One database a script runs on, and the script's transaction on it (at most one). The runner owns
// no Firebird objects: the SQL editor keeps its tab's transaction behind this interface, and a file
// run (and the tests) use SessionScriptConnection.
public interface IScriptConnection
{
    // The name to show for the database.
    string DatabaseName { get; }

    // Committing here asks first, and DROP DATABASE is refused.
    bool IsProduction { get; }

    // Where it is and who connected: CONNECT and CREATE DATABASE take their defaults from it.
    ConnectionSettings Settings { get; }

    // The script's transaction is open.
    bool InTransaction { get; }

    // Its isolation; null when none is open.
    TransactionIsolation? TransactionIsolation { get; }

    // Runs one statement in a transaction of its own, committed when the cursor is disposed. Throws
    // CoreException when Firebird refuses it and OperationCanceledException when cancelled.
    Task<IQueryCursor> RunAsync(string sql, int maxRows, CancellationToken cancellationToken);

    // Starts the script's transaction. Throws CoreException when it cannot start.
    Task BeginAsync(TransactionIsolation isolation, CancellationToken cancellationToken);

    // Runs one statement in the open transaction. With ddlInOwnTransaction a DDL statement commits on
    // its own, as isql's AUTODDL does (see IDatabaseTransaction.OpenQueryAsync). A statement that
    // fails undoes only itself: the transaction stays usable.
    Task<IQueryCursor> RunInTransactionAsync(string sql, int maxRows, bool ddlInOwnTransaction, CancellationToken cancellationToken);

    // Commits the open transaction; with retain, a new one with the same isolation starts after it.
    // Throws CoreException when the commit fails, and the transaction is then still open.
    Task CommitAsync(bool retain, CancellationToken cancellationToken);

    // Rolls the open transaction back; with retain, a new one starts. The transaction is over even
    // when this throws.
    Task RollbackAsync(bool retain, CancellationToken cancellationToken);
}
