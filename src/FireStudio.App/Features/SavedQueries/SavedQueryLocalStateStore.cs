using System.IO;
using System.Text.Json;
using FireStudio.App.Connections;
using FireStudio.App.Features.SqlEditor;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Features.SavedQueries;

public sealed class SavedQueryLocalStateStore
{
    public const int CurrentVersion = 1;
    public const int MaxRevisionsPerQuery = 20;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly ILogger<SavedQueryLocalStateStore> _logger;
    private readonly Dictionary<string, SavedQueryLocalState> _states = new(StringComparer.Ordinal);

    public SavedQueryLocalStateStore(string? filePath, ILogger<SavedQueryLocalStateStore> logger)
    {
        FilePath = filePath;
        _logger = logger;
        Load();
    }

    public static string DefaultPath => Path.Combine(AppDataFolder.Path, "saved-queries-local.json");

    public string? FilePath { get; }

    public event EventHandler? Changed;

    public SavedQueryLocalState Get(string queryKey) =>
        _states.TryGetValue(queryKey, out var state) ? state : new SavedQueryLocalState(queryKey);

    public SavedQueryLocalState RecordRun(
        string queryKey,
        DateTimeOffset when,
        IReadOnlyDictionary<string, SqlParameterValue>? lastParameters = null)
    {
        var current = Get(queryKey);
        var updated = current with
        {
            LastRunUtc = when,
            RunCount = current.RunCount + 1,
            LastParameters = lastParameters is null
                ? current.LastParameters
                : new Dictionary<string, SqlParameterValue>(lastParameters, StringComparer.OrdinalIgnoreCase),
        };
        _states[queryKey] = updated;
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public SavedQueryLocalState SetPinnedOverride(string queryKey, bool? pinned)
    {
        var current = Get(queryKey);
        var updated = current with { PinnedOverride = pinned };
        _states[queryKey] = updated;
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public SavedQueryLocalState RecordRevision(string queryKey, string title, string sql, DateTimeOffset when)
    {
        var current = Get(queryKey);
        var existing = current.Revisions ?? [];
        if (existing.Count > 0 && string.Equals(existing[0].Sql, sql, StringComparison.Ordinal))
            return current;

        var list = new List<SavedQueryRevision>(Math.Min(existing.Count + 1, MaxRevisionsPerQuery))
        {
            new(when, sql, title),
        };
        for (var i = 0; i < existing.Count && list.Count < MaxRevisionsPerQuery; i++)
            list.Add(existing[i]);

        var updated = current with { Revisions = list };
        _states[queryKey] = updated;
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public bool Remove(string queryKey)
    {
        if (!_states.Remove(queryKey))
            return false;
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void Load()
    {
        if (string.IsNullOrEmpty(FilePath) || !File.Exists(FilePath))
            return;

        try
        {
            var json = File.ReadAllText(FilePath);
            var envelope = JsonSerializer.Deserialize<LocalStateEnvelope>(json, JsonOptions);
            if (envelope?.States is null)
                return;

            foreach (var state in envelope.States)
            {
                if (!string.IsNullOrWhiteSpace(state.QueryKey))
                    _states[state.QueryKey] = state;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(ex, "Saved query local state {FilePath} could not be read; setting it aside", FilePath);
            try { File.Move(FilePath, FilePath + ".bad", overwrite: true); }
            catch (Exception moveEx) when (moveEx is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(moveEx, "Could not move damaged local state file {FilePath}", FilePath);
            }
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

            var tempPath = FilePath + ".tmp";
            var json = JsonSerializer.Serialize(new LocalStateEnvelope(CurrentVersion, _states.Values.ToList()), JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Failed to save query local state to {FilePath}", FilePath);
        }
    }

    private sealed record LocalStateEnvelope(int Version, IReadOnlyList<SavedQueryLocalState>? States);
}
