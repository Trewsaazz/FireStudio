using System.Text.RegularExpressions;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SchemaCompare;

// Compares two DatabaseSchemaSnapshots (source -> target) and produces structured diffs and warnings.
public static partial class SchemaComparer
{
    public static SchemaDiffResult Compare(
        DatabaseSchemaSnapshot source,
        DatabaseSchemaSnapshot target,
        SchemaCompareOptions? options = null)
    {
        options ??= new SchemaCompareOptions();
        var items = new List<SchemaDiffItem>();

        CompareSet(DatabaseObjectType.Domain, source.Domains, target.Domains,
            _ => string.Empty,
            d => SchemaObjectDdl.Domain(d),
            (s, t) => CompareDomain(s, t, options),
            d => [],
            items);

        CompareSet(DatabaseObjectType.Generator, source.Generators, target.Generators,
            _ => string.Empty,
            g => SchemaObjectDdl.Generator(g),
            (s, t) => CompareGenerator(s, t, options),
            _ => [],
            items);

        CompareSet(DatabaseObjectType.Exception, source.Exceptions, target.Exceptions,
            _ => string.Empty,
            e => SchemaObjectDdl.Exception(e),
            (s, t) => CompareException(s, t, options),
            _ => [],
            items);

        CompareSet(DatabaseObjectType.Role, source.Roles, target.Roles,
            _ => string.Empty,
            r => SchemaObjectDdl.Role(r),
            (s, t) => CompareRole(s, t, options),
            _ => [],
            items);

        CompareSet(DatabaseObjectType.Table, source.Tables, target.Tables,
            _ => string.Empty,
            t => SchemaObjectDdl.Table(t, targetOdsMajor: source.OdsMajor),
            (s, t) => CompareTable(s, t, target.OdsMajor, options),
            t => TableWarnings(t, target.OdsMajor),
            items);

        CompareSet(DatabaseObjectType.Index, source.Indices, target.Indices,
            i => i.Table ?? string.Empty,
            i => SchemaObjectDdl.Index(i),
            (s, t) => CompareIndex(s, t, target, options),
            i => IndexWarnings(i, target),
            items);

        CompareSet(DatabaseObjectType.View, source.Views, target.Views,
            _ => string.Empty,
            v => SchemaObjectDdl.View(v),
            (s, t) => CompareView(s, t, options),
            _ => [],
            items);

        CompareSet(DatabaseObjectType.Function, source.Functions, target.Functions,
            _ => string.Empty,
            f => SchemaObjectDdl.Function(f, source.OdsMajor),
            (s, t) => CompareFunction(s, t, target.OdsMajor, options),
            f => FunctionWarnings(f, target.OdsMajor),
            items);

        CompareSet(DatabaseObjectType.Procedure, source.Procedures, target.Procedures,
            _ => string.Empty,
            p => SchemaObjectDdl.Procedure(p, source.OdsMajor),
            (s, t) => CompareProcedure(s, t, target.OdsMajor, options),
            p => SqlSecurityWarnings(p.SqlSecurity, target.OdsMajor),
            items);

        CompareSet(DatabaseObjectType.Package, source.Packages, target.Packages,
            _ => string.Empty,
            p => SchemaObjectDdl.Package(p, source.OdsMajor),
            (s, t) => ComparePackage(s, t, target.OdsMajor, options),
            p => SqlSecurityWarnings(p.SqlSecurity, target.OdsMajor),
            items);

        CompareSet(DatabaseObjectType.Trigger, source.Triggers, target.Triggers,
            t => t.Table ?? string.Empty,
            t => SchemaObjectDdl.Trigger(t, source.OdsMajor),
            (s, t) => CompareTrigger(s, t, target.OdsMajor, options),
            t => SqlSecurityWarnings(t.SqlSecurity, target.OdsMajor),
            items);

        return new SchemaDiffResult
        {
            Source = source,
            Target = target,
            Options = options,
            Items = items,
        };
    }

    private sealed record ComparisonResult(
        IReadOnlyList<string> Details,
        IReadOnlyList<string> Warnings,
        TableDiffDetail? TableDetail = null);

