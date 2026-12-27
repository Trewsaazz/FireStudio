using System.Globalization;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SchemaCompare;

// Loads all user schema objects and their dependencies from an open database session.
public static class DatabaseSchemaLoader
{
    public static async Task<DatabaseSchemaSnapshot> LoadAsync(
        IDatabaseSession session,
        string displayName,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var domains = new Dictionary<string, DomainDefinition>(StringComparer.Ordinal);
        var generators = new Dictionary<string, GeneratorDefinition>(StringComparer.Ordinal);
        var exceptions = new Dictionary<string, ExceptionDefinition>(StringComparer.Ordinal);
        var roles = new Dictionary<string, RoleDefinition>(StringComparer.Ordinal);
        var tables = new Dictionary<string, TableSchemaEntry>(StringComparer.Ordinal);
        var views = new Dictionary<string, ViewDefinition>(StringComparer.Ordinal);
        var indices = new Dictionary<string, IndexDefinition>(StringComparer.Ordinal);
        var procedures = new Dictionary<string, ProcedureDefinition>(StringComparer.Ordinal);
        var functions = new Dictionary<string, FunctionDefinition>(StringComparer.Ordinal);
        var packages = new Dictionary<string, PackageDefinition>(StringComparer.Ordinal);
        var triggers = new Dictionary<string, TriggerDefinition>(StringComparer.Ordinal);
        var uses = new Dictionary<SchemaObjectKey, IReadOnlyList<DependencyInfo>>();

        void Report(string kind) =>
            progress?.Report(string.Format(CultureInfo.CurrentCulture, Strings.Compare_LoadingObjects, displayName, kind));

        cancellationToken.ThrowIfCancellationRequested();
        Report(Strings.Explorer_Domains);
        foreach (var obj in await session.ListObjectsAsync(DatabaseObjectType.Domain, includeSystem: false, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            domains[obj.Name] = await session.DescribeDomainAsync(obj.Name, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        Report(Strings.Explorer_Generators);
        foreach (var obj in await session.ListObjectsAsync(DatabaseObjectType.Generator, includeSystem: false, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            generators[obj.Name] = await session.DescribeGeneratorAsync(obj.Name, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        Report(Strings.Explorer_Exceptions);
        foreach (var obj in await session.ListObjectsAsync(DatabaseObjectType.Exception, includeSystem: false, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            exceptions[obj.Name] = await session.DescribeExceptionAsync(obj.Name, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        Report(Strings.Explorer_Roles);
        foreach (var obj in await session.ListObjectsAsync(DatabaseObjectType.Role, includeSystem: false, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            roles[obj.Name] = new RoleDefinition(obj.Name, obj.Description ?? string.Empty);
        }

        cancellationToken.ThrowIfCancellationRequested();
        Report(Strings.Explorer_Tables);
        foreach (var obj in await session.ListObjectsAsync(DatabaseObjectType.Table, includeSystem: false, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var definition = await session.DescribeTableAsync(obj.Name, cancellationToken);
            tables[obj.Name] = new TableSchemaEntry(definition, obj.Flags?.ToArray() ?? []);
        }

        cancellationToken.ThrowIfCancellationRequested();
        Report(Strings.Explorer_Views);
        foreach (var obj in await session.ListObjectsAsync(DatabaseObjectType.View, includeSystem: false, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            views[obj.Name] = await session.DescribeViewAsync(obj.Name, cancellationToken);
            var deps = await session.GetDependenciesAsync(DatabaseObjectType.View, obj.Name, cancellationToken);
            uses[new SchemaObjectKey(DatabaseObjectType.View, obj.Name)] = deps.Uses?.ToArray() ?? [];
        }

        cancellationToken.ThrowIfCancellationRequested();
        Report(Strings.Explorer_Indices);
        foreach (var obj in await session.ListObjectsAsync(DatabaseObjectType.Index, includeSystem: false, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (obj.Flags is not null && obj.Flags.Any(f => string.Equals(f, "constraint", StringComparison.OrdinalIgnoreCase)))
                continue;
            var definition = await session.DescribeIndexAsync(obj.Name, cancellationToken);
            if (!string.IsNullOrEmpty(definition.ConstraintType))
                continue;
            indices[obj.Name] = definition;
        }

        cancellationToken.ThrowIfCancellationRequested();
        Report(Strings.Explorer_Procedures);
        foreach (var obj in await session.ListObjectsAsync(DatabaseObjectType.Procedure, includeSystem: false, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            procedures[obj.Name] = await session.DescribeProcedureAsync(obj.Name, cancellationToken);
            var deps = await session.GetDependenciesAsync(DatabaseObjectType.Procedure, obj.Name, cancellationToken);
            uses[new SchemaObjectKey(DatabaseObjectType.Procedure, obj.Name)] = deps.Uses?.ToArray() ?? [];
        }

        cancellationToken.ThrowIfCancellationRequested();
        Report(Strings.Explorer_Functions);
        foreach (var obj in await session.ListObjectsAsync(DatabaseObjectType.Function, includeSystem: false, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            functions[obj.Name] = await session.DescribeFunctionAsync(obj.Name, package: null, cancellationToken);
            var deps = await session.GetDependenciesAsync(DatabaseObjectType.Function, obj.Name, cancellationToken);
            uses[new SchemaObjectKey(DatabaseObjectType.Function, obj.Name)] = deps.Uses?.ToArray() ?? [];
        }

        cancellationToken.ThrowIfCancellationRequested();
        Report(Strings.Explorer_Packages);
        foreach (var obj in await session.ListObjectsAsync(DatabaseObjectType.Package, includeSystem: false, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            packages[obj.Name] = await session.DescribePackageAsync(obj.Name, cancellationToken);
            var deps = await session.GetDependenciesAsync(DatabaseObjectType.Package, obj.Name, cancellationToken);
            uses[new SchemaObjectKey(DatabaseObjectType.Package, obj.Name)] = deps.Uses?.ToArray() ?? [];
        }

        cancellationToken.ThrowIfCancellationRequested();
        Report(Strings.Explorer_Triggers);
        foreach (var obj in await session.ListObjectsAsync(DatabaseObjectType.Trigger, includeSystem: false, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var definition = await session.DescribeTriggerAsync(obj.Name, cancellationToken);
            if (definition.IsSystem)
                continue;
            triggers[obj.Name] = definition;
        }

        return new DatabaseSchemaSnapshot
        {
            Name = displayName,
            OdsMajor = session.Details.OdsMajor,
            OdsMinor = session.Details.OdsMinor,
            Domains = domains,
            Generators = generators,
            Exceptions = exceptions,
            Roles = roles,
            Tables = tables,
            Views = views,
            Indices = indices,
            Procedures = procedures,
            Functions = functions,
            Packages = packages,
            Triggers = triggers,
            Uses = uses,
        };
    }
}
