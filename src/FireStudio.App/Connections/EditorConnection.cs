using FireStudio.Bridge;

namespace FireStudio.App.Connections;

// The SQL editors' own connection to one database: a second session, opened with the same settings
// on the first Run, so stopping an editor statement never cancels the explorer's or a grid's work,
// and a long query does not hold them up. Every editor tab on the database shares it, one statement
// at a time.
public sealed class EditorConnection(IDatabaseSession main) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _disposed = new();
    private readonly Lock _lock = new();
    private IDatabaseSession? _session;
    private bool _isDisposed;

    // Completes once the editor session is closed (at once unless a statement was running at Dispose).
    public Task Closed { get; private set; } = Task.CompletedTask;

    // Runs one statement on the editor connection, opening it first if needed. Cancelling while
    // another tab's statement runs just stops waiting; cancelling while this one runs stops it in
    // Firebird. Either way the task ends with OperationCanceledException. Throws CoreException when
    // the connection cannot open (the next call tries again) or the statement fails.
    public async Task<QueryResultData> ExecuteAsync(string sql, int maxRows, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposed.Token);
        await _gate.WaitAsync(stop.Token);
        try
        {
            var session = _session ?? await OpenAsync(stop.Token);
            return await session.ExecuteAsync(sql, maxRows: maxRows, cancellationToken: stop.Token);
        }
        finally
        {
            _gate.Release();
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

        Closed = CloseWhenFreeAsync(session);
    }

    private async Task CloseWhenFreeAsync(IDatabaseSession session)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            session.Dispose();
        }
        finally
        {
            _gate.Release();
        }
    }
}
