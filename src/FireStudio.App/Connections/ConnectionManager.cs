using System.Collections.Concurrent;
using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Connections;

// An open session, and the saved connection it was opened from (if any).
public sealed partial class ActiveConnection(IDatabaseSession session, Guid? savedConnectionId, bool isProduction = false, string? colorTag = null, bool isReadOnly = false) : ObservableObject
{
    // Identifies this connection while it is open, e.g. to find its document tabs.
    public Guid Id { get; } = Guid.NewGuid();

    public IDatabaseSession Session { get; } = session;

    // The SQL editors' own connection to this database, opened on their first Run.
    public EditorConnection Editor { get; } = new(session);

    // The connection for syntax checks and estimated plans, opened on first use.
    public CheckerConnection Checker { get; } = new(session);

    // What SQL completion offers for this database, read once and kept until the schema changes.
    public SchemaCache Schema { get; } = new(session);

    // Successful standalone routine executions observed by this connection's trace.
    internal ConcurrentDictionary<(DatabaseObjectType Type, string Name), byte> ObservedRoutines { get; } = new();

    public Guid? SavedConnectionId { get; } = savedConnectionId;

    // Raised after objects were created, changed or dropped: with their type when it is known (an
    // object editor), null when it is not (DDL run in a SQL tab).
    public event EventHandler<DatabaseObjectType?>? SchemaChanged;

    // Forgets the schema outline and tells the explorer, after DDL ran on this database.
    public void NotifySchemaChanged(DatabaseObjectType? type = null)
    {
        Schema.Invalidate();
        if (type is null or DatabaseObjectType.Procedure or DatabaseObjectType.Function or DatabaseObjectType.Package)
            ObservedRoutines.Clear();
        SchemaChanged?.Invoke(this, type);
    }

    // A production database (from its saved connection): the SQL editor asks before committing.
    [ObservableProperty]
    public partial bool IsProduction { get; set; } = isProduction;

    [ObservableProperty]
    public partial string? ColorTag { get; set; } = colorTag;

    [ObservableProperty]
    public partial bool IsReadOnly { get; set; } = isReadOnly || session.Settings.ReadOnly;
}

// Owns every open database session. Several databases can be open at the same time.
public sealed class ConnectionManager(ILogger<ConnectionManager> logger) : IDisposable
{
    private readonly List<ActiveConnection> _connections = [];

    public IReadOnlyList<ActiveConnection> Connections => _connections;

    public event EventHandler<ActiveConnection>? Added;

    public event EventHandler<ActiveConnection>? Removed;

    // Asked before the user disconnects a database (see ExplorerViewModel), e.g. to settle the open
    // transactions of its SQL tabs: false keeps it connected. Disconnect itself never asks.
    public Func<ActiveConnection, Task<bool>>? ConfirmDisconnect { get; set; }

    public ActiveConnection? FindBySavedConnection(Guid savedConnectionId) =>
        _connections.FirstOrDefault(c => c.SavedConnectionId == savedConnectionId);

    public ActiveConnection Add(IDatabaseSession session, Guid? savedConnectionId = null, bool isProduction = false, string? colorTag = null, bool isReadOnly = false)
    {
        var connection = new ActiveConnection(session, savedConnectionId, isProduction, colorTag, isReadOnly);
        _connections.Add(connection);
        logger.LogInformation("Connected to {Database} ({Server})",
            session.Settings.Database, session.Details.ServerVersion);
        Added?.Invoke(this, connection);
        return connection;
    }

    public void Disconnect(ActiveConnection connection)
    {
        if (!_connections.Remove(connection))
            return;

        Removed?.Invoke(this, connection);

        var settings = connection.Session.Settings;
        try
        {
            connection.Editor.Dispose();
            connection.Checker.Dispose();
            connection.Session.Dispose();
            logger.LogInformation("Disconnected from {Database}", settings.Database);
        }
        catch (Exception ex)
        {
            // A failed disconnect must not stop the others from closing.
            logger.LogWarning(ex, "Error while disconnecting from {Database}", settings.Database);
        }
    }

    // Disconnects everything, e.g. when the app exits. Safe to call more than once. Waits (up to
    // 10 s) for editor connections still closing after a cancelled statement, since the core shuts
    // down next.
    public void Dispose()
    {
        var connections = _connections.ToList();
        foreach (var connection in connections)
            Disconnect(connection);

        try
        {
            Task.WaitAll([.. connections.Select(c => c.Editor.Closed), .. connections.Select(c => c.Checker.WhenClosed)], TimeSpan.FromSeconds(10));
        }
        catch (AggregateException ex)
        {
            logger.LogWarning(ex, "Error while closing an editor connection");
        }
    }
}
