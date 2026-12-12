using FireStudio.Bridge;

namespace FireStudio.App.Connections;

// The connection shared by syntax checking, Explain Plan and metadata searches: another session with the same settings,
// opened on first use and closed when no SQL tab on the database is left (Close) or on
// disconnect (Dispose). Being separate, checking never waits behind a running query and never
// touches a tab's transaction. One operation at a time, so cancellation applies to its own request.
//
// When the session cannot be opened (a server that allows no more connections, say), the checker
// is unavailable: checks fail at once, without trying again, until Close or a minute has passed.
public sealed class CheckerConnection(IDatabaseSession main) : IDisposable
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _lock = new();
    private IDatabaseSession? _session;
    private CoreException? _openFailure;
    private long _openFailedAt;
    private bool _isDisposed;
    private Task _closed = Task.CompletedTask;

    public bool IsUnavailable
    {
        get
        {
            lock (_lock)
                return _openFailure is not null;
        }
    }

    // Completes once every Close (and Dispose) so far has closed the session.
    public Task WhenClosed
    {
        get
        {
            lock (_lock)
                return _closed;
        }
    }

    // Prepares the statement on the checker session (opening it first if needed): the problem
    // Firebird finds, or null. Throws CoreException when the session cannot be opened or was lost
    // (then it is closed, and the next check opens another), OperationCanceledException when
    // cancelled while waiting its turn.
    public Task<SqlProblem?> CheckAsync(string sql, CancellationToken cancellationToken) =>
        UseAsync(sql, static (session, text, token) => session.CheckAsync(text, token), cancellationToken);

    public Task<ExecutionPlanData> GetExecutionPlanAsync(string sql, CancellationToken cancellationToken) =>
        UseAsync(sql, static (session, text, token) => session.GetExecutionPlanAsync(text, token), cancellationToken);

    public Task<MetadataSearchData> SearchMetadataAsync(string text, int limit, CancellationToken cancellationToken) =>
        UseAsync(text, (session, term, token) => session.SearchMetadataAsync(term, limit, token), cancellationToken);

    private async Task<T> UseAsync<T>(string text, Func<IDatabaseSession, string, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            IDatabaseSession? session;
            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_isDisposed, this);
                if (_openFailure is { } failure && Environment.TickCount64 - _openFailedAt < RetryAfter.TotalMilliseconds)
                    throw failure;
                session = _session;
            }

            if (session is null)
            {
                try
                {
                    session = await main.OpenAnotherAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (CoreException ex)
                {
                    lock (_lock)
                    {
                        _openFailure = ex;
                        _openFailedAt = Environment.TickCount64;
                    }
                    throw;
                }
                lock (_lock)
                {
                    _openFailure = null;
                    if (_isDisposed)
                    {
                        session.Dispose();
                        throw new ObjectDisposedException(nameof(CheckerConnection));
                    }
                    _session = session;
                }
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return await operation(session, text, cancellationToken).ConfigureAwait(false);
            }
            catch (CoreException ex) when (ex.Kind is not CoreErrorKind.Database)
            {
                TakeSession()?.Dispose();
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    // Closes the session once the running check (if any) has finished; the next check opens it again.
    public void Close()
    {
        lock (_lock)
        {
            _openFailure = null;
            _closed = Task.WhenAll(_closed, CloseWhenFreeAsync());
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_isDisposed)
                return;
            _isDisposed = true;
            _closed = Task.WhenAll(_closed, CloseWhenFreeAsync());
        }
    }

    private async Task CloseWhenFreeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            TakeSession()?.Dispose();
        }
        catch (Exception)
        {
            // Closing a session that is already gone must not fail Close or Dispose.
        }
        finally
        {
            _gate.Release();
        }
    }

    private IDatabaseSession? TakeSession()
    {
        lock (_lock)
        {
            var session = _session;
            _session = null;
            return session;
        }
    }
}
