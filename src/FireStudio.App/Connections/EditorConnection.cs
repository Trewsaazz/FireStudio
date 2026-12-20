using FireStudio.Bridge;

namespace FireStudio.App.Connections;

// The SQL editors' own connection to one database: a second session, opened with the same settings
// on the first Run, so stopping an editor statement never cancels the explorer's or a grid's work,
// and a long query does not hold them up. Every editor tab on the database shares it, one statement
// at a time; a tab with auto-commit off keeps its own transaction on it (see EditorTransaction).
public sealed class EditorConnection(IDatabaseSession main) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _disposed = new();
    private readonly Lock _lock = new();
    private IDatabaseSession? _session;
    private bool _isDisposed;
    private Task _released = Task.CompletedTask;

    public bool SupportsExecutionStats => main.SupportsExecutionStats;

    // Completes once the editor session is closed (at once unless a statement was running at Dispose).
    public Task Closed { get; private set; } = Task.CompletedTask;

    // Whether Dispose has run: the session, and every transaction on it, is gone.
    public bool IsDisposed
    {
        get
        {
            lock (_lock)
                return _isDisposed;
        }
    }

    // Completes once every cursor and transaction disposed so far has been closed or rolled back
    // (that waits its turn behind a running statement or fetch, and runs off the caller's thread).
    public Task WhenReleased
    {
        get
        {
            lock (_lock)
                return _released;
        }
    }

    // Runs one statement on the editor connection, opening it first if needed. Cancelling while
    // another tab's statement runs just stops waiting; cancelling while this one runs stops it in
    // Firebird. Either way the task ends with OperationCanceledException. Throws CoreException when
    // the connection cannot open (the next call tries again) or the statement fails.
    public Task<QueryResultData> ExecuteAsync(string sql, int maxRows, CancellationToken cancellationToken) =>
        GatedAsync(async token =>
        {
            var session = _session ?? await OpenAsync(token);
            return await session.ExecuteAsync(sql, maxRows: maxRows, cancellationToken: token);
        }, cancellationToken);

    // Runs one statement like ExecuteAsync, but a SELECT with more than maxRows rows keeps its cursor
    // open (see IQueryCursor). The cursor's fetches take turns with every other editor statement on
    // the database, and cancel the same way; disposing it closes it without waiting.
    public Task<IQueryCursor> OpenQueryAsync(string sql, int maxRows, CancellationToken cancellationToken) =>
        GatedAsync<IQueryCursor>(async token =>
        {
            var session = _session ?? await OpenAsync(token);
            return new GatedCursor(this, await session.OpenQueryAsync(sql, maxRows: maxRows, cancellationToken: token));
        }, cancellationToken);

    // Begins an explicit transaction for one editor tab, opening the editor session first if needed.
    // Cancels and throws as ExecuteAsync does.
    public async Task<EditorTransaction> BeginTransactionAsync(TransactionIsolation isolation, CancellationToken cancellationToken)
    {
        var transaction = await GatedAsync(async token =>
        {
            var session = _session ?? await OpenAsync(token);
            return await session.BeginTransactionAsync(isolation, token);
        }, cancellationToken);
        return new EditorTransaction(this, transaction, isolation);
    }

    // Runs `work` on the editor connection once it is this caller's turn. Its token stops when the
    // caller cancels or the connection is disposed.
    internal async Task<T> GatedAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposed.Token);
        await _gate.WaitAsync(stop.Token);
        try
        {
            return await work(stop.Token);
        }
        finally
        {
            _gate.Release();
        }
    }

    internal IQueryCursor Gated(IQueryCursor cursor) => new GatedCursor(this, cursor);

    private Task<IReadOnlyList<object?[]>> FetchAsync(IQueryCursor cursor, int count, CancellationToken cancellationToken) =>
        GatedAsync(token => cursor.FetchAsync(count, token), cancellationToken);

    // Disposes a cursor or transaction once nothing else runs on the connection, off the caller's
    // thread: closing a cursor commits, and disposing a transaction rolls it back.
    internal void Release(IDisposable item)
    {
        lock (_lock)
            _released = Task.WhenAll(_released, DisposeWhenFreeAsync(item));
    }

    private async Task DisposeWhenFreeAsync(IDisposable item)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.Run(item.Dispose).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class GatedCursor(EditorConnection owner, IQueryCursor cursor) : IQueryCursor
    {
        private bool _isDisposed;

        public QueryResultData First => cursor.First;

        public bool IsFinished => _isDisposed || cursor.IsFinished;

        public Task<IReadOnlyList<object?[]>> FetchAsync(int count, CancellationToken cancellationToken = default) =>
            _isDisposed ? Task.FromResult<IReadOnlyList<object?[]>>([]) : owner.FetchAsync(cursor, count, cancellationToken);

        public void Dispose()
        {
            if (_isDisposed)
                return;
            _isDisposed = true;
            // A finished query has nothing left open on the server: release it now, so the next
            // statement does not wait behind it.
            if (cursor.IsFinished)
                cursor.Dispose();
            else
                owner.Release(cursor);
        }
    }

    private async Task<IDatabaseSession> OpenAsync(CancellationToken cancellationToken)
    {
        var session = await main.OpenAnotherAsync(cancellationToken);
        lock (_lock)
        {
            if (!_isDisposed)
            {
                _session = session;
                return session;
            }
        }

        // Disposed while it was opening: nobody will use it.
        session.Dispose();
        throw new OperationCanceledException(cancellationToken);
    }

    // Stops a running statement and closes the editor connection, if it was ever opened. Never
    // waits: if a statement is still running, the connection closes once it has ended (see Closed),
    // because closing it under the running statement is unsafe and waiting would block the caller.
    public void Dispose()
    {
        IDatabaseSession? session;
        lock (_lock)
        {
            if (_isDisposed)
                return;
            _isDisposed = true;
            session = _session;
            _session = null;
        }

        _disposed.Cancel();
        if (session is null)
            return;

        if (_gate.Wait(0))
        {
            try
            {
                session.Dispose();
            }
            finally
            {
                _gate.Release();
            }
            return;
        }

        Closed = DisposeWhenFreeAsync(session);
    }
}

