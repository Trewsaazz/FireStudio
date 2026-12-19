using System.Text.Json.Serialization;
using FireStudio.Bridge;

namespace FireStudio.App.Connections;

// A registered database: everything needed to connect again, under a name the user chose.
// The password is only kept if the user asked, and then only encrypted (see ICredentialProtector).
public sealed record SavedConnection
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public required string Name { get; init; }

    // True for a local database file opened with the embedded engine.
    public bool IsLocal { get; init; }

    public string Host { get; init; } = string.Empty;

    public int Port { get; init; } = 3050;

    public required string Database { get; init; }

    public string User { get; init; } = "SYSDBA";

    public string Role { get; init; } = string.Empty;

    public string Charset { get; init; } = "UTF8";

    // A production database: the SQL editor asks before committing changes to it.
    public bool IsProduction { get; init; }

    // Client-enforced read-only mode (isc_tpb_read + UI editing disabled).
    public bool IsReadOnly { get; init; }

    // Optional folder/group name in Explorer (e.g. "Dev", "Staging", "Prod").
    public string? Folder { get; init; }

    // Optional colour tag ("Red", "Amber", "Green", "Blue", "Purple").
    public string? ColorTag { get; init; }

    // The remembered password, encrypted with ICredentialProtector. Null when not remembered.
    public string? ProtectedPassword { get; init; }

    [JsonIgnore]
    public bool HasSavedPassword => ProtectedPassword is not null;

    public ConnectionSettings ToSettings(string password) => new()
    {
        Host = IsLocal ? string.Empty : Host,
        Port = Port,
        Database = Database,
        User = User,
        Password = password,
        Role = Role,
        Charset = Charset,
        ReadOnly = IsReadOnly,
    };
}
