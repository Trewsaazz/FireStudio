using FireStudio.Bridge;

namespace FireStudio.App.Features.SchemaCompare;

public enum SchemaDiffKind
{
    Added,
    Modified,
    Removed,
    Identical,
}

public sealed record SchemaCompareOptions(
    bool IncludeDrops = true,
    bool IgnoreDescriptions = false,
    bool IgnoreColumnPositions = false,
    bool IgnoreWhitespaceInSource = false);

public sealed record ColumnDiff(
    string Name,
    ColumnDefinition? Source,
    ColumnDefinition? Target,
    bool TypeOrDomainChanged,
    bool DefaultChanged,
    bool NotNullChanged,
    bool ComputedChanged,
    bool DescriptionChanged,
    bool CollationWarning,
    bool KindConversionWarning);

public sealed record TableDiffDetail(
    IReadOnlyList<ColumnDefinition> AddedColumns,
    IReadOnlyList<ColumnDefinition> DroppedColumns,
    IReadOnlyList<ColumnDiff> ModifiedColumns,
    bool PositionOrderChanged,
    bool PrimaryKeyChanged,
    IReadOnlyList<CheckConstraint> AddedChecks,
    IReadOnlyList<CheckConstraint> DroppedChecks,
    IReadOnlyList<UniqueConstraint> AddedUniqueKeys,
    IReadOnlyList<UniqueConstraint> DroppedUniqueKeys,
    IReadOnlyList<ForeignKeyConstraint> AddedForeignKeys,
    IReadOnlyList<ForeignKeyConstraint> DroppedForeignKeys,
    bool DescriptionChanged);

public sealed record SchemaDiffItem(
    DatabaseObjectType Type,
    string Name,
    string Parent,
    SchemaDiffKind Kind,
    string Summary,
    IReadOnlyList<string> Details,
    IReadOnlyList<string> Warnings,
    string SourceDdl,
    string TargetDdl,
    TableDiffDetail? TableDetail = null)
{
    public SchemaObjectKey Key => new(Type, Name);
}

public sealed class SchemaDiffResult
{
    public required DatabaseSchemaSnapshot Source { get; init; }

    public required DatabaseSchemaSnapshot Target { get; init; }

    public required SchemaCompareOptions Options { get; init; }

    public required IReadOnlyList<SchemaDiffItem> Items { get; init; }

    public int AddedCount => Items.Count(i => i.Kind == SchemaDiffKind.Added);

    public int ModifiedCount => Items.Count(i => i.Kind == SchemaDiffKind.Modified);

    public int RemovedCount => Items.Count(i => i.Kind == SchemaDiffKind.Removed);

    public int IdenticalCount => Items.Count(i => i.Kind == SchemaDiffKind.Identical);

    public int WarningCount => Items.Count(i => i.Warnings.Count > 0 && i.Kind != SchemaDiffKind.Identical);
}