    private static void CompareSet<T>(
        DatabaseObjectType type,
        IReadOnlyDictionary<string, T> source,
        IReadOnlyDictionary<string, T> target,
        Func<T, string> parentOf,
        Func<T, string> ddlOf,
        Func<T, T, ComparisonResult> compare,
        Func<T, IReadOnlyList<string>> addWarnings,
        List<SchemaDiffItem> output)
    {
        var allNames = source.Keys.Union(target.Keys, StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal);

        foreach (var name in allNames)
        {
            var inSource = source.TryGetValue(name, out var s);
            var inTarget = target.TryGetValue(name, out var t);

            if (inSource && !inTarget)
            {
                output.Add(new SchemaDiffItem(
                    type, name, parentOf(s!), SchemaDiffKind.Added,
                    "New in source", [], addWarnings(s!),
                    ddlOf(s!), string.Empty));
            }
            else if (!inSource && inTarget)
            {
                output.Add(new SchemaDiffItem(
                    type, name, parentOf(t!), SchemaDiffKind.Removed,
                    "Only in target", [], [],
                    string.Empty, ddlOf(t!)));
            }
            else
            {
                var diff = compare(s!, t!);
                var kind = diff.Details.Count == 0 ? SchemaDiffKind.Identical : SchemaDiffKind.Modified;
                var summary = kind == SchemaDiffKind.Identical
                    ? "Identical"
                    : diff.Details.Count == 1 ? diff.Details[0] : $"{diff.Details.Count} changes";
                output.Add(new SchemaDiffItem(
                    type, name, parentOf(s!), kind,
                    summary, diff.Details, diff.Warnings,
                    ddlOf(s!), ddlOf(t!), diff.TableDetail));
            }
        }
    }

    private static ComparisonResult CompareDomain(DomainDefinition s, DomainDefinition t, SchemaCompareOptions options)
    {
        var details = new List<string>();
        var warnings = new List<string>();

        if (!SameType(s.DataType, t.DataType))
            details.Add($"Type: {t.DataType} → {s.DataType}");
        if (!SameText(s.DefaultValue, t.DefaultValue))
            details.Add("Default changed");
        if (s.NotNull != t.NotNull)
            details.Add(s.NotNull ? "Set NOT NULL" : "Drop NOT NULL");
        if (!SameSource(s.Check, t.Check, options.IgnoreWhitespaceInSource))
            details.Add("CHECK constraint changed");
        if (!SameType(s.Collation, t.Collation))
        {
            details.Add($"Collation: {DisplayOrDefault(t.Collation)} → {DisplayOrDefault(s.Collation)}");
            warnings.Add("Firebird cannot alter an existing domain's collation.");
        }
        if (!SameDescription(s.Description, t.Description, options.IgnoreDescriptions))
            details.Add("Description changed");

        return new ComparisonResult(details, warnings);
    }

    private static ComparisonResult CompareGenerator(GeneratorDefinition s, GeneratorDefinition t, SchemaCompareOptions options)
    {
        var details = new List<string>();
        if (s.Increment != t.Increment)
            details.Add($"Increment: {t.Increment} → {s.Increment}");
        if (!SameDescription(s.Description, t.Description, options.IgnoreDescriptions))
            details.Add("Description changed");
        return new ComparisonResult(details, []);
    }

    private static ComparisonResult CompareException(ExceptionDefinition s, ExceptionDefinition t, SchemaCompareOptions options)
    {
        var details = new List<string>();
        if (!string.Equals(s.Message ?? string.Empty, t.Message ?? string.Empty, StringComparison.Ordinal))
            details.Add("Message changed");
        if (!SameDescription(s.Description, t.Description, options.IgnoreDescriptions))
            details.Add("Description changed");
        return new ComparisonResult(details, []);
    }

    private static ComparisonResult CompareRole(RoleDefinition s, RoleDefinition t, SchemaCompareOptions options)
    {
        var details = new List<string>();
        if (!SameDescription(s.Description, t.Description, options.IgnoreDescriptions))
            details.Add("Description changed");
        return new ComparisonResult(details, []);
    }

    private static ComparisonResult CompareTable(TableSchemaEntry sourceEntry, TableSchemaEntry targetEntry, int targetOdsMajor, SchemaCompareOptions options)
    {
        var s = sourceEntry.Definition;
        var t = targetEntry.Definition;
        var details = new List<string>();
        var warnings = new List<string>();

        var srcCols = s.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var tgtCols = t.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);

