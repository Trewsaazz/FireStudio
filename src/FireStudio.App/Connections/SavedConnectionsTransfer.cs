using System.Globalization;
using System.IO;
using System.Text.Json;

namespace FireStudio.App.Connections;

public sealed record ExportedConnection(
    string Name,
    string? Folder,
    bool IsLocal,
    string Host,
    int Port,
    string Database,
    string User,
    string Role,
    string Charset,
    bool IsProduction,
    bool IsReadOnly,
    string? ColorTag);

public sealed record SavedConnectionsBundle(
    int Version,
    DateTimeOffset ExportedAt,
    IReadOnlyList<ExportedConnection> Connections);

public sealed record ConnectionImportSummary(int Added, int Skipped, int Renamed);

/// <summary>
/// Exports and imports saved connections as JSON without ever writing passwords or DPAPI secrets.
/// </summary>
public static class SavedConnectionsTransfer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string ExportToJson(IEnumerable<SavedConnection> connections)
    {
        var items = connections.Select(c => new ExportedConnection(
            c.Name,
            c.Folder,
            c.IsLocal,
            c.Host,
            c.Port,
            c.Database,
            c.User,
            c.Role,
            c.Charset,
            c.IsProduction,
            c.IsReadOnly,
            c.ColorTag)).ToArray();

        var bundle = new SavedConnectionsBundle(1, DateTimeOffset.UtcNow, items);
        return JsonSerializer.Serialize(bundle, JsonOptions);
    }

    public static void ExportToFile(string path, IEnumerable<SavedConnection> connections) =>
        File.WriteAllText(path, ExportToJson(connections));

    public static ConnectionImportSummary ImportFromFile(string path, SavedConnections target) =>
        ImportFromJson(File.ReadAllText(path), target);

    public static ConnectionImportSummary ImportFromJson(string json, SavedConnections target)
    {
        var bundle = JsonSerializer.Deserialize<SavedConnectionsBundle>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid saved connections bundle.");

        if (bundle.Connections is null)
            return new ConnectionImportSummary(0, 0, 0);

        var existingNames = new HashSet<string>(target.Items.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        var added = 0;
        var skipped = 0;
        var renamed = 0;

        foreach (var entry in bundle.Connections)
        {
            if (string.IsNullOrWhiteSpace(entry.Database))
            {
                skipped++;
                continue;
            }

            var isExactDuplicate = target.Items.Any(existing =>
                string.Equals(existing.Name, entry.Name, StringComparison.OrdinalIgnoreCase)
                && existing.IsLocal == entry.IsLocal
                && string.Equals(existing.Host, entry.Host ?? string.Empty, StringComparison.OrdinalIgnoreCase)
                && existing.Port == (entry.Port > 0 ? entry.Port : 3050)
                && string.Equals(existing.Database, entry.Database, StringComparison.OrdinalIgnoreCase));

            if (isExactDuplicate)
            {
                skipped++;
                continue;
            }

            var baseName = string.IsNullOrWhiteSpace(entry.Name)
                ? DatabaseNames.FromPath(entry.Database)
                : entry.Name.Trim();
            var finalName = baseName;
            if (existingNames.Contains(finalName))
            {
                var suffix = 2;
                while (existingNames.Contains(string.Create(CultureInfo.InvariantCulture, $"{baseName} ({suffix})")))
                    suffix++;
                finalName = string.Create(CultureInfo.InvariantCulture, $"{baseName} ({suffix})");
                renamed++;
            }

            existingNames.Add(finalName);
            target.Add(new SavedConnection
            {
                Name = finalName,
                Folder = string.IsNullOrWhiteSpace(entry.Folder) ? null : entry.Folder.Trim(),
                IsLocal = entry.IsLocal,
                Host = entry.Host ?? string.Empty,
                Port = entry.Port > 0 ? entry.Port : 3050,
                Database = entry.Database.Trim(),
                User = string.IsNullOrWhiteSpace(entry.User) ? "SYSDBA" : entry.User.Trim(),
                Role = entry.Role ?? string.Empty,
                Charset = string.IsNullOrWhiteSpace(entry.Charset) ? "UTF8" : entry.Charset.Trim(),
                IsProduction = entry.IsProduction,
                IsReadOnly = entry.IsReadOnly,
                ColorTag = string.IsNullOrWhiteSpace(entry.ColorTag) ? null : entry.ColorTag.Trim(),
                ProtectedPassword = null,
            });
            added++;
        }

        return new ConnectionImportSummary(added, skipped, renamed);
    }
}
