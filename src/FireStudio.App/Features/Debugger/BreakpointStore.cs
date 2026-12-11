using System.IO;
using System.Text.Json;
using FireStudio.App.Connections;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Features.Debugger;

// The breakpoint lines of each routine (plan decision D6): kept in %APPDATA%\FireStudio\breakpoints.json for saved
// connections, and in memory only for a connection that was never saved. A line is a 1-based line of the routine's body
// as the editor shows it. Every change is saved at once; a file that cannot be read is moved aside and starts empty.
public sealed class BreakpointStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string? _filePath;
    private readonly ILogger? _logger;

    // scope (saved connection id, or the open connection's id) -> routine key -> lines
    private readonly Dictionary<string, Dictionary<string, int[]>> _lines = [];

    // A null path keeps everything in memory (tests that must not touch %APPDATA%).
    public BreakpointStore(string? filePath, ILogger<BreakpointStore>? logger = null)
    {
        _filePath = filePath;
        _logger = logger;
        Load();
    }

    public static string DefaultPath => Path.Combine(AppDataFolder.Path, "breakpoints.json");

    // The key of a routine: its kind and stored name, so a procedure and a trigger of one name do not mix.
    public static string KeyOf(string kind, string name) => $"{kind}:{name}";

    public IReadOnlyList<int> Get(ActiveConnection connection, string key) =>
        _lines.TryGetValue(ScopeOf(connection), out var routines) && routines.TryGetValue(key, out var lines) ? lines : [];

    // Replaces the lines of a routine (none removes its entry) and saves when the connection is a saved one.
    public void Set(ActiveConnection connection, string key, IEnumerable<int> lines)
    {
        var sorted = lines.Where(l => l >= 1).Distinct().Order().ToArray();
        var scope = ScopeOf(connection);
        if (!_lines.TryGetValue(scope, out var routines))
            _lines[scope] = routines = [];

        if (routines.TryGetValue(key, out var current) && current.SequenceEqual(sorted))
            return;
        if (sorted.Length == 0)
            routines.Remove(key);
        else
            routines[key] = sorted;

        if (connection.SavedConnectionId is not null)
            Save();
    }

    private static string ScopeOf(ActiveConnection connection) =>
        connection.SavedConnectionId is { } saved ? saved.ToString("N") : "open:" + connection.Id.ToString("N");

    private void Load()
    {
        if (_filePath is null || !File.Exists(_filePath))
            return;
        try
        {
            var stored = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, int[]>>>(File.ReadAllText(_filePath), JsonOptions);
            foreach (var (scope, routines) in stored ?? [])
                _lines[scope] = routines.Where(r => r.Value is { Length: > 0 }).ToDictionary(r => r.Key, r => r.Value);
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
            _lines.Clear();
        }
    }

    private void Save()
    {
        if (_filePath is null)
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var saved = _lines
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
