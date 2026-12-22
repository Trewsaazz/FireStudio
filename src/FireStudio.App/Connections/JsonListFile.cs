using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Connections;

// A list of records kept in a JSON file under the user's profile:
// { "version": 1, "<listName>": [ ... ] }
public abstract class JsonListFile<T>(string filePath, string listName, ILogger logger, int retryDelayMs = 200)
{
    private const int FormatVersion = 1;
    private const int MaxLoadAttempts = 4;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public string FilePath { get; } = filePath;

    public bool IsReadOnly { get; private set; }

    protected static string DefaultPathFor(string fileName) => Path.Combine(AppDataFolder.Path, fileName);

    // Returns the stored items, or none if the file does not exist yet. A damaged file is set aside
    // as <name>.bad (so nothing is silently lost) and treated as empty. A temporarily locked file is
    // retried; if still locked it stays untouched and future saves become logged no-ops.
    public IReadOnlyList<T> Load()
    {
        if (!File.Exists(FilePath))
            return [];

        string? content = null;
        for (var attempt = 1; attempt <= MaxLoadAttempts; attempt++)
        {
            try
            {
                content = File.ReadAllText(FilePath);
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == MaxLoadAttempts)
                {
                    logger.LogWarning(ex, "{File} could not be read; keeping it untouched for this session", FilePath);
                    IsReadOnly = true;
                    return [];
                }
                if (retryDelayMs > 0)
                    Thread.Sleep(retryDelayMs);
            }
        }

        try
        {
            var root = JsonNode.Parse(content!) as JsonObject
                ?? throw new JsonException("Expected a JSON object.");
            return root[listName]?.Deserialize<List<T>>(JsonOptions) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            var backup = FilePath + ".bad";
            logger.LogWarning(ex, "{File} is damaged; moved it to {Backup}", FilePath, backup);
            File.Move(FilePath, backup, overwrite: true);
            return [];
        }
    }

    // Replaces the file atomically: a crash mid-save leaves the previous version intact.
    public void Save(IEnumerable<T> items)
    {
        if (IsReadOnly)
        {
            logger.LogWarning("{File} was locked when loaded; skipping save to avoid overwriting it", FilePath);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);

        var root = new JsonObject
        {
            ["version"] = FormatVersion,
            [listName] = JsonSerializer.SerializeToNode(items.ToList(), JsonOptions),
        };

        AtomicFile.WriteAllText(FilePath, root.ToJsonString(JsonOptions));
    }

    public bool TrySave(IEnumerable<T> items)
    {
        try
        {
            Save(items);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not save {File}", FilePath);
            return false;
        }
    }
}
