using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using FireStudio.App.Connections;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Features.Explorer;

public enum FavouriteKind
{
    Object,
    SavedQuery,
}

public sealed record ExplorerFavouriteItem
{
    [JsonConverter(typeof(JsonStringEnumConverter<FavouriteKind>))]
    public FavouriteKind Kind { get; init; }

    [JsonConverter(typeof(JsonStringEnumConverter<DatabaseObjectType>))]
    public DatabaseObjectType ObjectType { get; init; }

    public string Name { get; init; } = string.Empty;

    public string QueryKey { get; init; } = string.Empty;
}

public sealed record DatabaseFavourites(string DatabaseKey, IReadOnlyList<ExplorerFavouriteItem> Items);

/// <summary>
/// Persists per-database pinned Explorer objects and saved queries in explorer-favourites.json.
/// </summary>
public sealed class ExplorerFavouritesStore
{
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly ILogger<ExplorerFavouritesStore> _logger;
    private readonly Dictionary<string, List<ExplorerFavouriteItem>> _byDatabase = new(StringComparer.Ordinal);

    public ExplorerFavouritesStore(string? filePath, ILogger<ExplorerFavouritesStore> logger)
    {
        FilePath = filePath;
        _logger = logger;
        Load();
    }

    public static string DefaultPath => Path.Combine(AppDataFolder.Path, "explorer-favourites.json");

    public string? FilePath { get; }

    public event EventHandler<string>? Changed;

    public static string KeyFor(DatabaseNodeViewModel database)
    {
        if (database.Saved?.Id is { } savedId)
            return $"saved:{savedId:N}";
        if (database.Active?.SavedConnectionId is { } activeSavedId)
            return $"saved:{activeSavedId:N}";
        if (database.Active?.Session.Settings is { } s)
        {
            var host = (s.Host ?? string.Empty).Trim().ToLowerInvariant();
            var db = (s.Database ?? string.Empty).Trim().ToLowerInvariant();
            var ssh = s.Ssh is { } tunnel
                ? $"|ssh:{tunnel.Host.Trim().ToLowerInvariant()}:{tunnel.Port}:{tunnel.User}"
                : string.Empty;
            return $"conn:{host}:{s.Port}:{db}{ssh}";
        }

        return string.Empty;
    }

    public IReadOnlyList<ExplorerFavouriteItem> Get(string databaseKey)
    {
        if (string.IsNullOrEmpty(databaseKey))
            return [];
        return _byDatabase.TryGetValue(databaseKey, out var items) ? items.ToList() : [];
    }

    public bool IsObjectPinned(string databaseKey, DatabaseObjectType type, string name) =>
        !string.IsNullOrEmpty(databaseKey)
        && _byDatabase.TryGetValue(databaseKey, out var items)
        && items.Any(i => i.Kind == FavouriteKind.Object && i.ObjectType == type && string.Equals(i.Name, name, StringComparison.Ordinal));

    public bool IsQueryPinned(string databaseKey, string queryKey) =>
        !string.IsNullOrEmpty(databaseKey)
        && _byDatabase.TryGetValue(databaseKey, out var items)
        && items.Any(i => i.Kind == FavouriteKind.SavedQuery && string.Equals(i.QueryKey, queryKey, StringComparison.Ordinal));

    public bool PinObject(string databaseKey, DatabaseObjectType type, string name)
    {
        if (string.IsNullOrEmpty(databaseKey) || string.IsNullOrWhiteSpace(name))
            return false;

        var list = GetOrCreateList(databaseKey);
        if (list.Any(i => i.Kind == FavouriteKind.Object && i.ObjectType == type && string.Equals(i.Name, name, StringComparison.Ordinal)))
            return false;

        list.Add(new ExplorerFavouriteItem { Kind = FavouriteKind.Object, ObjectType = type, Name = name });
        Save();
        Changed?.Invoke(this, databaseKey);
        return true;
    }

