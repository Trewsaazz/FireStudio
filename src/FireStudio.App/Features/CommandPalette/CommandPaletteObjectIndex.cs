using FireStudio.App.Connections;
using FireStudio.App.Features.Explorer;
using FireStudio.Bridge;

namespace FireStudio.App.Features.CommandPalette;

public sealed record IndexedDatabaseObject(
    DatabaseNodeViewModel Database,
    ActiveConnection Connection,
    DatabaseObjectType Type,
    string Name,
    string? Parent = null);

/// <summary>
/// Caches searchable database objects per active connection, reusing SchemaCache and loaded Explorer folders.
/// </summary>
public sealed class CommandPaletteObjectIndex
{
    private static readonly DatabaseObjectType[] ExtraTypes =
    [
        DatabaseObjectType.Trigger,
        DatabaseObjectType.Generator,
        DatabaseObjectType.Domain,
        DatabaseObjectType.Exception,
        DatabaseObjectType.Role,
        DatabaseObjectType.Index,
    ];

    private sealed class CacheEntry
    {
        public List<IndexedDatabaseObject> Items { get; } = [];
        public HashSet<(DatabaseObjectType Type, string Name)> Seen { get; } = new(ObjectKeyComparer.Instance);
        public bool IsComplete { get; set; }
    }

    private sealed class ObjectKeyComparer : IEqualityComparer<(DatabaseObjectType Type, string Name)>
    {
        public static readonly ObjectKeyComparer Instance = new();

        public bool Equals((DatabaseObjectType Type, string Name) x, (DatabaseObjectType Type, string Name) y) =>
            x.Type == y.Type && string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((DatabaseObjectType Type, string Name) obj) =>
            HashCode.Combine(obj.Type, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name));
    }

    private readonly Dictionary<ActiveConnection, CacheEntry> _entries = [];
    private readonly Dictionary<ActiveConnection, EventHandler<DatabaseObjectType?>> _schemaHandlers = [];

    public CommandPaletteObjectIndex(ConnectionManager connections)
    {
        foreach (var active in connections.Connections)
            HookConnection(active);

        connections.Added += (_, active) => HookConnection(active);
        connections.Removed += (_, active) => UnhookConnection(active);
    }

    public IReadOnlyList<IndexedDatabaseObject> GetCached(IEnumerable<DatabaseNodeViewModel> databases)
    {
        var results = new List<IndexedDatabaseObject>();
        foreach (var database in databases)
        {
            if (database.Active is { } active && _entries.TryGetValue(active, out var entry))
                results.AddRange(entry.Items);
        }

        return results;
    }

    public async Task EnsureLoadedAsync(
        IReadOnlyList<DatabaseNodeViewModel> databases,
        Action onProgress,
        CancellationToken cancellationToken)
    {
        foreach (var database in databases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (database.Active is not { } active)
                continue;

            if (_entries.TryGetValue(active, out var existing) && existing.IsComplete)
                continue;

            var entry = existing ?? new CacheEntry();
            _entries[active] = entry;

            try
            {
                var outline = await active.Schema.GetAsync();
                cancellationToken.ThrowIfCancellationRequested();
                if (!ReferenceEquals(_entries.GetValueOrDefault(active), entry))
                    continue;

                foreach (var relation in outline.Relations)
                {
                    if (!relation.IsSystem)
                        AddItem(entry, database, active, relation.IsView ? DatabaseObjectType.View : DatabaseObjectType.Table, relation.Name);
                }

                foreach (var routine in outline.Routines)
                {
                    if (routine.IsSystem || !string.IsNullOrEmpty(routine.Package))
                        continue;

                    var type = routine.Kind == OutlineRoutineKind.Procedure
                        ? DatabaseObjectType.Procedure
                        : DatabaseObjectType.Function;
                    AddItem(entry, database, active, type, routine.Name);
                }

                foreach (var package in outline.Packages)
                {
                    if (!package.IsSystem)
                        AddItem(entry, database, active, DatabaseObjectType.Package, package.Name);
                }

                onProgress();
            }
            catch (CoreException)
            {
                // Keep going so other databases or object folders can still be indexed.
            }

            foreach (var type in ExtraTypes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ReferenceEquals(_entries.GetValueOrDefault(active), entry))
                    break;

                var loadedFolder = database.Children.OfType<ObjectFolderNode>()
                    .FirstOrDefault(f => f.Type == type && f.IsLoaded);
                if (loadedFolder is not null)
                {
                    foreach (var node in loadedFolder.Children.OfType<ObjectNode>())
                        AddItem(entry, database, active, type, node.Name, node.Parent);
                    continue;
                }

                try
                {
                    var items = await active.Session.ListObjectsAsync(type, includeSystem: false, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(_entries.GetValueOrDefault(active), entry))
                        break;

                    foreach (var info in items)
                        AddItem(entry, database, active, info.Type, info.Name, info.Parent);
                }
                catch (CoreException)
                {
                    // Skip object types that fail to list on this server/user.
                }
            }

            if (ReferenceEquals(_entries.GetValueOrDefault(active), entry))
            {
                entry.IsComplete = true;
                onProgress();
            }
        }
    }

    private static void AddItem(
        CacheEntry entry,
        DatabaseNodeViewModel database,
        ActiveConnection active,
        DatabaseObjectType type,
        string name,
        string? parent = null)
    {
        if (entry.Seen.Add((type, name)))
            entry.Items.Add(new IndexedDatabaseObject(database, active, type, name, parent));
    }

    private void HookConnection(ActiveConnection active)
    {
        if (_schemaHandlers.ContainsKey(active))
            return;

        EventHandler<DatabaseObjectType?> handler = (_, _) => _entries.Remove(active);
        _schemaHandlers[active] = handler;
        active.SchemaChanged += handler;
    }

    private void UnhookConnection(ActiveConnection active)
    {
        _entries.Remove(active);
        if (_schemaHandlers.Remove(active, out var handler))
            active.SchemaChanged -= handler;
    }
}
