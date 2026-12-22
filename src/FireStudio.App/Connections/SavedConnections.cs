using Microsoft.Extensions.Logging;

namespace FireStudio.App.Connections;

// The list of saved connections. Every change is written to disk straight away.
public sealed class SavedConnections
{
    private readonly ConnectionStore _store;
    private readonly ILogger<SavedConnections> _logger;
    private readonly List<SavedConnection> _items;

    public SavedConnections(ConnectionStore store, ILogger<SavedConnections> logger)
    {
        _store = store;
        _logger = logger;
        _items = store.Load().Select(Normalize).ToList();
    }

    public IReadOnlyList<SavedConnection> Items => _items;

    public event EventHandler<SavedConnection>? Added;

    public event EventHandler<SavedConnection>? Removed;

    // Raised with the new version after Update; the old one is replaced (same Id).
    public event EventHandler<SavedConnection>? Updated;

    public SavedConnection? Find(Guid id) => _items.FirstOrDefault(c => c.Id == id);

    public void Add(SavedConnection connection)
    {
        connection = Normalize(connection);
        _store.TrySave(_items.Append(connection));
        _items.Add(connection);
        _logger.LogInformation("Saved connection {Name}", connection.Name);
        Added?.Invoke(this, connection);
    }

    // Replaces the saved connection with the same Id.
    public void Update(SavedConnection connection)
    {
        connection = Normalize(connection);
        var index = _items.FindIndex(c => c.Id == connection.Id);
        if (index < 0)
            throw new InvalidOperationException($"No saved connection with id {connection.Id}.");

        var updated = _items.ToArray();
        updated[index] = connection;
        _store.TrySave(updated);
        _items[index] = connection;
        Updated?.Invoke(this, connection);
    }

    public void Remove(SavedConnection connection)
    {
        if (!_items.Any(c => c.Id == connection.Id))
            return;

        _store.TrySave(_items.Where(c => c.Id != connection.Id));
        _items.RemoveAll(c => c.Id == connection.Id);
        _logger.LogInformation("Removed saved connection {Name}", connection.Name);
        Removed?.Invoke(this, connection);
    }

    private static SavedConnection Normalize(SavedConnection connection) =>
        connection.Environment == ConnectionEnvironment.Production && !connection.IsProduction ? connection with { IsProduction = true } : connection;
}