    public bool UnpinObject(string databaseKey, DatabaseObjectType type, string name)
    {
        if (string.IsNullOrEmpty(databaseKey) || !_byDatabase.TryGetValue(databaseKey, out var list))
            return false;

        var removed = list.RemoveAll(i => i.Kind == FavouriteKind.Object && i.ObjectType == type && string.Equals(i.Name, name, StringComparison.Ordinal)) > 0;
        if (!removed)
            return false;

        if (list.Count == 0)
            _byDatabase.Remove(databaseKey);
        Save();
        Changed?.Invoke(this, databaseKey);
        return true;
    }

    public bool PinQuery(string databaseKey, string queryKey)
    {
        if (string.IsNullOrEmpty(databaseKey) || string.IsNullOrWhiteSpace(queryKey))
            return false;

        var list = GetOrCreateList(databaseKey);
        if (list.Any(i => i.Kind == FavouriteKind.SavedQuery && string.Equals(i.QueryKey, queryKey, StringComparison.Ordinal)))
            return false;

        list.Add(new ExplorerFavouriteItem { Kind = FavouriteKind.SavedQuery, QueryKey = queryKey });
        Save();
        Changed?.Invoke(this, databaseKey);
        return true;
    }

    public bool UnpinQuery(string databaseKey, string queryKey)
    {
        if (string.IsNullOrEmpty(databaseKey) || !_byDatabase.TryGetValue(databaseKey, out var list))
            return false;

        var removed = list.RemoveAll(i => i.Kind == FavouriteKind.SavedQuery && string.Equals(i.QueryKey, queryKey, StringComparison.Ordinal)) > 0;
        if (!removed)
            return false;

        if (list.Count == 0)
            _byDatabase.Remove(databaseKey);
        Save();
        Changed?.Invoke(this, databaseKey);
        return true;
    }

    private List<ExplorerFavouriteItem> GetOrCreateList(string databaseKey)
    {
        if (!_byDatabase.TryGetValue(databaseKey, out var list))
        {
            list = [];
            _byDatabase[databaseKey] = list;
        }

        return list;
    }

    private void Load()
    {
        if (string.IsNullOrEmpty(FilePath) || !File.Exists(FilePath))
            return;

        try
        {
            var json = File.ReadAllText(FilePath);
            var envelope = JsonSerializer.Deserialize<StoreEnvelope>(json, JsonOptions);
            if (envelope?.Databases is null)
                return;

            foreach (var entry in envelope.Databases)
            {
                if (string.IsNullOrWhiteSpace(entry.DatabaseKey) || entry.Items is null)
                    continue;

                var valid = entry.Items.Where(i =>
                    (i.Kind == FavouriteKind.Object && !string.IsNullOrWhiteSpace(i.Name))
                    || (i.Kind == FavouriteKind.SavedQuery && !string.IsNullOrWhiteSpace(i.QueryKey)))
                    .ToList();
                if (valid.Count > 0)
                    _byDatabase[entry.DatabaseKey] = valid;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(ex, "Explorer favourites file {FilePath} could not be read; setting it aside", FilePath);
            QuarantineBadFile(FilePath);
        }
    }

    private void Save()
    {
        if (string.IsNullOrEmpty(FilePath))
            return;

        try
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var payload = new StoreEnvelope(
                CurrentVersion,
                _byDatabase.Select(kvp => new DatabaseFavourites(kvp.Key, kvp.Value)).ToList());
            var tempPath = FilePath + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(payload, JsonOptions));
            File.Move(tempPath, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Failed to save explorer favourites to {FilePath}", FilePath);
        }
    }

    private void QuarantineBadFile(string path)
    {
        try
        {
            File.Move(path, path + ".bad", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not move damaged explorer favourites file {FilePath}", path);
        }
    }

    private sealed record StoreEnvelope(int Version, IReadOnlyList<DatabaseFavourites>? Databases);
}
