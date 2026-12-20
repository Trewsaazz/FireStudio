using System.IO;
using System.Text.Json;
using FireStudio.App.Connections;
using FireStudio.Bridge;

namespace FireStudio.App.Features.TableData;

public sealed class TableColumnState
{
    public string Name { get; set; } = string.Empty;

    public double? Width { get; set; }

    public int DisplayIndex { get; set; }

    public bool IsHidden { get; set; }
}

public sealed class TableViewState
{
    public List<TableColumnState> Columns { get; set; } = [];

    public int FrozenColumnCount { get; set; }
}

// How each table's grid was last laid out (hidden, ordered, sized and frozen columns), kept in
// table-view-state.json so it comes back the next time the table is opened.
public sealed class TableViewStateStore
{
    private const int MaxTables = 500;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _filePath;
    private readonly object _gate = new();
    private readonly Dictionary<string, TableViewState> _states;
    private readonly List<string> _order;

    public TableViewStateStore(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(AppDataFolder.Path, "table-view-state.json")
            : Path.GetFullPath(filePath);
        (_states, _order) = Load();
    }

    public TableViewState? Get(ConnectionSettings database, string table)
    {
        lock (_gate)
            return _states.TryGetValue(KeyOf(database, table), out var state) ? Clone(state) : null;
    }

    public void Save(ConnectionSettings database, string table, TableViewState state)
    {
        lock (_gate)
        {
            var key = KeyOf(database, table);
            if (_states.ContainsKey(key))
                _order.Remove(key);
            _states[key] = Clone(state);
            _order.Add(key);
            while (_order.Count > MaxTables)
            {
                _states.Remove(_order[0]);
                _order.RemoveAt(0);
            }
            Write();
        }
    }

    public void Reset(ConnectionSettings database, string table)
    {
        lock (_gate)
        {
            var key = KeyOf(database, table);
            if (_states.Remove(key))
            {
                _order.Remove(key);
                Write();
            }
        }
    }

    private static string KeyOf(ConnectionSettings database, string table) => JsonSerializer.Serialize(new
    {
        Host = (database.Host ?? string.Empty).ToLowerInvariant(),
        database.Port,
        Database = string.IsNullOrEmpty(database.Host) ? (database.Database ?? string.Empty).ToLowerInvariant() : database.Database,
        Table = table,
    }) + (database.Ssh is { } ssh ? JsonSerializer.Serialize(new { ssh.Host, ssh.Port, ssh.User }) : string.Empty);

    private static TableViewState Clone(TableViewState state) => new()
    {
        FrozenColumnCount = state.FrozenColumnCount,
        Columns = [.. state.Columns.Select(c => new TableColumnState
        {
            Name = c.Name,
            Width = c.Width,
            DisplayIndex = c.DisplayIndex,
            IsHidden = c.IsHidden,
        })],
    };

    private (Dictionary<string, TableViewState>, List<string>) Load()
    {
        var states = new Dictionary<string, TableViewState>(StringComparer.Ordinal);
        var order = new List<string>();
        if (!File.Exists(_filePath))
            return (states, order);

        try
        {
            var read = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(_filePath), JsonOptions) ?? [];
            foreach (var entry in read.Where(e => e is not null && !string.IsNullOrEmpty(e.Key) && e.State?.Columns is not null))
            {
                entry.State.Columns.RemoveAll(c => c is null || string.IsNullOrEmpty(c.Name));
                if (states.TryAdd(entry.Key, entry.State))
                    order.Add(entry.Key);
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            states.Clear();
            order.Clear();
        }
        return (states, order);
    }

    private void Write()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var entries = _order.Select(key => new Entry { Key = key, State = _states[key] }).ToList();
            var temporary = _filePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(entries, JsonOptions));
            File.Move(temporary, _filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The layout still applies for this session.
        }
    }

    private sealed class Entry
    {
        public string Key { get; set; } = string.Empty;

        public TableViewState State { get; set; } = new();
    }
}
