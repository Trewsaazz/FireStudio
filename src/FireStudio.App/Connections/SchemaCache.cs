using FireStudio.Bridge;

namespace FireStudio.App.Connections;

// The schema outline of one database, for SQL completion: read on the main session the first time
// it is asked for, then kept until the schema changes (Invalidate, see
// ActiveConnection.NotifySchemaChanged). Used from the UI thread only.
//
// When the read fails, asking again returns the same failure until RetryAfter has passed, so
// completion does not query a broken connection on every key.
public sealed class SchemaCache(IDatabaseSession session)
{
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);

    private Task<SchemaOutline>? _outline;
    private long _failedAt;

    // Number of reads started, for tests.
    public int Loads { get; private set; }

    // The outline as read, or null while none has been read since the last change.
    public SchemaOutline? Current => _outline is { IsCompletedSuccessfully: true } outline ? outline.Result : null;

    // The outline, reading it if needed. Ends with CoreException when it cannot be read.
    public Task<SchemaOutline> GetAsync()
    {
        if (_outline is null
            || (_outline.IsFaulted || _outline.IsCanceled) && Environment.TickCount64 - _failedAt >= RetryAfter.TotalMilliseconds)
        {
            Loads++;
            _outline = LoadAsync();
        }
        return _outline;
    }

    // Forgets the outline: the next GetAsync reads it again.
    public void Invalidate() => _outline = null;

    private async Task<SchemaOutline> LoadAsync()
    {
        try
        {
            return await session.GetSchemaOutlineAsync();
        }
        catch
        {
            _failedAt = Environment.TickCount64;
            throw;
        }
    }
}
