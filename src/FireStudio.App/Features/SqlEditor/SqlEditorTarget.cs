using System.Text.Json.Serialization;
using FireStudio.App.Connections;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

// The database a SQL tab runs on, as it is remembered while disconnected and across restarts: the
// saved connection, or else the server, file and user (never the password).
public sealed record SqlEditorTarget(Guid? SavedConnectionId, string Host, int Port, string Database, string User, string DatabaseName)
{
    public string? SshHost { get; init; }
    public int SshPort { get; init; }
    public string? SshUser { get; init; }

    public static SqlEditorTarget Of(ActiveConnection connection, string databaseName)
    {
        var settings = connection.Session.Settings;
        return new(connection.SavedConnectionId, settings.Host ?? string.Empty, settings.Port, settings.Database ?? string.Empty,
            settings.User ?? string.Empty, databaseName)
        { SshHost = settings.Ssh?.Host, SshPort = settings.Ssh?.Port ?? 0, SshUser = settings.Ssh?.User };
    }

    // The same database, whatever name it is shown under.
    public bool IsSameDatabase(SqlEditorTarget other) =>
        SavedConnectionId is { } id && other.SavedConnectionId == id
        || string.Equals(Host, other.Host, StringComparison.OrdinalIgnoreCase)
            && Port == other.Port
            && string.Equals(Database, other.Database, StringComparison.OrdinalIgnoreCase)
            && string.Equals(User, other.User, StringComparison.OrdinalIgnoreCase)
            && string.Equals(SshHost, other.SshHost, StringComparison.OrdinalIgnoreCase)
            && SshPort == other.SshPort && string.Equals(SshUser, other.SshUser, StringComparison.Ordinal);

    // The open connection is this database: the same saved connection, or the same server, file and user.
    public bool Matches(ActiveConnection connection)
    {
        if (SavedConnectionId is { } id && connection.SavedConnectionId == id)
            return true;
        var settings = connection.Session.Settings;
        return string.Equals(settings.Host ?? string.Empty, Host, StringComparison.OrdinalIgnoreCase)
            && settings.Port == Port
            && string.Equals(settings.Database, Database, StringComparison.OrdinalIgnoreCase)
            && string.Equals(settings.User, User, StringComparison.OrdinalIgnoreCase)
            && string.Equals(settings.Ssh?.Host, SshHost, StringComparison.OrdinalIgnoreCase)
            && (settings.Ssh?.Port ?? 0) == SshPort && string.Equals(settings.Ssh?.User, SshUser, StringComparison.Ordinal);
    }
}

// A database the tab's picker offers. ConnectAsync connects it when needed and returns null when
// that was cancelled or failed.
public sealed record SqlDatabaseChoice(string Name, bool IsConnected, bool IsCurrent, Func<Task<ActiveConnection?>> ConnectAsync);

// One SQL tab as session.json keeps it, so it comes back after a restart.
public sealed record SqlTabState
{
    public int Number { get; init; }

    public string? FilePath { get; init; }

    // The text when it is not just the file's (an untitled tab, or a file with unsaved edits).
    public string? Draft { get; init; }

    public int CaretOffset { get; init; }
    public int[] BookmarkLines { get; init; } = [];

    public required SqlEditorTarget Target { get; init; }

    public bool AutoCommit { get; init; } = true;

    [JsonConverter(typeof(JsonStringEnumConverter<TransactionIsolation>))]
    public TransactionIsolation Isolation { get; init; } = TransactionIsolation.ReadCommitted;

    // The tab's zoom (1 = the Preferences font size).
    public double Zoom { get; init; } = 1.0;

    // Non-null when this tab has customized its script options away from Preferences defaults.
    public ScriptTabOptions? ScriptOptions { get; init; }

    public bool IsActive { get; init; }
    public bool IsPinned { get; init; }
}
