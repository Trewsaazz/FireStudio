using System.Text.Json.Serialization;
using FireStudio.Bridge;

namespace FireStudio.App.Connections;

public enum ConnectionEnvironment { Unspecified, Development, Testing, Staging, Production }

public sealed record SshProfile
{
    public string Host { get; init; } = string.Empty;
    public int Port { get; init; } = 22;
    public string User { get; init; } = string.Empty;
    public string? KeyFile { get; init; }
    public string Fingerprint { get; init; } = string.Empty;
    public string? ProtectedSecret { get; init; }

    public SshConnectionSettings ToSettings(string? secret) => new()
    {
        Host = Host, Port = Port, User = User, KeyFile = KeyFile, Fingerprint = Fingerprint, Secret = secret ?? string.Empty,
    };

    public static SshProfile? FromSettings(SshConnectionSettings? settings) => settings is null ? null : new()
    {
        Host = settings.Host, Port = settings.Port, User = settings.User, KeyFile = settings.KeyFile, Fingerprint = settings.Fingerprint,
    };
}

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
    [JsonIgnore]
    public string? EffectiveColorTag => ColorTag ?? (IsProduction ? "Red" : Environment switch
    {
        ConnectionEnvironment.Development => "Green", ConnectionEnvironment.Testing => "Blue", ConnectionEnvironment.Staging => "Amber", _ => null,
    });

    public bool IsFavorite { get; init; }
    public ConnectionEnvironment Environment { get; init; }
    public WireEncryptionMode WireEncryption { get; init; }
    public string AuthClient { get; init; } = string.Empty;
    public int ConnectionTimeoutSeconds { get; init; }
    public SshProfile? Ssh { get; init; }

    // The remembered password, encrypted with ICredentialProtector. Null when not remembered.
    public string? ProtectedPassword { get; init; }

    [JsonIgnore]
    public bool HasSavedPassword => ProtectedPassword is not null;

    public ConnectionSettings ToSettings(string password, string? sshSecret = null) => new()
    {
        Host = IsLocal ? string.Empty : Host,
        Port = Port,
        Database = Database,
        User = User,
        Password = password,
        Role = Role,
        Charset = Charset,
        ReadOnly = IsReadOnly,
        WireEncryption = WireEncryption, AuthClient = AuthClient, ConnectionTimeoutSeconds = ConnectionTimeoutSeconds,
        Ssh = IsLocal ? null : Ssh?.ToSettings(sshSecret),
    };

    internal ConnectionSettings ToSettings(string password, ICredentialProtector protector) =>
        ToSettings(password, Ssh?.ProtectedSecret is { } protectedSecret ? protector.Unprotect(protectedSecret) : null);
}
