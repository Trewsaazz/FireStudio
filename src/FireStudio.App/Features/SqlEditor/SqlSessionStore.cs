using FireStudio.App.Connections;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Features.SqlEditor;

// The SQL tabs open when FireStudio last saved its session (%APPDATA%\FireStudio\session.json), in
// tab order; restored at startup.
public sealed class SqlSessionStore(string filePath, ILogger<SqlSessionStore> logger)
    : JsonListFile<SqlTabState>(filePath, "tabs", logger)
{
    public static string DefaultPath { get; } = DefaultPathFor("session.json");
}
