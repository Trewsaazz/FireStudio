using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FireStudio.App.Features.SavedQueries;

public sealed record BundleImportResult(int Added, int Updated, int Skipped);

public static class QueryBundleSerializer
{
    public const int BundleVersion = 1;
    public const int MaxZipEntries = 500;
    public const long MaxEntryBytes = 2 * 1024 * 1024;
    public const long MaxTotalZipBytes = 20 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public static void ExportJson(string filePath, IReadOnlyList<SavedQuery> queries)
    {
        var json = JsonSerializer.Serialize(new BundleEnvelope(BundleVersion, queries), JsonOptions);
        File.WriteAllText(filePath, json, Encoding.UTF8);
    }

    public static IReadOnlyList<SavedQuery> ImportJson(string filePath)
    {
        var json = File.ReadAllText(filePath, Encoding.UTF8);
        var envelope = JsonSerializer.Deserialize<BundleEnvelope>(json, JsonOptions);
        if (envelope?.Queries is null)
            return [];

        return envelope.Queries
            .Where(q => !string.IsNullOrWhiteSpace(q.Title))
            .Select(q => q with
            {
                Id = q.Id == Guid.Empty ? Guid.NewGuid() : q.Id,
                Title = q.Title.Trim(),
                Description = q.Description.Trim(),
                Folder = SavedQueryClassifier.NormalizeFolder(q.Folder),
                Tags = SavedQueryClassifier.NormalizeTags(q.Tags),
                Parameters = SavedQueryClassifier.ReconcileParameters(q.Sql, q.Parameters),
            })
            .ToList();
    }

    public static void ExportZip(string filePath, IReadOnlyList<SavedQuery> queries)
    {
        if (File.Exists(filePath))
            File.Delete(filePath);

        var usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var archive = ZipFile.Open(filePath, ZipArchiveMode.Create);
        foreach (var query in queries)
        {
            var folder = SavedQueryClassifier.NormalizeFolder(query.Folder);
            var fileName = SharedQueryFileCodec.SanitizeFileName(query.Title);
            var stem = Path.GetFileNameWithoutExtension(fileName);
            var entryName = string.IsNullOrEmpty(folder) ? fileName : $"{folder}/{fileName}";
            var counter = 2;
            while (!usedPaths.Add(entryName))
            {
                var alt = $"{stem}_{counter++}.sql";
                entryName = string.IsNullOrEmpty(folder) ? alt : $"{folder}/{alt}";
            }

            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using var stream = entry.Open();
            using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write(SharedQueryFileCodec.Serialize(query));
        }
    }

    public static IReadOnlyList<SavedQuery> ImportZip(string filePath)
    {
        using var archive = ZipFile.OpenRead(filePath);
        if (archive.Entries.Count > MaxZipEntries)
            throw new InvalidOperationException($"Bundle exceeds maximum of {MaxZipEntries} entries.");

        var sandboxRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "firestudio-zip-check"));
        if (!sandboxRoot.EndsWith(Path.DirectorySeparatorChar))
            sandboxRoot += Path.DirectorySeparatorChar;

        long totalBytes = 0;
        var imported = new List<SavedQuery>();
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
                continue;

            var normalizedEntry = entry.FullName.Replace('\\', '/');
            if (normalizedEntry.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(normalizedEntry))
                throw new InvalidOperationException($"Unsafe archive path: '{entry.FullName}'.");

            var resolved = Path.GetFullPath(Path.Combine(sandboxRoot, normalizedEntry));
            if (!resolved.StartsWith(sandboxRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Archive path escapes target root: '{entry.FullName}'.");

            if (!entry.Name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
                continue;

            if (entry.Length > MaxEntryBytes)
                throw new InvalidOperationException($"Archive entry '{entry.FullName}' exceeds {MaxEntryBytes / (1024 * 1024)} MB.");

            totalBytes += entry.Length;
            if (totalBytes > MaxTotalZipBytes)
                throw new InvalidOperationException($"Archive uncompressed size exceeds {MaxTotalZipBytes / (1024 * 1024)} MB.");

            using var stream = entry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var content = reader.ReadToEnd();
            if (Encoding.UTF8.GetByteCount(content) > MaxEntryBytes)
                throw new InvalidOperationException($"Archive entry '{entry.FullName}' exceeds {MaxEntryBytes / (1024 * 1024)} MB.");

            var slash = normalizedEntry.LastIndexOf('/');
            var folder = slash > 0 ? normalizedEntry[..slash] : string.Empty;
            var parsed = SharedQueryFileCodec.Parse(content, entry.Name, folder, DateTimeOffset.UtcNow);
            imported.Add(parsed.Query);
        }

        return imported;
    }

    public static BundleImportResult ApplyImport(
        SavedQueryStore store,
        IReadOnlyList<SavedQuery> incoming,
        BundleDuplicatePolicy policy)
    {
        var added = 0;
        var updated = 0;
        var skipped = 0;
        var now = DateTimeOffset.UtcNow;

        foreach (var query in incoming)
        {
            var match = store.Queries.FirstOrDefault(existing =>
                existing.Id == query.Id
                || (string.Equals(existing.Title, query.Title, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(existing.Folder, query.Folder, StringComparison.OrdinalIgnoreCase)));

            if (match is null)
            {
                store.Add(query with { CreatedUtc = query.CreatedUtc == default ? now : query.CreatedUtc, UpdatedUtc = now });
                added++;
                continue;
            }

            switch (policy)
            {
                case BundleDuplicatePolicy.Skip:
                    skipped++;
                    break;
                case BundleDuplicatePolicy.KeepBoth:
                    store.Add(query with
                    {
                        Id = Guid.NewGuid(),
                        Title = query.Title + " (Imported)",
                        CreatedUtc = now,
                        UpdatedUtc = now,
                    });
                    added++;
                    break;
                case BundleDuplicatePolicy.Overwrite:
                    store.Update(query with
                    {
                        Id = match.Id,
                        CreatedUtc = match.CreatedUtc,
                        UpdatedUtc = now,
                    });
                    updated++;
                    break;
            }
        }

        return new BundleImportResult(added, updated, skipped);
    }

    private sealed record BundleEnvelope(int Version, IReadOnlyList<SavedQuery>? Queries);
}
