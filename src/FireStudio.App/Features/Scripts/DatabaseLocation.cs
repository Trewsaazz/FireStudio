using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Scripts;

// Where a database is, as a CONNECT or CREATE DATABASE names it. An empty Host means a local
// (embedded) database; Database is then a file path (or an alias from databases.conf).
public sealed partial record DatabaseLocation(string Host, int Port, string Database)
{
    public const int DefaultPort = 3050;

    public bool IsLocal => Host.Length == 0;

    // Reads a connection string: "inet://host[:port]/path" (also inet4:// and inet6://, with an IPv6
    // host in brackets), "xnet://path", "host[/port]:path", "[ipv6][/port]:path", "C:\path",
    // "/path", a relative path or an alias. Throws FormatException, saying why, for forms FireStudio
    // cannot use (named pipes, service names instead of ports).
    public static DatabaseLocation Parse(string spec)
    {
        var text = spec.Trim();
        if (text.Length == 0)
            throw new FormatException("The database name is empty.");

        if (text.StartsWith(@"\\", StringComparison.Ordinal) || text.StartsWith("wnet://", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("Named pipes (wnet) are not supported; use TCP/IP.");

        if (XnetPrefix().Match(text) is { Success: true } xnet)
            return Local(xnet.Groups["path"].Value, text);

        if (InetPrefix().Match(text) is { Success: true } inet)
            return ParseInet(inet.Groups["rest"].Value, text);

        // A drive path, or a rooted or dotted one, is a local file whatever else it holds.
        if (DrivePath().IsMatch(text) || text[0] is '\\' or '/' or '.')
            return new DatabaseLocation(string.Empty, DefaultPort, text);

        if (BracketedHost().Match(text) is { Success: true } bracketed)
        {
            var port = bracketed.Groups["port"].Success ? ParsePort(bracketed.Groups["port"].Value) : DefaultPort;
            return new DatabaseLocation(bracketed.Groups["host"].Value, port, bracketed.Groups["path"].Value);
        }

        if (HostPortPath().Match(text) is { Success: true } hostPort)
            return new DatabaseLocation(hostPort.Groups["host"].Value, ParsePort(hostPort.Groups["port"].Value), hostPort.Groups["path"].Value);

        if (HostPath().Match(text) is { Success: true } hostOnly)
            return new DatabaseLocation(hostOnly.Groups["host"].Value, DefaultPort, hostOnly.Groups["path"].Value);

        // No colon: a path or an alias on this machine (a single letter and a colon is a drive).
        return new DatabaseLocation(string.Empty, DefaultPort, text);
    }

    // The database a connection is attached to.
    public static DatabaseLocation Of(ConnectionSettings settings) =>
        new(settings.Host ?? string.Empty, settings.Port, settings.Database ?? string.Empty);

    // A relative local path made absolute against baseDirectory. Remote locations, absolute paths
    // and aliases (a bare name with no folder and no extension, resolved by Firebird) come back as
    // they are. Null when the path is relative and there is no baseDirectory to resolve it against.
    public DatabaseLocation? Resolve(string? baseDirectory)
    {
        if (!IsLocal || IsAlias || Path.IsPathRooted(Database))
            return this;
        if (string.IsNullOrEmpty(baseDirectory))
            return null;
        return this with { Database = Path.GetFullPath(Path.Combine(baseDirectory, Database)) };
    }

    // Whether both name the same database: the host without regard to case, the port, and the path
    // as a full path for local ones (case-insensitive on Windows, where file names are).
    public bool SameAs(DatabaseLocation other)
    {
        if (!string.Equals(Host, other.Host, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!IsLocal)
            return Port == other.Port && string.Equals(Database, other.Database, StringComparison.Ordinal);

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(Normalized(), other.Normalized(), comparison);
    }

    private bool IsAlias =>
        Database.Length > 0 && Database.IndexOfAny(['/', '\\', ':']) < 0 && !Path.HasExtension(Database);

    private string Normalized() => IsAlias || !Path.IsPathRooted(Database) ? Database : Path.GetFullPath(Database);

    private static DatabaseLocation Local(string path, string whole) =>
        path.Length == 0
            ? throw new FormatException($"'{whole}' names no database file.")
            : new DatabaseLocation(string.Empty, DefaultPort, path);

    // rest is "host[:port]/path" or "[ipv6][:port]/path".
    private static DatabaseLocation ParseInet(string rest, string whole)
    {
        var slash = rest.IndexOf('/');
        if (slash < 0 || slash == rest.Length - 1)
            throw new FormatException($"'{whole}' needs a path after the host: inet://host/path.");

        var hostAndPort = rest[..slash];
        var path = rest[(slash + 1)..];
        string host;
        var port = DefaultPort;

        if (hostAndPort.StartsWith('['))
        {
            var close = hostAndPort.IndexOf(']');
            if (close < 0)
                throw new FormatException($"'{whole}' has an IPv6 host without its closing bracket.");
            host = hostAndPort[1..close];
            var after = hostAndPort[(close + 1)..];
            if (after.Length > 0)
                port = after[0] == ':' ? ParsePort(after[1..]) : throw new FormatException($"'{whole}' has text after the IPv6 host.");
        }
        else
        {
            var colon = hostAndPort.LastIndexOf(':');
            host = colon < 0 ? hostAndPort : hostAndPort[..colon];
            if (colon >= 0)
                port = ParsePort(hostAndPort[(colon + 1)..]);
        }

        return host.Length == 0
            ? throw new FormatException($"'{whole}' names no host.")
            : new DatabaseLocation(host, port, path);
    }

    private static int ParsePort(string text)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port))
            throw new FormatException($"'{text}' is a service name; FireStudio needs a port number.");
        return port is >= 1 and <= 65535 ? port : throw new FormatException($"'{text}' is not a valid port.");
    }

    [GeneratedRegex(@"^xnet://(?<path>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex XnetPrefix();

    [GeneratedRegex(@"^inet[46]?://(?<rest>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex InetPrefix();

    [GeneratedRegex(@"^[A-Za-z]:[\\/]")]
    private static partial Regex DrivePath();

    // [ipv6]:path or [ipv6]/port:path
    [GeneratedRegex(@"^\[(?<host>[^\]]+)\](?:/(?<port>[^:]+))?:(?<path>.+)$")]
    private static partial Regex BracketedHost();

    // host/port:path (the host is two or more characters: one letter is a drive)
    [GeneratedRegex(@"^(?<host>[^:/\\]{2,})/(?<port>[^:]+):(?<path>.+)$")]
    private static partial Regex HostPortPath();

    // host:path
    [GeneratedRegex(@"^(?<host>[^:/\\]{2,}):(?<path>.+)$")]
    private static partial Regex HostPath();
}
