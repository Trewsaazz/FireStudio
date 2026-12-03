using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.Json;
using FireStudio.App.Connections;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Features.History;

// Every statement the SQL editors ran, newest first, kept in %APPDATA%\FireStudio\history.jsonl:
// one JSON object per line, appended as statements run (so nothing is rewritten while working),
// and cut back to the newest MaxEntries when FireStudio starts. Passwords are hidden before an
// entry is kept. A file that cannot be read or written is logged and otherwise ignored.
public sealed class QueryHistory
{
    public const int DefaultMaxEntries = 5000;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly ILogger<QueryHistory> _logger;
    private readonly int _maxEntries;

    public QueryHistory(string filePath, ILogger<QueryHistory> logger, int maxEntries = DefaultMaxEntries)
    {
        FilePath = filePath;
        _logger = logger;
        _maxEntries = maxEntries;
        Load();
    }

    public static string DefaultPath { get; } = Path.Combine(AppDataFolder.Path, "history.jsonl");

    public string FilePath { get; }

    // Newest first.
    public ObservableCollection<QueryHistoryEntry> Entries { get; } = [];

    public void Add(QueryHistoryEntry entry)
    {
        entry = entry with { Sql = SqlRedaction.Redact(entry.Sql) };
        Entries.Insert(0, entry);
        while (Entries.Count > _maxEntries)
            Entries.RemoveAt(Entries.Count - 1);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.AppendAllText(FilePath, JsonSerializer.Serialize(entry, JsonOptions) + "\n", Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Couldn't add to the query history in {File}", FilePath);
        }
    }

    private void Load()
    {
        string[] lines;
        try
        {
            if (!File.Exists(FilePath))
                return;
            lines = File.ReadAllLines(FilePath, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Couldn't read the query history from {File}", FilePath);
            return;
        }

        List<QueryHistoryEntry> entries = [];
        var damaged = 0;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            try
            {
                if (JsonSerializer.Deserialize<QueryHistoryEntry>(line, JsonOptions) is { } entry)
                    entries.Add(entry);
                else
                    damaged++;
            }
            catch (JsonException)
            {
                damaged++;
            }
        }
        if (damaged > 0)
            _logger.LogWarning("Skipped {Count} damaged lines in {File}", damaged, FilePath);

        var kept = entries.Skip(Math.Max(0, entries.Count - _maxEntries)).ToList();
        for (var i = kept.Count - 1; i >= 0; i--)
            Entries.Add(kept[i]);

        if (kept.Count < entries.Count || damaged > 0)
            Compact(kept);
    }

    // Rewrites the file with only these entries (oldest first), atomically.
    private void Compact(List<QueryHistoryEntry> oldestFirst)
    {
        try
        {
            var temporary = FilePath + ".tmp";
            File.WriteAllLines(temporary, oldestFirst.Select(entry => JsonSerializer.Serialize(entry, JsonOptions)), new UTF8Encoding(false));
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Couldn't compact the query history in {File}", FilePath);
        }
    }
}
