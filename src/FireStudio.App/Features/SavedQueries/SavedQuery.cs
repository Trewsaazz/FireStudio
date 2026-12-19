using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Features.SavedQueries;

public enum SavedQuerySourceKind
{
    Local,
    BuiltIn,
    SharedFolder,
}

public enum SavedQuerySafetyKind
{
    ReadOnly,
    Write,
    Destructive,
}

public enum SavedQuerySortMode
{
    Title,
    RecentlyUsed,
    MostUsed,
    RecentlyUpdated,
}

public enum BundleDuplicatePolicy
{
    Skip,
    KeepBoth,
    Overwrite,
}

public enum SharedConflictResolution
{
    Overwrite,
    SaveAsCopy,
    ReloadExternal,
}

public sealed record SavedQueryParameter(
    string Name,
    string Description = "",
    string TypeHint = "",
    string DefaultValue = "");

public sealed record SavedQuery
{
    public required Guid Id { get; init; }
    public required string Title { get; init; }
    public string Description { get; init; } = string.Empty;
    public required string Sql { get; init; }
    public string Folder { get; init; } = string.Empty;
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<SavedQueryParameter> Parameters { get; init; } = [];
    public Guid? ConnectionId { get; init; }
    public bool IsPinned { get; init; }
    public DateTimeOffset CreatedUtc { get; init; }
    public DateTimeOffset UpdatedUtc { get; init; }
}

public sealed record SharedLibraryConfig(
    Guid Id,
    string Name,
    string FolderPath,
    bool IsReadOnly = false);

public sealed record SavedQueryRevision(
    DateTimeOffset SavedUtc,
    string Sql,
    string Title);

public sealed record SavedQueryLocalState(
    string QueryKey,
    DateTimeOffset? LastRunUtc = null,
    int RunCount = 0,
    bool? PinnedOverride = null,
    IReadOnlyDictionary<string, SqlParameterValue>? LastParameters = null,
    IReadOnlyList<SavedQueryRevision>? Revisions = null);

public sealed record SavedQueryEntry(
    string QueryKey,
    SavedQuery Query,
    SavedQuerySourceKind Source,
    Guid? LibraryId = null,
    string? LibraryName = null,
    string? FilePath = null,
    string? LastKnownHash = null,
    bool IsReadOnly = false,
    IReadOnlyList<string>? UnknownDirectives = null,
    SavedQuerySafetyKind Safety = SavedQuerySafetyKind.ReadOnly);