// One editor tab's explicit transaction on its database's EditorConnection: statements, fetches,
// commit and rollback take turns with every other editor statement on the database. Disposing it
// while open rolls it back without waiting. If the editor connection is disposed (the database was
// disconnected or the connection lost), the transaction is gone: Firebird rolled it back.
public sealed class EditorTransaction : IDisposable
{
    private readonly EditorConnection _owner;
    private readonly IDatabaseTransaction _transaction;
    private bool _ended;

    internal EditorTransaction(EditorConnection owner, IDatabaseTransaction transaction, TransactionIsolation isolation)
    {
        _owner = owner;
        _transaction = transaction;
        Isolation = isolation;
    }

    public TransactionIsolation Isolation { get; }

    // Neither committed, rolled back, disposed nor lost.
    public bool IsOpen => !_ended && !IsLost;

    // The editor connection closed while the transaction was open, which rolled it back.
    public bool IsLost => _owner.IsDisposed && !_ended;

    // Runs one statement in the transaction. Throws InvalidOperationException once it has ended,
    // OperationCanceledException when cancelled or lost, CoreException when Firebird rejects it (the
    // transaction stays open).
    public Task<QueryResultData> ExecuteAsync(string sql, int maxRows, CancellationToken cancellationToken)
    {
        ThrowIfEnded();
        return _owner.GatedAsync(token => _transaction.ExecuteAsync(sql, maxRows: maxRows, cancellationToken: token), cancellationToken);
    }

    // Runs one statement, keeping a SELECT's cursor open past maxRows rows; its fetches take turns
    // like the statements. Commit or rollback ends it. Throws as ExecuteAsync.
    public Task<IQueryCursor> OpenQueryAsync(string sql, int maxRows, CancellationToken cancellationToken) =>
        OpenQueryAsync(sql, maxRows, ddlInOwnTransaction: false, cancellationToken);

    // As above; with ddlInOwnTransaction a DDL statement commits on its own, as isql's AUTODDL does
    // (see IDatabaseTransaction.OpenQueryAsync), and does not count as part of this transaction.
    public async Task<IQueryCursor> OpenQueryAsync(string sql, int maxRows, bool ddlInOwnTransaction, CancellationToken cancellationToken)
    {
        ThrowIfEnded();
        var cursor = await _owner.GatedAsync(
            token => _transaction.OpenQueryAsync(sql, maxRows, ddlInOwnTransaction, token), cancellationToken);
        return _owner.Gated(cursor);
    }

    // Commits; on failure (CoreException) the transaction stays open.
    public Task CommitAsync(CancellationToken cancellationToken) => EndAsync(_transaction.CommitAsync, cancellationToken);

    public Task RollbackAsync(CancellationToken cancellationToken) => EndAsync(_transaction.RollbackAsync, cancellationToken);

    private async Task EndAsync(Func<CancellationToken, Task> end, CancellationToken cancellationToken)
    {
        ThrowIfEnded();
        await _owner.GatedAsync(async token =>
        {
            await end(token);
            return true;
        }, cancellationToken);
        _ended = true;
        _owner.Release(_transaction);
    }

    private void ThrowIfEnded()
    {
        if (_ended)
            throw new InvalidOperationException("The transaction has already been committed or rolled back.");
    }

    public void Dispose()
    {
        if (_ended)
            return;
        _ended = true;
        _owner.Release(_transaction);
    }
}