        var addedColumns = new List<ColumnDefinition>();
        var droppedColumns = new List<ColumnDefinition>();
        var modifiedColumns = new List<ColumnDiff>();

        foreach (var col in s.Columns)
        {
            if (!tgtCols.TryGetValue(col.Name, out var tgtCol))
            {
                addedColumns.Add(col);
                AddIdentityWarnings(warnings, col, targetOdsMajor);
                details.Add($"Add column {col.Name}");
                continue;
            }

            var typeOrDomainChanged = !SameText(col.Domain, tgtCol.Domain)
                || (string.IsNullOrEmpty(col.Domain) && !SameType(col.DataType, tgtCol.DataType));
            var defaultChanged = !SameText(col.DefaultValue, tgtCol.DefaultValue);
            var notNullChanged = col.NotNull != tgtCol.NotNull;
            var computedChanged = !SameSource(col.ComputedBy, tgtCol.ComputedBy, options.IgnoreWhitespaceInSource);
            var colDescriptionChanged = !SameDescription(col.Description, tgtCol.Description, options.IgnoreDescriptions);
            var collationChanged = !SameType(col.Collation, tgtCol.Collation);

            var srcIsComputed = !string.IsNullOrEmpty(col.ComputedBy);
            var tgtIsComputed = !string.IsNullOrEmpty(tgtCol.ComputedBy);
            var kindConversionWarning = srcIsComputed != tgtIsComputed || col.Identity != tgtCol.Identity;
            var identityChanged = col.Identity && tgtCol.Identity
                && (col.IdentityAlways != tgtCol.IdentityAlways
                    || col.IdentityStart != tgtCol.IdentityStart
                    || col.IdentityIncrement != tgtCol.IdentityIncrement);

            var colChanges = new List<string>();
            if (kindConversionWarning)
                colChanges.Add("storage kind");
            if (identityChanged)
                colChanges.Add("identity definition");
            if (computedChanged && !kindConversionWarning)
                colChanges.Add("computed expression");
            if (typeOrDomainChanged && !srcIsComputed && !tgtIsComputed)
                colChanges.Add("type");
            if (defaultChanged && !srcIsComputed && !tgtIsComputed)
                colChanges.Add("default");
            if (notNullChanged && !srcIsComputed && !tgtIsComputed)
                colChanges.Add("nullability");
            if (collationChanged && !srcIsComputed && !tgtIsComputed)
                colChanges.Add("collation");
            if (colDescriptionChanged)
                colChanges.Add("description");

            if (colChanges.Count > 0)
            {
                modifiedColumns.Add(new ColumnDiff(
                    col.Name, col, tgtCol,
                    typeOrDomainChanged && !srcIsComputed && !tgtIsComputed,
                    defaultChanged && !srcIsComputed && !tgtIsComputed,
                    notNullChanged && !srcIsComputed && !tgtIsComputed,
                    computedChanged && !kindConversionWarning,
                    colDescriptionChanged,
                    collationChanged && !srcIsComputed && !tgtIsComputed,
                    kindConversionWarning));
                details.Add($"Alter column {col.Name} ({string.Join(", ", colChanges)})");

                if (collationChanged && !srcIsComputed && !tgtIsComputed)
                    warnings.Add($"Column {col.Name}: Firebird cannot alter an existing column's collation.");
                if (kindConversionWarning)
                    warnings.Add($"Column {col.Name}: cannot convert automatically between stored, computed, and identity columns.");
                if (identityChanged)
                    warnings.Add($"Column {col.Name}: identity options changed; review manually.");
            }
        }

        foreach (var col in t.Columns)
        {
            if (!srcCols.ContainsKey(col.Name))
            {
                droppedColumns.Add(col);
                details.Add($"Drop column {col.Name}");
            }
        }

        var srcCommonOrder = s.Columns.Select(c => c.Name).Where(tgtCols.ContainsKey).ToList();
        var tgtCommonOrder = t.Columns.Select(c => c.Name).Where(srcCols.ContainsKey).ToList();
        var positionOrderChanged = !options.IgnoreColumnPositions && !srcCommonOrder.SequenceEqual(tgtCommonOrder, StringComparer.Ordinal);
        if (positionOrderChanged)
            details.Add("Column order changed");

