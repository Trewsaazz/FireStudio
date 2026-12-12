using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using FireStudio.App.Connections;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Features.Debugger;

// One breakpoint on a 1-based line of a routine body (plan sections 7.5 and 10.4).
public sealed record Breakpoint(int Line, bool Enabled = true, string? Condition = null, int? HitCount = null, string? LogMessage = null)
{
    [JsonIgnore]
    public bool HasCondition => !string.IsNullOrWhiteSpace(Condition);

    [JsonIgnore]
    public bool HasHitCount => HitCount is > 0;

    [JsonIgnore]
    public bool IsLogpoint => !string.IsNullOrWhiteSpace(LogMessage);

    [JsonIgnore]
    public bool IsPlain => Enabled && !HasCondition && !HasHitCount && !IsLogpoint;

    public string Summary()
    {
        var parts = new List<string>(3);
        if (HasCondition)
            parts.Add($"when {Condition!.Trim()}");
        if (HasHitCount)
            parts.Add($"hit == {HitCount}");
        if (IsLogpoint)
            parts.Add($"log \"{LogMessage!.Trim()}\"");
        return string.Join(" · ", parts);
    }
}

// The breakpoints of each routine (plan decision D6): kept in %APPDATA%\FireStudio\breakpoints.json for saved
// connections, and in memory only for a connection that was never saved. A line is a 1-based line of the routine's body
// as the editor shows it. Every change is saved at once; a file that cannot be read is moved aside and starts empty.
// Older files holding plain line arrays are upgraded on load.
public sealed class BreakpointStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string? _filePath;
    private readonly ILogger? _logger;

    // scope (saved connection id, or the open connection's id) -> routine key -> breakpoints
    private readonly Dictionary<string, Dictionary<string, Breakpoint[]>> _entries = [];

    // A null path keeps everything in memory (tests that must not touch %APPDATA%).
    public BreakpointStore(string? filePath, ILogger<BreakpointStore>? logger = null)
    {
        _filePath = filePath;
        _logger = logger;
        Load();
    }

    public static string DefaultPath => Path.Combine(AppDataFolder.Path, "breakpoints.json");

    // The key of a routine: its kind, optional package and stored name, so routines of one name do not mix.
    public static string KeyOf(string kind, string name, string? package = null) =>
        string.IsNullOrEmpty(package) ? $"{kind}:{name}" : $"PACKAGE:{package}.{kind}:{name}";

    public IReadOnlyList<Breakpoint> GetBreakpoints(ActiveConnection connection, string key) =>
        _entries.TryGetValue(ScopeOf(connection), out var routines) && routines.TryGetValue(key, out var items) ? items : [];

    public IReadOnlyList<int> Get(ActiveConnection connection, string key) =>
        [.. GetBreakpoints(connection, key).Select(b => b.Line)];

    // Replaces the breakpoints of a routine (none removes its entry) and saves when the connection is a saved one.
    public void SetBreakpoints(ActiveConnection connection, string key, IEnumerable<Breakpoint> breakpoints)
    {
        var sorted = breakpoints
            .Where(b => b.Line >= 1)
            .GroupBy(b => b.Line)
            .Select(g => g.Last())
            .OrderBy(b => b.Line)
            .ToArray();
        var scope = ScopeOf(connection);
        if (!_entries.TryGetValue(scope, out var routines))
            _entries[scope] = routines = [];

        if (routines.TryGetValue(key, out var current) && current.SequenceEqual(sorted))
            return;
        if (sorted.Length == 0)
            routines.Remove(key);
        else
            routines[key] = sorted;

        if (connection.SavedConnectionId is not null)
            Save();
    }

    // Replaces the lines of a routine while keeping condition/hit-count/log-message metadata on lines that remain.
    public void Set(ActiveConnection connection, string key, IEnumerable<int> lines)
    {
        var existing = GetBreakpoints(connection, key).ToDictionary(b => b.Line);
        var updated = lines.Where(l => l >= 1).Distinct().Order()
            .Select(l => existing.TryGetValue(l, out var kept) ? kept : new Breakpoint(l));
        SetBreakpoints(connection, key, updated);
    }

    private static string ScopeOf(ActiveConnection connection) =>
        connection.SavedConnectionId is { } saved ? saved.ToString("N") : "open:" + connection.Id.ToString("N");

    private void Load()
    {
        if (_filePath is null || !File.Exists(_filePath))
            return;
        try
        {
            var stored = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, JsonElement[]>>>(File.ReadAllText(_filePath), JsonOptions);
            foreach (var (scope, routines) in stored ?? [])
            {
                var map = new Dictionary<string, Breakpoint[]>();
                foreach (var (key, elements) in routines)
                {
                    if (elements is not { Length: > 0 })
                        continue;
                    var list = new List<Breakpoint>(elements.Length);
                    foreach (var el in elements)
                    {
                        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var line) && line >= 1)
                            list.Add(new Breakpoint(line));
                        else if (el.ValueKind == JsonValueKind.Object)
                        {
                            var bp = el.Deserialize<Breakpoint>(JsonOptions);
                            if (bp is { Line: >= 1 })
                                list.Add(bp);
                        }
                    }
                    if (list.Count > 0)
                        map[key] = [.. list.OrderBy(b => b.Line)];
                }
                if (map.Count > 0)
                    _entries[scope] = map;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            var backup = _filePath + ".bad";
            _logger?.LogWarning(ex, "{File} is damaged; moved it to {Backup}", _filePath, backup);
            try
            {
                File.Move(_filePath, backup, overwrite: true);
            }
            catch (Exception moveError) when (moveError is IOException or UnauthorizedAccessException)
            {
                _logger?.LogWarning(moveError, "Could not move {File} aside", _filePath);
            }
            _entries.Clear();
        }
    }

    private void Save()
    {
        if (_filePath is null)
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var saved = _entries
                .Where(s => !s.Key.StartsWith("open:", StringComparison.Ordinal) && s.Value.Count > 0)
                .ToDictionary(s => s.Key, s => s.Value);
            var temporary = _filePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(saved, JsonOptions));
            File.Move(temporary, _filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The breakpoints still apply for this session.
            _logger?.LogWarning(ex, "Could not save the breakpoints to {File}", _filePath);
        }
    }
}
