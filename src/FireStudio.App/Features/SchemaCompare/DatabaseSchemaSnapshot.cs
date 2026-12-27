using FireStudio.Bridge;

namespace FireStudio.App.Features.SchemaCompare;

public readonly record struct SchemaObjectKey(DatabaseObjectType Type, string Name);

public sealed record RoleDefinition(string Name, string Description);

public sealed record TableSchemaEntry(TableDefinition Definition, IReadOnlyList<string> Flags);

// A complete snapshot of one database's user schema, loaded once before diffing.
// All dictionaries use Ordinal comparison because Firebird stored names are exact.
public sealed class DatabaseSchemaSnapshot
{
    public required string Name { get; init; }

    public required int OdsMajor { get; init; }

    public int OdsMinor { get; init; }

    internal bool SupportsIndex(IndexDefinition index) =>
        string.IsNullOrWhiteSpace(index.Condition) || OdsMajor > 13 || (OdsMajor == 13 && OdsMinor >= 1);

    public IReadOnlyDictionary<string, DomainDefinition> Domains { get; init; } =
        new Dictionary<string, DomainDefinition>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, GeneratorDefinition> Generators { get; init; } =
        new Dictionary<string, GeneratorDefinition>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, ExceptionDefinition> Exceptions { get; init; } =
        new Dictionary<string, ExceptionDefinition>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, RoleDefinition> Roles { get; init; } =
        new Dictionary<string, RoleDefinition>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, TableSchemaEntry> Tables { get; init; } =
        new Dictionary<string, TableSchemaEntry>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, ViewDefinition> Views { get; init; } =
        new Dictionary<string, ViewDefinition>(StringComparer.Ordinal);

    // Plain user indices only; constraint-backing indices are managed through their constraints.
    public IReadOnlyDictionary<string, IndexDefinition> Indices { get; init; } =
        new Dictionary<string, IndexDefinition>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, ProcedureDefinition> Procedures { get; init; } =
        new Dictionary<string, ProcedureDefinition>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, FunctionDefinition> Functions { get; init; } =
        new Dictionary<string, FunctionDefinition>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, PackageDefinition> Packages { get; init; } =
        new Dictionary<string, PackageDefinition>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, TriggerDefinition> Triggers { get; init; } =
        new Dictionary<string, TriggerDefinition>(StringComparer.Ordinal);

    // Outgoing dependencies (views, standalone procedures/functions, packages) for topological ordering.
    public IReadOnlyDictionary<SchemaObjectKey, IReadOnlyList<DependencyInfo>> Uses { get; init; } =
        new Dictionary<SchemaObjectKey, IReadOnlyList<DependencyInfo>>();
}