        var pkChanged = !SamePrimaryKey(s.PrimaryKeyName, s.PrimaryKey, t.PrimaryKeyName, t.PrimaryKey);
        if (pkChanged)
            details.Add("Primary key changed");

        var (addedChecks, droppedChecks) = DiffConstraints(
            s.Checks ?? [], t.Checks ?? [],
            c => c.Name,
            c => NormSource(c.Condition, options.IgnoreWhitespaceInSource));
        foreach (var _ in addedChecks)
            details.Add($"Add CHECK {_.Name}");
        foreach (var _ in droppedChecks)
            details.Add($"Drop CHECK {_.Name}");

        var (addedUniques, droppedUniques) = DiffConstraints(
            s.UniqueKeys ?? [], t.UniqueKeys ?? [],
            u => u.Name,
            u => string.Join("\0", u.Columns));
        foreach (var _ in addedUniques)
            details.Add($"Add UNIQUE {_.Name}");
        foreach (var _ in droppedUniques)
            details.Add($"Drop UNIQUE {_.Name}");

        var (addedFks, droppedFks) = DiffConstraints(
            s.ForeignKeys ?? [], t.ForeignKeys ?? [],
            fk => fk.Name,
            fk => $"{string.Join("\0", fk.Columns)}|{fk.ReferencedTable}|{string.Join("\0", fk.ReferencedColumns)}|{NormAction(fk.OnUpdate)}|{NormAction(fk.OnDelete)}");
        foreach (var _ in addedFks)
            details.Add($"Add FOREIGN KEY {_.Name}");
        foreach (var _ in droppedFks)
            details.Add($"Drop FOREIGN KEY {_.Name}");

        var descriptionChanged = !SameDescription(s.Description, t.Description, options.IgnoreDescriptions);
        if (descriptionChanged)
            details.Add("Description changed");

        var detail = details.Count == 0
            ? null
            : new TableDiffDetail(
                addedColumns, droppedColumns, modifiedColumns,
                positionOrderChanged, pkChanged,
                addedChecks, droppedChecks,
                addedUniques, droppedUniques,
                addedFks, droppedFks,
                descriptionChanged);

