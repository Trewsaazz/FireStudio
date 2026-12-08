using FireStudio.App.Connections;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Scripts;

// A script connection over a database session, with the script's transaction on it: what a file
// run uses, and the tests. (The SQL editor keeps its tab's transaction behind IScriptConnection
// itself.) With ownsSession it closes the session when disposed.
public sealed class SessionScriptConnection(IDatabaseSession session, string databaseName, bool isProduction, bool ownsSession)
    : IScriptConnection, IDisposable
{
    private IDatabaseTransaction? _transaction;
    private TransactionIsolation? _isolation;
    private bool _hadDdl;

    public string DatabaseName => databaseName;

    public bool IsProduction => isProduction;

    public ConnectionSettings Settings => session.Settings;

    public bool InTransaction => _transaction is not null;

    public TransactionIsolation? TransactionIsolation => _isolation;

    // DDL ran in the transaction and has now been committed, so the schema changed. (DDL that
    // committed on its own, with AUTODDL, is the runner's to report.)
    public event EventHandler? SchemaChanged;

    public Task<IQueryCursor> RunAsync(string sql, int maxRows, CancellationToken cancellationToken) =>
        session.OpenQueryAsync(sql, maxRows: maxRows, cancellationToken: cancellationToken);

    public async Task BeginAsync(TransactionIsolation isolation, CancellationToken cancellationToken)
    {
        if (_transaction is not null)
            throw new InvalidOperationException("A transaction is already open.");

        _transaction = await session.BeginTransactionAsync(isolation, cancellationToken);
        _isolation = isolation;
        _hadDdl = false;
    }

    public async Task<IQueryCursor> RunInTransactionAsync(
        string sql, int maxRows, bool ddlInOwnTransaction, CancellationToken cancellationToken)
    {
        var transaction = _transaction ?? throw new InvalidOperationException("No transaction is open.");
        var cursor = await transaction.OpenQueryAsync(sql, maxRows, ddlInOwnTransaction, cancellationToken);
        if (!ddlInOwnTransaction && cursor.First.StatementType == ResultStatementType.Ddl)
            _hadDdl = true;
        return cursor;
    }

    public async Task CommitAsync(bool retain, CancellationToken cancellationToken)
    {
        var transaction = _transaction ?? throw new InvalidOperationException("No transaction is open.");
        await transaction.CommitAsync(cancellationToken); // A failure leaves it open.

        var isolation = _isolation!.Value;
        var hadDdl = _hadDdl;
        End(transaction);
        if (hadDdl)
            SchemaChanged?.Invoke(this, EventArgs.Empty);
        if (retain)
            await BeginAsync(isolation, cancellationToken);
    }

    public async Task RollbackAsync(bool retain, CancellationToken cancellationToken)
    {
        var transaction = _transaction ?? throw new InvalidOperationException("No transaction is open.");
        var isolation = _isolation!.Value;
        try
        {
            await transaction.RollbackAsync(cancellationToken);
        }
        finally
        {
            End(transaction);
        }
        if (retain)
            await BeginAsync(isolation, cancellationToken);
    }

    private void End(IDatabaseTransaction transaction)
    {
        transaction.Dispose();
        _transaction = null;
        _isolation = null;
        _hadDdl = false;
    }

    public void Dispose()
    {
        // Disposing an open transaction rolls it back.
        _transaction?.Dispose();
        _transaction = null;
        _isolation = null;
        _hadDdl = false;
        if (ownsSession)
            session.Dispose();
    }
}
