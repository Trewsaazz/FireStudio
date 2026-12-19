using System.IO;
using System.Text;

namespace FireStudio.App.Features.SavedQueries;

public sealed class SharedQueryLibrary
{
    private readonly HashSet<string> _selfWrittenHashes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _inFlightPaths = new(StringComparer.OrdinalIgnoreCase);

    public SharedQueryLibrary(SharedLibraryConfig config)
    {
        Config = config;
    }

    public SharedLibraryConfig Config { get; private set; }

    public bool IsOffline { get; private set; }

    public string? ErrorMessage { get; private set; }

    public IReadOnlyList<SavedQueryEntry> Entries { get; private set; } = [];

    public void UpdateConfig(SharedLibraryConfig config) => Config = config;

    public IReadOnlyList<SavedQueryEntry> Reload()
    {
        var root = Config.FolderPath;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            IsOffline = true;
            ErrorMessage = $"Shared library folder not found: {root}";
            Entries = [];
            return Entries;
        }

        try
        {
            var rootFull = Path.GetFullPath(root);
            var files = Directory.EnumerateFiles(rootFull, "*.sql", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var loaded = new List<SavedQueryEntry>(files.Count);
            foreach (var file in files)
            {
                var relDir = Path.GetDirectoryName(Path.GetRelativePath(rootFull, file)) ?? string.Empty;
                var folder = SavedQueryClassifier.NormalizeFolder(relDir == "." ? string.Empty : relDir);
                var bytes = File.ReadAllBytes(file);
                var hash = SharedQueryFileCodec.ComputeHash(bytes);
                var text = Encoding.UTF8.GetString(bytes);
                var modified = new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero);
                var parsed = SharedQueryFileCodec.Parse(text, Path.GetFileName(file), folder, modified);
                var relPath = SavedQueryClassifier.NormalizeFolder(Path.GetRelativePath(rootFull, file));

                loaded.Add(new SavedQueryEntry(
                    QueryKey: $"shared:{Config.Id}:{relPath}",
                    Query: parsed.Query,
                    Source: SavedQuerySourceKind.SharedFolder,
                    LibraryId: Config.Id,
                    LibraryName: Config.Name,
                    FilePath: file,
                    LastKnownHash: hash,
                    IsReadOnly: Config.IsReadOnly,
                    UnknownDirectives: parsed.UnknownDirectives,
                    Safety: SavedQueryClassifier.Classify(parsed.Query.Sql)));
            }

            IsOffline = false;
            ErrorMessage = null;
            Entries = loaded;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            IsOffline = true;
            ErrorMessage = ex.Message;
            Entries = [];
        }

        return Entries;
    }

    public SavedQueryEntry Create(SavedQuery query)
    {
        if (Config.IsReadOnly)
            throw new InvalidOperationException("Shared library is configured as read-only.");

        var fileName = SharedQueryFileCodec.SanitizeFileName(query.Title);
        var path = SharedQueryFileCodec.ResolveSafePath(Config.FolderPath, query.Folder, fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var counter = 2;
        while (File.Exists(path))
        {
            fileName = $"{stem}_{counter++}.sql";
            path = SharedQueryFileCodec.ResolveSafePath(Config.FolderPath, query.Folder, fileName);
        }

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var serialized = SharedQueryFileCodec.Serialize(query);
        var bytes = Encoding.UTF8.GetBytes(serialized);
        var hash = SharedQueryFileCodec.ComputeHash(bytes);
        RememberSelfWrite(hash);
        WriteFileTracked(path, bytes);
        Reload();

        return Entries.First(e => string.Equals(e.FilePath, path, StringComparison.OrdinalIgnoreCase));
    }

    public SavedQueryEntry? Save(
        SavedQueryEntry entry,
        SavedQuery updated,
        Func<SharedConflictResolution> resolveConflict,
        out bool reloadedExternal)
    {
        reloadedExternal = false;
        if (Config.IsReadOnly || entry.IsReadOnly || string.IsNullOrEmpty(entry.FilePath))
            throw new InvalidOperationException("Shared query is read-only.");

        if (File.Exists(entry.FilePath) && entry.LastKnownHash is not null)
        {
            var diskHash = SharedQueryFileCodec.ComputeHash(File.ReadAllBytes(entry.FilePath));
            if (!string.Equals(diskHash, entry.LastKnownHash, StringComparison.Ordinal))
            {
                var resolution = resolveConflict();
                if (resolution == SharedConflictResolution.ReloadExternal)
                {
                    reloadedExternal = true;
                    Reload();
                    return Entries.FirstOrDefault(e => string.Equals(e.FilePath, entry.FilePath, StringComparison.OrdinalIgnoreCase));
                }

                if (resolution == SharedConflictResolution.SaveAsCopy)
                    return Create(updated with { Title = updated.Title + " (Copy)" });
            }
        }

        var serialized = SharedQueryFileCodec.Serialize(updated, entry.UnknownDirectives);
        var bytes = Encoding.UTF8.GetBytes(serialized);
        var hash = SharedQueryFileCodec.ComputeHash(bytes);
        RememberSelfWrite(hash);

        var dir = Path.GetDirectoryName(entry.FilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        WriteFileTracked(entry.FilePath, bytes);
        Reload();
        return Entries.FirstOrDefault(e => string.Equals(e.FilePath, entry.FilePath, StringComparison.OrdinalIgnoreCase));
    }

    public bool Delete(SavedQueryEntry entry)
    {
        if (Config.IsReadOnly || entry.IsReadOnly || string.IsNullOrEmpty(entry.FilePath))
            return false;

        if (!File.Exists(entry.FilePath))
            return false;

        File.Delete(entry.FilePath);
        Reload();
        return true;
    }

    public bool IsSelfWrittenFile(string path)
    {
        var full = Path.GetFullPath(path);
        lock (_selfWrittenHashes)
        {
            if (_inFlightPaths.Contains(full))
                return true;
        }

        if (!File.Exists(full))
            return false;

        try
        {
            var hash = SharedQueryFileCodec.ComputeHash(File.ReadAllBytes(full));
            lock (_selfWrittenHashes)
                return _selfWrittenHashes.Contains(hash);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void WriteFileTracked(string path, byte[] bytes)
    {
        var full = Path.GetFullPath(path);
        lock (_selfWrittenHashes)
            _inFlightPaths.Add(full);
        try
        {
            File.WriteAllBytes(full, bytes);
        }
        finally
        {
            lock (_selfWrittenHashes)
                _inFlightPaths.Remove(full);
        }
    }

    private void RememberSelfWrite(string hash)
    {
        lock (_selfWrittenHashes)
        {
            if (_selfWrittenHashes.Count > 64)
                _selfWrittenHashes.Clear();
            _selfWrittenHashes.Add(hash);
        }
    }
}
