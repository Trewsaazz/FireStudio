using FireStudio.App.Connections;
using FireStudio.App.Features.SqlEditor;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Features.QueryBuilder;

// One query builder tab as query-builders.json keeps it, so it comes back after a restart.
public sealed record QueryBuilderState
{
    public int Number { get; init; }

    public required SqlEditorTarget Target { get; init; }

    public QueryModelState Query { get; init; } = new();

    public bool IsActive { get; init; }
    public bool IsPinned { get; init; }
}

// The query builder tabs open when FireStudio last saved its session
// (%APPDATA%\FireStudio\query-builders.json), in tab order; restored at startup next to the SQL tabs.
public sealed class QueryBuilderSessionStore(string filePath, ILogger<QueryBuilderSessionStore> logger)
    : JsonListFile<QueryBuilderState>(filePath, "builders", logger)
{
    public static string DefaultPath { get; } = DefaultPathFor("query-builders.json");
}
