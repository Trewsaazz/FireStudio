using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using FireStudio.App.Connections;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Features.SavedQueries;

public sealed class SavedQueryStore
{
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly ILogger<SavedQueryStore> _logger;
    private readonly List<SavedQuery> _queries = [];
    private readonly List<SharedLibraryConfig> _sharedLibraries = [];

    public SavedQueryStore(string? filePath, ILogger<SavedQueryStore> logger)
    {
        FilePath = filePath;
        _logger = logger;
        Load();
    }

    public static string DefaultPath => Path.Combine(AppDataFolder.Path, "saved-queries.json");

    public string? FilePath { get; }

    public IReadOnlyList<SavedQuery> Queries => _queries;

    public IReadOnlyList<SharedLibraryConfig> SharedLibraries => _sharedLibraries;

    public event EventHandler? Changed;

    public SavedQuery Add(SavedQuery query)
    {
        var normalized = Normalize(query);
        _queries.Add(normalized);
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
        return normalized;
    }

    public SavedQuery? Update(SavedQuery updated)
    {
        var index = _queries.FindIndex(q => q.Id == updated.Id);
        if (index < 0)
            return null;

        var normalized = Normalize(updated);
        if (Equals(_queries[index], normalized))
            return normalized;

        _queries[index] = normalized;
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
        return normalized;
    }

    public bool Remove(Guid id)
    {
        var removed = _queries.RemoveAll(q => q.Id == id) > 0;
        if (!removed)
            return false;

        Save();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public SavedQuery? Duplicate(Guid id, string copySuffix = " (Copy)")
    {
        var existing = _queries.FirstOrDefault(q => q.Id == id);
        if (existing is null)
            return null;

        var now = DateTimeOffset.UtcNow;
        var copy = existing with
        {
            Id = Guid.NewGuid(),
            Title = existing.Title + copySuffix,
            IsPinned = false,
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        return Add(copy);
    }

    public int RenameFolder(string oldFolder, string newFolder)
    {
        var from = SavedQueryClassifier.NormalizeFolder(oldFolder);
        var to = SavedQueryClassifier.NormalizeFolder(newFolder);
        if (string.IsNullOrEmpty(from) || string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
            return 0;

        var changed = 0;
        for (var i = 0; i < _queries.Count; i++)
        {
            var current = _queries[i];
            if (string.Equals(current.Folder, from, StringComparison.OrdinalIgnoreCase))
            {
                _queries[i] = current with { Folder = to, UpdatedUtc = DateTimeOffset.UtcNow };
                changed++;
            }
            else if (current.Folder.StartsWith(from + "/", StringComparison.OrdinalIgnoreCase))
            {
                var suffix = current.Folder[(from.Length + 1)..];
                var updated = string.IsNullOrEmpty(to) ? suffix : $"{to}/{suffix}";
                _queries[i] = current with { Folder = updated, UpdatedUtc = DateTimeOffset.UtcNow };
                changed++;
            }
        }

        if (changed > 0)
        {
            Save();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return changed;
    }

    public int DeleteFolder(string folder)
    {
        var target = SavedQueryClassifier.NormalizeFolder(folder);
        if (string.IsNullOrEmpty(target))
            return 0;

        var slash = target.LastIndexOf('/');
        var parent = slash > 0 ? target[..slash] : string.Empty;
        var changed = 0;
        for (var i = 0; i < _queries.Count; i++)
        {
            var current = _queries[i];
            if (string.Equals(current.Folder, target, StringComparison.OrdinalIgnoreCase))
            {
                _queries[i] = current with { Folder = parent, UpdatedUtc = DateTimeOffset.UtcNow };
                changed++;
            }
            else if (current.Folder.StartsWith(target + "/", StringComparison.OrdinalIgnoreCase))
            {
                var suffix = current.Folder[(target.Length + 1)..];
                var updated = string.IsNullOrEmpty(parent) ? suffix : $"{parent}/{suffix}";
                _queries[i] = current with { Folder = updated, UpdatedUtc = DateTimeOffset.UtcNow };
                changed++;
            }
        }

        if (changed > 0)
        {
            Save();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return changed;
    }

    public void AddSharedLibrary(SharedLibraryConfig config)
    {
        if (_sharedLibraries.Any(l => l.Id == config.Id))
            return;
        _sharedLibraries.Add(config);
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool UpdateSharedLibrary(SharedLibraryConfig config)
    {
        var index = _sharedLibraries.FindIndex(l => l.Id == config.Id);
        if (index < 0)
            return false;
        _sharedLibraries[index] = config;
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool RemoveSharedLibrary(Guid id)
    {
        if (_sharedLibraries.RemoveAll(l => l.Id == id) == 0)
            return false;
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private static SavedQuery Normalize(SavedQuery query) =>
        query with
        {
            Title = query.Title.Trim(),
            Description = query.Description.Trim(),
            Folder = SavedQueryClassifier.NormalizeFolder(query.Folder),
            Tags = SavedQueryClassifier.NormalizeTags(query.Tags),
            Parameters = SavedQueryClassifier.ReconcileParameters(query.Sql, query.Parameters),
        };

    private void Load()
    {
        if (string.IsNullOrEmpty(FilePath) || !File.Exists(FilePath))
            return;

        try
        {
            var json = File.ReadAllText(FilePath);
            var envelope = JsonSerializer.Deserialize<StoreEnvelope>(json, JsonOptions);
            if (envelope is null)
                return;

            if (envelope.Queries is not null)
            {
                foreach (var query in envelope.Queries)
                {
                    if (!string.IsNullOrWhiteSpace(query.Title))
                        _queries.Add(Normalize(query));
                }
            }

            if (envelope.SharedLibraries is not null)
                _sharedLibraries.AddRange(envelope.SharedLibraries.Where(l => !string.IsNullOrWhiteSpace(l.FolderPath)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(ex, "Saved queries file {FilePath} could not be read; setting it aside", FilePath);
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

            var tempPath = FilePath + ".tmp";
            var json = JsonSerializer.Serialize(new StoreEnvelope(CurrentVersion, _queries, _sharedLibraries), JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Failed to save queries to {FilePath}", FilePath);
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
            _logger.LogWarning(ex, "Could not move damaged saved queries file {FilePath}", path);
        }
    }

    private sealed record StoreEnvelope(
        int Version,
        IReadOnlyList<SavedQuery>? Queries,
        IReadOnlyList<SharedLibraryConfig>? SharedLibraries);
}
