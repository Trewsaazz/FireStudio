using FireStudio.Bridge;

namespace FireStudio.App.Connections;

// The syntax check's own connection to one database: another session with the same settings,
// opened on the first check and closed when no SQL tab on the database is left (Close) or on
// disconnect (Dispose). Being separate, checking never waits behind a running query and never
// touches a tab's transaction. One check at a time; a check only prepares, so it is quick.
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
    public async Task<SqlProblem?> CheckAsync(string sql, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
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
                    session = await main.OpenAnotherAsync(CancellationToken.None);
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
                return await session.CheckAsync(sql, cancellationToken);
            }
            catch (CoreException)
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
