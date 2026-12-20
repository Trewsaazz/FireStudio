using System.Text.Json.Serialization;
using FireStudio.App.Connections;
using FireStudio.App.Features.SqlEditor;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Shell;

public enum WorkspaceTabKind
{
    TableData,
    ObjectEditor,
}

public sealed record WorkspaceTabState
{
    [JsonConverter(typeof(JsonStringEnumConverter<WorkspaceTabKind>))]
    public WorkspaceTabKind Kind { get; init; }

    public required SqlEditorTarget Target { get; init; }

    [JsonConverter(typeof(JsonStringEnumConverter<DatabaseObjectType>))]
    public DatabaseObjectType ObjectType { get; init; }

    public required string ObjectName { get; init; }

    public string? Filter { get; init; }

    public string? SortColumn { get; init; }

    public bool SortDescending { get; init; }

    public bool IsActive { get; init; }

    public bool IsPinned { get; init; }
}

/// <summary>
/// Persists open table data grids and named object editors in workspace-tabs.json across restarts.
/// </summary>
public sealed class WorkspaceSessionStore(string filePath, ILogger<WorkspaceSessionStore> logger)
    : JsonListFile<WorkspaceTabState>(filePath, "workspaceTabs", logger)
{
    public static string DefaultPath { get; } = DefaultPathFor("workspace-tabs.json");
}
