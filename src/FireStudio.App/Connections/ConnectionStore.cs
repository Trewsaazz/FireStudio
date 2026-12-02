using Microsoft.Extensions.Logging;

namespace FireStudio.App.Connections;

// The saved connections file, %APPDATA%\FireStudio\connections.json by default.
public sealed class ConnectionStore(string filePath, ILogger<ConnectionStore> logger)
    : JsonListFile<SavedConnection>(filePath, "connections", logger)
{
    public static string DefaultPath { get; } = DefaultPathFor("connections.json");
}