        return new ComparisonResult(details, warnings, detail);
    }

    private static ComparisonResult CompareIndex(IndexDefinition s, IndexDefinition t, DatabaseSchemaSnapshot target, SchemaCompareOptions options)
    {
        var details = new List<string>();
        var warnings = IndexWarnings(s, target);
        if (!string.Equals(s.Table, t.Table, StringComparison.Ordinal))
            details.Add($"Table: {t.Table} → {s.Table}");
        if (!(s.Columns ?? []).SequenceEqual(t.Columns ?? [], StringComparer.Ordinal))
            details.Add("Indexed columns changed");
        if (!SameSource(s.Expression, t.Expression, options.IgnoreWhitespaceInSource))
            details.Add("Expression changed");
        if (!SameSource(s.Condition, t.Condition, options.IgnoreWhitespaceInSource))
            details.Add("Condition changed");
        if (s.Unique != t.Unique)
            details.Add(s.Unique ? "Changed to UNIQUE" : "Changed to non-UNIQUE");
        if (s.Descending != t.Descending)
            details.Add(s.Descending ? "Changed to DESCENDING" : "Changed to ASCENDING");
        if (s.Active != t.Active)
            details.Add(s.Active ? "Activated" : "Deactivated");
        if (!SameDescription(s.Description, t.Description, options.IgnoreDescriptions))
            details.Add("Description changed");
        return new ComparisonResult(details, warnings);
    }

    private static ComparisonResult CompareView(ViewDefinition s, ViewDefinition t, SchemaCompareOptions options)
    {
        var details = new List<string>();
        if (!(s.Columns ?? []).SequenceEqual(t.Columns ?? [], StringComparer.Ordinal))
            details.Add("Columns changed");
        if (!SameSource(s.Source, t.Source, options.IgnoreWhitespaceInSource))
            details.Add("SELECT definition changed");
        if (!SameDescription(s.Description, t.Description, options.IgnoreDescriptions))
            details.Add("Description changed");
        return new ComparisonResult(details, []);
    }

    private static ComparisonResult CompareFunction(FunctionDefinition s, FunctionDefinition t, int targetOdsMajor, SchemaCompareOptions options)
    {
        var details = new List<string>();
        var warnings = new List<string>();
        if (s.Legacy || t.Legacy)
            warnings.Add("Legacy UDFs cannot be synced automatically.");
        if (!ParametersEqual(s.Inputs, t.Inputs))
            details.Add("Parameters changed");
        if (!SameType(s.ReturnType, t.ReturnType))
            details.Add($"Return type: {t.ReturnType} → {s.ReturnType}");
        if (s.ReturnNotNull != t.ReturnNotNull)
            details.Add(s.ReturnNotNull ? "Return set NOT NULL" : "Return drop NOT NULL");
        if (s.Deterministic != t.Deterministic)
            details.Add(s.Deterministic ? "Marked DETERMINISTIC" : "Removed DETERMINISTIC");
        if (!SameText(s.EngineName, t.EngineName) || !SameText(s.Entrypoint, t.Entrypoint))
            details.Add("External entry point changed");
        if (!SameSource(s.Source, t.Source, options.IgnoreWhitespaceInSource))
            details.Add("Body changed");
        if (!SameText(s.SqlSecurity, t.SqlSecurity))
        {
            details.Add($"SQL SECURITY: {DisplayOrDefault(t.SqlSecurity)} → {DisplayOrDefault(s.SqlSecurity)}");
            warnings.AddRange(SqlSecurityWarnings(s.SqlSecurity, targetOdsMajor));
        }
        if (!SameDescription(s.Description, t.Description, options.IgnoreDescriptions))
            details.Add("Description changed");
        return new ComparisonResult(details, warnings);
    }

    private static ComparisonResult CompareProcedure(ProcedureDefinition s, ProcedureDefinition t, int targetOdsMajor, SchemaCompareOptions options)
    {
        var details = new List<string>();
        var warnings = new List<string>();
        if (!ParametersEqual(s.Inputs, t.Inputs))
            details.Add("Input parameters changed");
        if (!ParametersEqual(s.Outputs, t.Outputs))
            details.Add("Output parameters changed");
        if (!SameText(s.EngineName, t.EngineName) || !SameText(s.Entrypoint, t.Entrypoint))
            details.Add("External entry point changed");
        if (!SameSource(s.Source, t.Source, options.IgnoreWhitespaceInSource))
            details.Add("Body changed");
        if (!SameText(s.SqlSecurity, t.SqlSecurity))
        {
            details.Add($"SQL SECURITY: {DisplayOrDefault(t.SqlSecurity)} → {DisplayOrDefault(s.SqlSecurity)}");
            warnings.AddRange(SqlSecurityWarnings(s.SqlSecurity, targetOdsMajor));
        }
        if (!SameDescription(s.Description, t.Description, options.IgnoreDescriptions))
            details.Add("Description changed");
        return new ComparisonResult(details, warnings);
    }

    private static ComparisonResult ComparePackage(PackageDefinition s, PackageDefinition t, int targetOdsMajor, SchemaCompareOptions options)
    {
        var details = new List<string>();
        var warnings = new List<string>();
        if (!SameSource(s.HeaderSource, t.HeaderSource, options.IgnoreWhitespaceInSource))
            details.Add("Header changed");
        if (!SameSource(s.BodySource, t.BodySource, options.IgnoreWhitespaceInSource))
            details.Add("Body changed");
        if (!SameText(s.SqlSecurity, t.SqlSecurity))
        {
            details.Add($"SQL SECURITY: {DisplayOrDefault(t.SqlSecurity)} → {DisplayOrDefault(s.SqlSecurity)}");
            warnings.AddRange(SqlSecurityWarnings(s.SqlSecurity, targetOdsMajor));
        }
        if (!SameDescription(s.Description, t.Description, options.IgnoreDescriptions))
            details.Add("Description changed");
        return new ComparisonResult(details, warnings);
    }

    private static ComparisonResult CompareTrigger(TriggerDefinition s, TriggerDefinition t, int targetOdsMajor, SchemaCompareOptions options)
    {
        var details = new List<string>();
        var warnings = new List<string>();
        if (s.Kind != t.Kind)
            details.Add($"Kind: {t.Kind} → {s.Kind}");
        if (!string.Equals(s.Table ?? string.Empty, t.Table ?? string.Empty, StringComparison.Ordinal))
            details.Add($"Table: {t.Table} → {s.Table}");
        if (s.Timing != t.Timing)
            details.Add($"Timing: {t.Timing} → {s.Timing}");
        if (s.Kind == TriggerKind.Dml && (s.OnInsert != t.OnInsert || s.OnUpdate != t.OnUpdate || s.OnDelete != t.OnDelete))
            details.Add("Events changed");
        if (s.Kind == TriggerKind.Database && !SameType(s.DatabaseEvent, t.DatabaseEvent))
            details.Add($"Event: {t.DatabaseEvent} → {s.DatabaseEvent}");
        if (s.Kind == TriggerKind.Ddl && !SameType(s.DdlEvents, t.DdlEvents))
            details.Add("DDL events changed");
        if (s.Position != t.Position)
            details.Add($"Position: {t.Position} → {s.Position}");
        if (s.Active != t.Active)
            details.Add(s.Active ? "Activated" : "Deactivated");
        if (!SameText(s.EngineName, t.EngineName) || !SameText(s.Entrypoint, t.Entrypoint))
            details.Add("External entry point changed");
        if (!SameSource(s.Source, t.Source, options.IgnoreWhitespaceInSource))
            details.Add("Body changed");
        if (!SameText(s.SqlSecurity, t.SqlSecurity))
        {
            details.Add($"SQL SECURITY: {DisplayOrDefault(t.SqlSecurity)} → {DisplayOrDefault(s.SqlSecurity)}");
            warnings.AddRange(SqlSecurityWarnings(s.SqlSecurity, targetOdsMajor));
        }
        if (!SameDescription(s.Description, t.Description, options.IgnoreDescriptions))
            details.Add("Description changed");
        return new ComparisonResult(details, warnings);
    }

    private static bool SamePrimaryKey(
        string? srcName, IReadOnlyList<string>? srcCols,
        string? tgtName, IReadOnlyList<string>? tgtCols)
    {
        var sc = srcCols ?? [];
        var tc = tgtCols ?? [];
        if (sc.Count == 0 && tc.Count == 0)
            return true;
        if (!sc.SequenceEqual(tc, StringComparer.Ordinal))
            return false;
        if (SchemaObjectDdl.IsSystemConstraintName(srcName) && SchemaObjectDdl.IsSystemConstraintName(tgtName))
            return true;
        return string.Equals(srcName ?? string.Empty, tgtName ?? string.Empty, StringComparison.Ordinal);
    }

    private static (List<T> Added, List<T> Dropped) DiffConstraints<T>(
        IReadOnlyList<T> source,
        IReadOnlyList<T> target,
        Func<T, string> nameOf,
        Func<T, string> signatureOf)
    {
        var added = new List<T>();
        var dropped = new List<T>();
        var unmatchedSource = new List<T>();
        var targetByName = new Dictionary<string, T>(StringComparer.Ordinal);
        var unmatchedTargetSystem = new List<T>();

        foreach (var item in target)
        {
            var name = nameOf(item);
            if (SchemaObjectDdl.IsSystemConstraintName(name))
                unmatchedTargetSystem.Add(item);
            else
                targetByName[name] = item;
        }

        foreach (var item in source)
        {
            var name = nameOf(item);
            if (!SchemaObjectDdl.IsSystemConstraintName(name))
            {
                if (targetByName.Remove(name, out var existing))
                {
                    if (!string.Equals(signatureOf(item), signatureOf(existing), StringComparison.Ordinal))
                    {
                        dropped.Add(existing);
                        added.Add(item);
                    }
                }
                else
                {
                    added.Add(item);
                }
            }
            else
            {
                unmatchedSource.Add(item);
            }
        }

        // Remaining named target constraints were removed.
        dropped.AddRange(targetByName.Values);

        // Match unnamed INTEG_* constraints by structural signature so different generated numbers don't diff.
        foreach (var item in unmatchedSource)
        {
            var sig = signatureOf(item);
            var matchIndex = unmatchedTargetSystem.FindIndex(t => string.Equals(signatureOf(t), sig, StringComparison.Ordinal));
            if (matchIndex >= 0)
                unmatchedTargetSystem.RemoveAt(matchIndex);
            else
                added.Add(item);
        }

        dropped.AddRange(unmatchedTargetSystem);
        return (added, dropped);
    }

    private static bool ParametersEqual(IReadOnlyList<ProcedureParameter>? source, IReadOnlyList<ProcedureParameter>? target)
    {
        var s = source ?? [];
        var t = target ?? [];
        if (s.Count != t.Count)
            return false;
        for (var i = 0; i < s.Count; i++)
        {
            if (!string.Equals(s[i].Name, t[i].Name, StringComparison.Ordinal)
                || !SameType(s[i].DataType, t[i].DataType)
                || s[i].NotNull != t[i].NotNull
                || !SameText(s[i].DefaultValue, t[i].DefaultValue))
                return false;
        }
        return true;
    }

    private static IReadOnlyList<string> TableWarnings(TableSchemaEntry entry, int targetOdsMajor)
    {
        var warnings = new List<string>();
        if (entry.Flags.Any(f => string.Equals(f, "external", StringComparison.OrdinalIgnoreCase)))
            warnings.Add("External table file path is not included in the generated DDL.");
        if (entry.Flags.Any(f => string.Equals(f, "global temporary", StringComparison.OrdinalIgnoreCase)))
            warnings.Add("Global temporary table row-preservation clause (ON COMMIT) is not included.");
        foreach (var col in entry.Definition.Columns)
            AddIdentityWarnings(warnings, col, targetOdsMajor);
        return warnings;
    }

    private static void AddIdentityWarnings(List<string> warnings, ColumnDefinition col, int targetOdsMajor)
    {
        if (!col.Identity || targetOdsMajor >= 13)
            return;
        if (col.IdentityAlways)
            warnings.Add($"Column {col.Name}: GENERATED ALWAYS AS IDENTITY requires Firebird 4+ and will be downgraded to BY DEFAULT.");
        if (col.IdentityIncrement != 1)
            warnings.Add($"Column {col.Name}: Firebird 3 only supports an identity increment of 1.");
    }

    private static IReadOnlyList<string> IndexWarnings(IndexDefinition index, DatabaseSchemaSnapshot target) =>
        !target.SupportsIndex(index)
            ? [$"Partial index {index.Name} (WHERE condition) requires Firebird 5+ (ODS 13.1) and will be skipped for the target database."]
            : [];

    private static IReadOnlyList<string> FunctionWarnings(FunctionDefinition f, int targetOdsMajor)
    {
        var warnings = new List<string>();
        if (f.Legacy)
            warnings.Add("Legacy UDFs cannot be synced automatically.");
        warnings.AddRange(SqlSecurityWarnings(f.SqlSecurity, targetOdsMajor));
        return warnings;
    }

    private static IReadOnlyList<string> SqlSecurityWarnings(string? sqlSecurity, int targetOdsMajor) =>
        targetOdsMajor < 13 && !string.IsNullOrWhiteSpace(sqlSecurity)
            ? [$"SQL SECURITY {sqlSecurity} requires Firebird 4+ (ODS 13) and will be omitted for the target database."]
            : [];

    private static bool SameText(string? a, string? b) =>
        string.Equals(NormText(a), NormText(b), StringComparison.Ordinal);

    private static bool SameType(string? a, string? b) =>
        string.Equals(NormText(a), NormText(b), StringComparison.OrdinalIgnoreCase);

    private static bool SameDescription(string? a, string? b, bool ignore) =>
        ignore || SameText(a, b);

    private static bool SameSource(string? a, string? b, bool ignoreWhitespace) =>
        string.Equals(NormSource(a, ignoreWhitespace), NormSource(b, ignoreWhitespace), StringComparison.Ordinal);

    private static string NormText(string? s) =>
        (s ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal).Trim();

    private static string NormSource(string? s, bool ignoreWhitespace)
    {
        var normalized = NormText(s);
        return ignoreWhitespace ? WhitespaceRun().Replace(normalized, " ") : normalized;
    }

    private static string NormAction(string? action) =>
        string.IsNullOrWhiteSpace(action) ? "NO ACTION" : action.Trim().ToUpperInvariant();

    private static string DisplayOrDefault(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "(default)" : value.Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRun();
}
