using System.Globalization;
using System.IO;
using System.Text.Json;
using FireStudio.Bridge;

namespace FireStudio.App.Connections;

public sealed record ExportedSshProfile(string Host, int Port, string User, string? KeyFile, string Fingerprint);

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
    string? ColorTag,
    bool IsFavorite = false,
    ConnectionEnvironment Environment = ConnectionEnvironment.Unspecified,
    WireEncryptionMode WireEncryption = WireEncryptionMode.Default,
    string AuthClient = "",
    int ConnectionTimeoutSeconds = 0,
    ExportedSshProfile? Ssh = null);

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
            c.ColorTag, c.IsFavorite, c.Environment, c.WireEncryption, c.AuthClient, c.ConnectionTimeoutSeconds,
            c.Ssh is { } ssh ? new ExportedSshProfile(ssh.Host, ssh.Port, ssh.User, ssh.KeyFile, ssh.Fingerprint) : null)).ToArray();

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
                && string.Equals(existing.Database, entry.Database, StringComparison.OrdinalIgnoreCase)
                && existing.WireEncryption == entry.WireEncryption && existing.AuthClient == entry.AuthClient
                && (existing.Ssh is { } ssh ? new ExportedSshProfile(ssh.Host, ssh.Port, ssh.User, ssh.KeyFile, ssh.Fingerprint) : null) == entry.Ssh);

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
                IsProduction = entry.IsProduction || entry.Environment == ConnectionEnvironment.Production,
                IsReadOnly = entry.IsReadOnly,
                ColorTag = string.IsNullOrWhiteSpace(entry.ColorTag) ? null : entry.ColorTag.Trim(),
                IsFavorite = entry.IsFavorite,
                Environment = entry.IsProduction ? ConnectionEnvironment.Production : entry.Environment,
                WireEncryption = entry.WireEncryption,
                AuthClient = entry.AuthClient ?? string.Empty,
                ConnectionTimeoutSeconds = entry.ConnectionTimeoutSeconds,
                Ssh = entry.Ssh is { } ssh && !entry.IsLocal ? new SshProfile
                {
                    Host = ssh.Host, Port = ssh.Port, User = ssh.User, KeyFile = ssh.KeyFile, Fingerprint = ssh.Fingerprint,
                } : null,
                ProtectedPassword = null,
            });
            added++;
        }

        return new ConnectionImportSummary(added, skipped, renamed);
    }
}
