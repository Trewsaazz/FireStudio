using System.Globalization;
using System.Text;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SchemaCompare;

public sealed record SyncScriptResult(string Script, int StatementCount, IReadOnlyList<string> Warnings);

// Generates a dependency-ordered Firebird DDL script that updates diff.Target to match diff.Source.
public static class SyncScriptGenerator
{
    public static SyncScriptResult Generate(SchemaDiffResult diff, IReadOnlySet<SchemaObjectKey>? included = null)
    {
        var source = diff.Source;
        var target = diff.Target;
        var options = diff.Options;
        var targetOds = target.OdsMajor;

        var selected = diff.Items
            .Where(item => item.Kind != SchemaDiffKind.Identical)
            .Where(item => included is null || included.Contains(item.Key))
            .Where(item => options.IncludeDrops || item.Kind != SchemaDiffKind.Removed)
            .ToList();

        var warnings = new List<string>();
        foreach (var item in selected)
        {
            foreach (var warning in item.Warnings)
                warnings.Add($"{item.Type} {item.Name}: {warning}");
        }

        if (selected.Count == 0)
            return new SyncScriptResult(string.Empty, 0, warnings);

        var byKey = selected.ToDictionary(i => i.Key);
        var scriptItems = new List<ScriptEntry>();
        var comments = new List<string>();

        // A section's banner is written just before its first statement, so a section nothing was added to leaves no trace.
        string? pendingSection = null;
        void Section(string title) => pendingSection = title;
        void FlushSection()
        {
            if (pendingSection is null)
                return;
            scriptItems.Add(new ScriptEntry(SectionBanner(pendingSection), IsPsql: false, IsComment: true));
            pendingSection = null;
        }
        void AddSql(string sql) { FlushSection(); scriptItems.Add(new ScriptEntry(sql, IsPsql: false, IsComment: false)); }
        void AddPsql(string sql) { FlushSection(); scriptItems.Add(new ScriptEntry(sql, IsPsql: true, IsComment: false)); }
        void AddNote(string text) { FlushSection(); scriptItems.Add(new ScriptEntry("-- " + text, IsPsql: false, IsComment: true)); }

        var droppedTables = selected
            .Where(i => i.Type == DatabaseObjectType.Table && i.Kind == SchemaDiffKind.Removed)
            .Select(i => i.Name)
            .ToHashSet(StringComparer.Ordinal);

        var modifiedTables = selected
            .Where(i => i.Type == DatabaseObjectType.Table && i.Kind == SchemaDiffKind.Modified && i.TableDetail is not null)
            .ToDictionary(i => i.Name, StringComparer.Ordinal);

        var droppedTableColumns = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        if (options.IncludeDrops)
        {
            foreach (var (tableName, item) in modifiedTables)
            {
                if (item.TableDetail!.DroppedColumns.Count > 0)
                    droppedTableColumns[tableName] = item.TableDetail.DroppedColumns.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
            }
        }

        // Track PK/UNIQUE changes per table so any external FK pointing at them can be dropped & re-added.
        var tablesWithDroppedKey = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (tableName, item) in modifiedTables)
        {
            var detail = item.TableDetail!;
            if (detail.PrimaryKeyChanged || detail.DroppedUniqueKeys.Count > 0)
                tablesWithDroppedKey.Add(tableName);
        }

        // Phase 1: Drop removed triggers, triggers whose Table/Kind changed, and triggers on dropped tables.
        var triggersToRecreate = new HashSet<string>(StringComparer.Ordinal);
        var droppedTriggers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in selected.Where(i => i.Type == DatabaseObjectType.Trigger))
        {
            if (item.Kind == SchemaDiffKind.Removed && options.IncludeDrops)
            {
                droppedTriggers.Add(item.Name);
            }
            else if (item.Kind == SchemaDiffKind.Modified)
            {
                var s = source.Triggers[item.Name];
                var t = target.Triggers[item.Name];
                if (s.Kind != t.Kind || !string.Equals(s.Table ?? string.Empty, t.Table ?? string.Empty, StringComparison.Ordinal))
                {
                    droppedTriggers.Add(item.Name);
                    triggersToRecreate.Add(item.Name);
                }
            }
        }
        if (options.IncludeDrops && droppedTables.Count > 0)
        {
            foreach (var trigger in target.Triggers.Values)
            {
                if (!string.IsNullOrEmpty(trigger.Table) && droppedTables.Contains(trigger.Table))
                    droppedTriggers.Add(trigger.Name);
            }
        }
        Section("Drop triggers");
        foreach (var name in droppedTriggers.OrderBy(n => n, StringComparer.Ordinal))
            AddSql($"drop trigger {Ddl.Quote(name)}");

        // Phase 2: Drop removed views in reverse dependency order.
        var viewsToDrop = selected
            .Where(i => i.Type == DatabaseObjectType.View && i.Kind == SchemaDiffKind.Removed && options.IncludeDrops)
            .Select(i => i.Name)
            .ToList();
        Section("Drop views");
        foreach (var viewName in OrderByDependency(viewsToDrop, DatabaseObjectType.View, target.Uses, reverse: true))
            AddSql($"drop view {Ddl.Quote(viewName)}");

        // Phase 3: Drop removed indices, structurally changed indices, and indices on dropped tables/columns.
        var indicesToRecreate = new HashSet<string>(StringComparer.Ordinal);
        var droppedIndices = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in selected.Where(i => i.Type == DatabaseObjectType.Index))
        {
            if (item.Kind == SchemaDiffKind.Removed && options.IncludeDrops)
            {
                droppedIndices.Add(item.Name);
            }
            else if (item.Kind == SchemaDiffKind.Modified)
            {
                var s = source.Indices[item.Name];
                var t = target.Indices[item.Name];
                if (!target.SupportsIndex(s))
                    continue;
                if (IndexStructureChanged(s, t, options.IgnoreWhitespaceInSource))
                {
                    droppedIndices.Add(item.Name);
                    indicesToRecreate.Add(item.Name);
                }
            }
        }
        if (options.IncludeDrops && (droppedTables.Count > 0 || droppedTableColumns.Count > 0))
        {
            foreach (var index in target.Indices.Values)
            {
                if (droppedTables.Contains(index.Table))
                    droppedIndices.Add(index.Name);
                else if (droppedTableColumns.TryGetValue(index.Table, out var cols) && index.Columns.Any(cols.Contains))
                    droppedIndices.Add(index.Name);
            }
        }
        Section("Drop indices");
        foreach (var name in droppedIndices.OrderBy(n => n, StringComparer.Ordinal))
            AddSql($"drop index {Ddl.Quote(name)}");

        // Phase 4: Drop removed/modified FKs + any target FK blocking a dropped table or altered PK/UNIQUE.
        var droppedFkKeys = new HashSet<(string Table, string Name)>();
        var fkDrops = new List<(string Table, string Name)>();
        var fkAdds = new List<(string Table, ForeignKeyConstraint Constraint)>();

        void QueueFkDrop(string tableName, string fkName)
        {
            if (droppedFkKeys.Add((tableName, fkName)))
                fkDrops.Add((tableName, fkName));
        }

        foreach (var (tableName, item) in modifiedTables)
        {
            var detail = item.TableDetail!;
            var addedNames = detail.AddedForeignKeys
                .Where(fk => !SchemaObjectDdl.IsSystemConstraintName(fk.Name))
                .Select(fk => fk.Name)
                .ToHashSet(StringComparer.Ordinal);

            foreach (var fk in detail.DroppedForeignKeys)
            {
                if (options.IncludeDrops || addedNames.Contains(fk.Name))
                    QueueFkDrop(tableName, fk.Name);
            }
            foreach (var fk in detail.AddedForeignKeys)
                fkAdds.Add((tableName, fk));
        }

        // Scan ALL target tables for FKs that reference a dropped table or a table whose PK/UNIQUE changes.
        var reAddTempFks = new List<(string Table, ForeignKeyConstraint Constraint)>();
        foreach (var entry in target.Tables.Values)
        {
            var tgtTable = entry.Definition;
            if (tgtTable.ForeignKeys is null)
                continue;
            foreach (var fk in tgtTable.ForeignKeys)
            {
                if (droppedFkKeys.Contains((tgtTable.Name, fk.Name)))
                    continue;

                var refsDroppedTable = droppedTables.Contains(fk.ReferencedTable);
                var refsChangedKey = tablesWithDroppedKey.Contains(fk.ReferencedTable);
                if (!refsDroppedTable && !refsChangedKey)
                    continue;

                if (refsDroppedTable && !options.IncludeDrops)
                    continue;

                QueueFkDrop(tgtTable.Name, fk.Name);

                // If the referencing table isn't being dropped and this FK still exists in source, re-add it later.
                if (!droppedTables.Contains(tgtTable.Name) && source.Tables.TryGetValue(tgtTable.Name, out var srcEntry))
                {
                    var matchingSrcFk = FindMatchingForeignKey(srcEntry.Definition, fk);
                    if (matchingSrcFk is not null && !fkAdds.Any(a => a.Table == tgtTable.Name && a.Constraint.Name == matchingSrcFk.Name))
                        reAddTempFks.Add((tgtTable.Name, matchingSrcFk));
                }
            }
        }
        fkAdds.AddRange(reAddTempFks);

        Section("Drop foreign keys");
        foreach (var (tableName, fkName) in fkDrops)
            AddSql($"alter table {Ddl.Quote(tableName)} drop constraint {Ddl.Quote(fkName)}");

        // Phase 5: Drop removed/modified CHECK, UNIQUE, and PK constraints on modified tables.
        Section("Drop check, unique and primary key constraints");
        foreach (var (tableName, item) in modifiedTables)
        {
            var detail = item.TableDetail!;
            var tgtTable = target.Tables[tableName].Definition;

            var addedCheckNames = detail.AddedChecks
                .Where(c => !SchemaObjectDdl.IsSystemConstraintName(c.Name))
                .Select(c => c.Name)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var check in detail.DroppedChecks)
            {
                if (options.IncludeDrops || addedCheckNames.Contains(check.Name))
                    AddSql($"alter table {Ddl.Quote(tableName)} drop constraint {Ddl.Quote(check.Name)}");
            }

            var addedUniqueNames = detail.AddedUniqueKeys
                .Where(u => !SchemaObjectDdl.IsSystemConstraintName(u.Name))
                .Select(u => u.Name)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var unique in detail.DroppedUniqueKeys)
            {
                if (options.IncludeDrops || addedUniqueNames.Contains(unique.Name))
                    AddSql($"alter table {Ddl.Quote(tableName)} drop constraint {Ddl.Quote(unique.Name)}");
            }

            if (detail.PrimaryKeyChanged && !string.IsNullOrEmpty(tgtTable.PrimaryKeyName))
                AddSql($"alter table {Ddl.Quote(tableName)} drop constraint {Ddl.Quote(tgtTable.PrimaryKeyName)}");
        }

        // Phase 6: Create & Alter foundational objects (Roles, Exceptions, Generators, Domains).
        Section("Roles");
        foreach (var item in selected.Where(i => i.Type == DatabaseObjectType.Role))
        {
            if (item.Kind == SchemaDiffKind.Added)
            {
                var r = source.Roles[item.Name];
                AddSql(SchemaObjectDdl.RoleCreate(r));
                AddCommentIfPresent("role", r.Name, r.Description, options, comments);
            }
            else if (item.Kind == SchemaDiffKind.Modified && !options.IgnoreDescriptions)
            {
                var s = source.Roles[item.Name];
                var t = target.Roles[item.Name];
                if (!SameText(s.Description, t.Description))
                    comments.Add(Ddl.Comment("role", s.Name, s.Description));
            }
        }

        Section("Exceptions");
        foreach (var item in selected.Where(i => i.Type == DatabaseObjectType.Exception))
        {
            if (item.Kind == SchemaDiffKind.Added)
            {
                var e = source.Exceptions[item.Name];
                AddSql(SchemaObjectDdl.ExceptionCreate(e));
                AddCommentIfPresent("exception", e.Name, e.Description, options, comments);
            }
            else if (item.Kind == SchemaDiffKind.Modified)
            {
                var s = source.Exceptions[item.Name];
                var t = target.Exceptions[item.Name];
                if (!string.Equals(s.Message ?? string.Empty, t.Message ?? string.Empty, StringComparison.Ordinal))
                    AddSql($"alter exception {Ddl.Quote(s.Name)} {Ddl.Literal(s.Message ?? string.Empty)}");
                if (!options.IgnoreDescriptions && !SameText(s.Description, t.Description))
                    comments.Add(Ddl.Comment("exception", s.Name, s.Description));
            }
        }

        Section("Sequences");
        foreach (var item in selected.Where(i => i.Type == DatabaseObjectType.Generator))
        {
            if (item.Kind == SchemaDiffKind.Added)
            {
                var g = source.Generators[item.Name];
                AddSql(SchemaObjectDdl.GeneratorCreate(g, source.OdsMajor, target.OdsMajor));
                AddCommentIfPresent("sequence", g.Name, g.Description, options, comments);
            }
            else if (item.Kind == SchemaDiffKind.Modified)
            {
                var s = source.Generators[item.Name];
                var t = target.Generators[item.Name];
                if (s.Increment != t.Increment)
                    AddSql(string.Create(CultureInfo.InvariantCulture, $"alter sequence {Ddl.Quote(s.Name)} increment by {s.Increment}"));
                if (!options.IgnoreDescriptions && !SameText(s.Description, t.Description))
                    comments.Add(Ddl.Comment("sequence", s.Name, s.Description));
            }
        }

        Section("Domains");
        foreach (var item in selected.Where(i => i.Type == DatabaseObjectType.Domain))
        {
            if (item.Kind == SchemaDiffKind.Added)
            {
                var d = source.Domains[item.Name];
                AddSql(SchemaObjectDdl.DomainCreate(d));
                AddCommentIfPresent("domain", d.Name, d.Description, options, comments);
            }
            else if (item.Kind == SchemaDiffKind.Modified)
            {
                var s = source.Domains[item.Name];
                var t = target.Domains[item.Name];
                var quoted = Ddl.Quote(s.Name);
                if (!SameType(s.DataType, t.DataType))
                    AddSql($"alter domain {quoted} type {s.DataType.Trim()}");
                if (!SameText(s.DefaultValue, t.DefaultValue))
                    AddSql(string.IsNullOrWhiteSpace(s.DefaultValue)
                        ? $"alter domain {quoted} drop default"
                        : $"alter domain {quoted} set default {s.DefaultValue.Trim()}");
                if (s.NotNull != t.NotNull)
                    AddSql($"alter domain {quoted} {(s.NotNull ? "set" : "drop")} not null");
                if (!SameText(s.Check, t.Check))
                {
                    if (!string.IsNullOrWhiteSpace(t.Check))
                        AddSql($"alter domain {quoted} drop constraint");
                    if (!string.IsNullOrWhiteSpace(s.Check))
                        AddSql($"alter domain {quoted} add check ({s.Check.Trim()})");
                }
                if (!SameType(s.Collation, t.Collation))
                    AddNote($"WARNING: Cannot alter collation on existing domain {quoted} ({t.Collation} -> {s.Collation})");
                if (!options.IgnoreDescriptions && !SameText(s.Description, t.Description))
                    comments.Add(Ddl.Comment("domain", s.Name, s.Description));
            }
        }

        // Phase 7: Create new tables (without FKs) & add/alter columns & non-FK constraints on modified tables.
        Section("Create tables");
        foreach (var item in selected.Where(i => i.Type == DatabaseObjectType.Table && i.Kind == SchemaDiffKind.Added))
        {
            var entry = source.Tables[item.Name];
            AddSql(SchemaObjectDdl.TableCreate(entry, includeForeignKeys: false, targetOdsMajor: targetOds));
            if (entry.Definition.ForeignKeys is { Count: > 0 } newFks)
            {
                foreach (var fk in newFks)
                    fkAdds.Add((entry.Definition.Name, fk));
            }
            AddCommentIfPresent("table", entry.Definition.Name, entry.Definition.Description, options, comments);
            if (!options.IgnoreDescriptions)
            {
                foreach (var col in entry.Definition.Columns)
                {
                    if (!string.IsNullOrWhiteSpace(col.Description))
                        comments.Add(Ddl.ColumnComment(entry.Definition.Name, col.Name, col.Description));
                }
            }
        }

        Section("Alter tables: columns, keys and checks");
        foreach (var (tableName, item) in modifiedTables)
        {
            var detail = item.TableDetail!;
            var srcTable = source.Tables[tableName].Definition;
            var tgtTable = target.Tables[tableName].Definition;
            var alter = $"alter table {Ddl.Quote(tableName)}";

            foreach (var col in detail.AddedColumns)
            {
                AddSql($"{alter} add {SchemaObjectDdl.ColumnDefinitionSql(col, targetOds)}");
                if (!options.IgnoreDescriptions && !string.IsNullOrWhiteSpace(col.Description))
                    comments.Add(Ddl.ColumnComment(tableName, col.Name, col.Description));
            }

            foreach (var colDiff in detail.ModifiedColumns)
            {
                var col = colDiff.Source!;
                var colAlter = $"{alter} alter column {Ddl.Quote(col.Name)}";

                if (colDiff.KindConversionWarning)
                {
                    AddNote($"WARNING: Column {Ddl.Quote(tableName)}.{Ddl.Quote(col.Name)} cannot be converted automatically between stored, computed, and identity");
                }
                else if (colDiff.ComputedChanged)
                {
                    AddSql($"{colAlter} computed by ({col.ComputedBy.Trim()})");
                }
                else
                {
                    if (colDiff.TypeOrDomainChanged)
                    {
                        var type = !string.IsNullOrEmpty(col.Domain) ? Ddl.Quote(col.Domain) : col.DataType.Trim();
                        AddSql($"{colAlter} type {type}");
                    }
                    if (colDiff.DefaultChanged)
                    {
                        AddSql(string.IsNullOrWhiteSpace(col.DefaultValue)
                            ? $"{colAlter} drop default"
                            : $"{colAlter} set default {col.DefaultValue.Trim()}");
                    }
                    if (colDiff.NotNullChanged)
                        AddSql($"{colAlter} {(col.NotNull ? "set" : "drop")} not null");
                    if (colDiff.CollationWarning)
                        AddNote($"WARNING: Cannot alter collation on existing column {Ddl.Quote(tableName)}.{Ddl.Quote(col.Name)}");
                }

                if (colDiff.DescriptionChanged && !options.IgnoreDescriptions)
                    comments.Add(Ddl.ColumnComment(tableName, col.Name, col.Description));
            }

            if (detail.PrimaryKeyChanged && srcTable.PrimaryKey is { Count: > 0 } pk)
                AddSql($"{alter} add {SchemaObjectDdl.PrimaryKeyClause(srcTable.PrimaryKeyName, pk)}");

            foreach (var unique in detail.AddedUniqueKeys)
                AddSql($"{alter} add {SchemaObjectDdl.UniqueClause(unique)}");

            foreach (var check in detail.AddedChecks)
                AddSql($"{alter} add {SchemaObjectDdl.CheckClause(check)}");

            if (detail.DescriptionChanged && !options.IgnoreDescriptions)
                comments.Add(Ddl.Comment("table", tableName, srcTable.Description));
        }

        // Phase 8: Create & Alter programmable objects (Package headers, stubs, Views, Functions, Procedures, Package bodies, Triggers).
        var addedOrModifiedPackages = selected
            .Where(i => i.Type == DatabaseObjectType.Package && i.Kind is SchemaDiffKind.Added or SchemaDiffKind.Modified)
            .ToList();
        Section("Package headers");
        foreach (var item in addedOrModifiedPackages)
        {
            var pkg = source.Packages[item.Name];
            var headerChanged = item.Kind == SchemaDiffKind.Added
                || !SameSource(pkg.HeaderSource, target.Packages[item.Name].HeaderSource, options.IgnoreWhitespaceInSource)
                || !SameText(pkg.SqlSecurity, target.Packages[item.Name].SqlSecurity);
            if (headerChanged)
                AddPsql(SchemaObjectDdl.PackageHeaderStatement(pkg, "create or alter package", targetOds));
            if (item.Kind == SchemaDiffKind.Added)
                AddCommentIfPresent("package", pkg.Name, pkg.Description, options, comments);
            else if (!options.IgnoreDescriptions && !SameText(pkg.Description, target.Packages[item.Name].Description))
                comments.Add(Ddl.Comment("package", pkg.Name, pkg.Description));
        }

        var addedOrModifiedFunctions = selected
            .Where(i => i.Type == DatabaseObjectType.Function && i.Kind is SchemaDiffKind.Added or SchemaDiffKind.Modified)
            .Where(i => !source.Functions[i.Name].Legacy)
            .ToList();
        var addedOrModifiedProcedures = selected
            .Where(i => i.Type == DatabaseObjectType.Procedure && i.Kind is SchemaDiffKind.Added or SchemaDiffKind.Modified)
            .ToList();
        var addedOrModifiedViews = selected
            .Where(i => i.Type == DatabaseObjectType.View && i.Kind is SchemaDiffKind.Added or SchemaDiffKind.Modified)
            .ToList();
        var addedOrModifiedTriggers = selected
            .Where(i => i.Type == DatabaseObjectType.Trigger && i.Kind is SchemaDiffKind.Added or SchemaDiffKind.Modified)
            .ToList();

        // Emit stubs for newly added standalone PSQL routines when multiple programmable objects are created/altered
        // so mutual or forward references compile on the first pass.
        var totalProgrammable = addedOrModifiedPackages.Count + addedOrModifiedFunctions.Count
            + addedOrModifiedProcedures.Count + addedOrModifiedViews.Count + addedOrModifiedTriggers.Count;
        if (totalProgrammable >= 2)
        {
            Section("Function and procedure stubs, so routines can refer to each other");
            foreach (var item in addedOrModifiedFunctions.Where(i => i.Kind == SchemaDiffKind.Added))
            {
                var fn = source.Functions[item.Name];
                if (string.IsNullOrWhiteSpace(fn.EngineName))
                    AddPsql(SchemaObjectDdl.FunctionStatement(fn, "create function", targetOds, stubOnly: true));
            }
            foreach (var item in addedOrModifiedProcedures.Where(i => i.Kind == SchemaDiffKind.Added))
            {
                var proc = source.Procedures[item.Name];
                if (string.IsNullOrWhiteSpace(proc.EngineName))
                    AddPsql(SchemaObjectDdl.ProcedureStatement(proc, "create procedure", targetOds, stubOnly: true));
            }
        }

        // Views in topological dependency order (base views before dependent views).
        var viewNames = addedOrModifiedViews.Select(i => i.Name).ToList();
        Section("Views");
        foreach (var viewName in OrderByDependency(viewNames, DatabaseObjectType.View, source.Uses, reverse: false))
        {
            var item = byKey[new SchemaObjectKey(DatabaseObjectType.View, viewName)];
            var v = source.Views[viewName];
            var defChanged = item.Kind == SchemaDiffKind.Added
                || !(v.Columns ?? []).SequenceEqual(target.Views[viewName].Columns ?? [], StringComparer.Ordinal)
                || !SameSource(v.Source, target.Views[viewName].Source, options.IgnoreWhitespaceInSource);
            if (defChanged)
                AddSql(SchemaObjectDdl.ViewCreate(v, "create or alter view"));
            if (item.Kind == SchemaDiffKind.Added)
                AddCommentIfPresent("view", v.Name, v.Description, options, comments);
            else if (!options.IgnoreDescriptions && !SameText(v.Description, target.Views[viewName].Description))
                comments.Add(Ddl.Comment("view", v.Name, v.Description));
        }

        // Standalone functions.
        Section("Functions");
        foreach (var item in addedOrModifiedFunctions)
        {
            var f = source.Functions[item.Name];
            var verb = item.Kind == SchemaDiffKind.Added && totalProgrammable >= 2 && string.IsNullOrWhiteSpace(f.EngineName)
                ? "alter function"
                : "create or alter function";
            var defChanged = item.Kind == SchemaDiffKind.Added || FunctionDefChanged(f, target.Functions[item.Name], options.IgnoreWhitespaceInSource);
            if (defChanged)
                AddPsql(SchemaObjectDdl.FunctionStatement(f, verb, targetOds));
            if (item.Kind == SchemaDiffKind.Added)
                AddCommentIfPresent("function", f.Name, f.Description, options, comments);
            else if (!options.IgnoreDescriptions && !SameText(f.Description, target.Functions[item.Name].Description))
                comments.Add(Ddl.Comment("function", f.Name, f.Description));
        }

        // Standalone procedures.
        Section("Procedures");
        foreach (var item in addedOrModifiedProcedures)
        {
            var p = source.Procedures[item.Name];
            var verb = item.Kind == SchemaDiffKind.Added && totalProgrammable >= 2 && string.IsNullOrWhiteSpace(p.EngineName)
                ? "alter procedure"
                : "create or alter procedure";
            var defChanged = item.Kind == SchemaDiffKind.Added || ProcedureDefChanged(p, target.Procedures[item.Name], options.IgnoreWhitespaceInSource);
            if (defChanged)
                AddPsql(SchemaObjectDdl.ProcedureStatement(p, verb, targetOds));
            if (item.Kind == SchemaDiffKind.Added)
                AddCommentIfPresent("procedure", p.Name, p.Description, options, comments);
            else if (!options.IgnoreDescriptions && !SameText(p.Description, target.Procedures[item.Name].Description))
                comments.Add(Ddl.Comment("procedure", p.Name, p.Description));
        }

        // Package bodies: RECREATE PACKAGE BODY whenever header OR body changed (Firebird drops the body or invalidates it on header alter).
        Section("Package bodies");
        foreach (var item in addedOrModifiedPackages)
        {
            var pkg = source.Packages[item.Name];
            var hasSrcBody = !string.IsNullOrWhiteSpace(pkg.BodySource);
            if (item.Kind == SchemaDiffKind.Added)
            {
                if (hasSrcBody)
                    AddPsql(SchemaObjectDdl.PackageBodyStatement(pkg, "create package body"));
            }
            else
            {
                var tgtPkg = target.Packages[item.Name];
                var hasTgtBody = !string.IsNullOrWhiteSpace(tgtPkg.BodySource);
                var headerChanged = !SameSource(pkg.HeaderSource, tgtPkg.HeaderSource, options.IgnoreWhitespaceInSource)
                    || !SameText(pkg.SqlSecurity, tgtPkg.SqlSecurity);
                var bodyChanged = !SameSource(pkg.BodySource, tgtPkg.BodySource, options.IgnoreWhitespaceInSource);

                if (hasSrcBody && (headerChanged || bodyChanged))
                    AddPsql(SchemaObjectDdl.PackageBodyStatement(pkg, "recreate package body"));
                else if (!hasSrcBody && hasTgtBody && options.IncludeDrops)
                    AddSql($"drop package body {Ddl.Quote(pkg.Name)}");
            }
        }

        // Triggers.
        Section("Triggers");
        foreach (var item in addedOrModifiedTriggers)
        {
            var t = source.Triggers[item.Name];
            if (item.Kind == SchemaDiffKind.Added || triggersToRecreate.Contains(item.Name))
            {
                AddPsql(SchemaObjectDdl.TriggerStatement(t, "create trigger", targetOds));
            }
            else
            {
                var tgt = target.Triggers[item.Name];
                if (TriggerDefChanged(t, tgt, options.IgnoreWhitespaceInSource))
                    AddPsql(SchemaObjectDdl.TriggerStatement(t, "create or alter trigger", targetOds));
                else if (t.Active != tgt.Active)
                    AddSql($"alter trigger {Ddl.Quote(t.Name)} {(t.Active ? "active" : "inactive")}");
            }

            if (item.Kind == SchemaDiffKind.Added)
                AddCommentIfPresent("trigger", t.Name, t.Description, options, comments);
            else if (!options.IgnoreDescriptions && !SameText(t.Description, target.Triggers[item.Name].Description))
                comments.Add(Ddl.Comment("trigger", t.Name, t.Description));
        }

        // Phase 9: Drop obsolete routines, columns, reorder columns, drop tables, domains, generators, exceptions, roles.
        if (options.IncludeDrops)
        {
            Section("Drop packages and routines");
            foreach (var item in selected.Where(i => i.Type == DatabaseObjectType.Package && i.Kind == SchemaDiffKind.Removed))
                AddSql($"drop package {Ddl.Quote(item.Name)}");

            var removedRoutines = selected
                .Where(i => i.Type is DatabaseObjectType.Procedure or DatabaseObjectType.Function && i.Kind == SchemaDiffKind.Removed)
                .ToList();
            if (removedRoutines.Count > 0)
            {
                var orderedRoutines = OrderRoutinesForDrop(removedRoutines, target.Uses, out var hasCycle);
                if (hasCycle)
                {
                    foreach (var r in removedRoutines)
                    {
                        if (r.Type == DatabaseObjectType.Procedure && target.Procedures.TryGetValue(r.Name, out var p) && string.IsNullOrWhiteSpace(p.EngineName))
                            AddPsql(SchemaObjectDdl.ProcedureStatement(p, "alter procedure", targetOds, stubOnly: true));
                        else if (r.Type == DatabaseObjectType.Function && target.Functions.TryGetValue(r.Name, out var f) && !f.Legacy && string.IsNullOrWhiteSpace(f.EngineName))
                            AddPsql(SchemaObjectDdl.FunctionStatement(f, "alter function", targetOds, stubOnly: true));
                    }
                }
                foreach (var r in orderedRoutines)
                {
                    if (r.Type == DatabaseObjectType.Procedure)
                        AddSql($"drop procedure {Ddl.Quote(r.Name)}");
                    else if (target.Functions.TryGetValue(r.Name, out var f) && f.Legacy)
                        AddNote($"WARNING: Legacy UDF {Ddl.Quote(r.Name)} must be dropped manually if no longer needed");
                    else
                        AddSql($"drop function {Ddl.Quote(r.Name)}");
                }
            }
        }

        Section("Drop and reorder columns");
        foreach (var (tableName, item) in modifiedTables)
        {
            var detail = item.TableDetail!;
            var alter = $"alter table {Ddl.Quote(tableName)}";
            if (options.IncludeDrops)
            {
                foreach (var col in detail.DroppedColumns)
                    AddSql($"{alter} drop {Ddl.Quote(col.Name)}");
            }
            if (!options.IgnoreColumnPositions && detail.PositionOrderChanged)
            {
                var srcTable = source.Tables[tableName].Definition;
                var tgtTable = target.Tables[tableName].Definition;
                foreach (var posSql in BuildPositionChanges(alter, srcTable, tgtTable, options.IncludeDrops))
                    AddSql(posSql);
            }
        }

        if (options.IncludeDrops)
        {
            Section("Drop tables, domains, sequences, exceptions and roles");
            foreach (var name in droppedTables.OrderBy(n => n, StringComparer.Ordinal))
                AddSql($"drop table {Ddl.Quote(name)}");
            foreach (var item in selected.Where(i => i.Type == DatabaseObjectType.Domain && i.Kind == SchemaDiffKind.Removed))
                AddSql($"drop domain {Ddl.Quote(item.Name)}");
            foreach (var item in selected.Where(i => i.Type == DatabaseObjectType.Generator && i.Kind == SchemaDiffKind.Removed))
                AddSql($"drop sequence {Ddl.Quote(item.Name)}");
            foreach (var item in selected.Where(i => i.Type == DatabaseObjectType.Exception && i.Kind == SchemaDiffKind.Removed))
                AddSql($"drop exception {Ddl.Quote(item.Name)}");
            foreach (var item in selected.Where(i => i.Type == DatabaseObjectType.Role && i.Kind == SchemaDiffKind.Removed))
                AddSql($"drop role {Ddl.Quote(item.Name)}");
        }

        // Phase 10: Foreign keys, indices, and comments.
        Section("Foreign keys");
        foreach (var (tableName, fk) in fkAdds)
            AddSql($"alter table {Ddl.Quote(tableName)} add {SchemaObjectDdl.ForeignKeyClause(fk)}");

        Section("Indices");
        foreach (var item in selected.Where(i => i.Type == DatabaseObjectType.Index && i.Kind is SchemaDiffKind.Added or SchemaDiffKind.Modified))
        {
            var idx = source.Indices[item.Name];
            if (!target.SupportsIndex(idx))
            {
                AddNote($"Skipped partial index {Ddl.Quote(idx.Name)}: WHERE condition requires Firebird 5+ (ODS 13.1)");
                continue;
            }
            if (item.Kind == SchemaDiffKind.Added || indicesToRecreate.Contains(item.Name))
            {
                AddSql(SchemaObjectDdl.IndexCreate(idx));
                if (!idx.Active)
                    AddSql($"alter index {Ddl.Quote(idx.Name)} inactive");
            }
            else if (idx.Active != target.Indices[item.Name].Active)
            {
                AddSql($"alter index {Ddl.Quote(idx.Name)} {(idx.Active ? "active" : "inactive")}");
            }

            if (item.Kind == SchemaDiffKind.Added)
                AddCommentIfPresent("index", idx.Name, idx.Description, options, comments);
            else if (!options.IgnoreDescriptions && !SameText(idx.Description, target.Indices[item.Name].Description))
                comments.Add(Ddl.Comment("index", idx.Name, idx.Description));
        }

        Section("Descriptions");
        foreach (var comment in comments)
            AddSql(comment);

        var statementCount = scriptItems.Count(e => !e.IsComment);
        if (statementCount == 0 && scriptItems.Count == 0)
            return new SyncScriptResult(string.Empty, 0, warnings);

        var script = RenderScript(source.Name, target.Name, diff, statementCount, warnings, scriptItems);
        return new SyncScriptResult(script, statementCount, warnings);
    }

    private sealed record ScriptEntry(string Sql, bool IsPsql, bool IsComment);

    private static string SectionBanner(string title)
    {
        var rule = "-- " + new string('=', 60);
        return rule + Environment.NewLine + "-- " + title + Environment.NewLine + rule;
    }

    private static string RenderScript(
        string sourceName,
        string targetName,
        SchemaDiffResult diff,
        int statementCount,
        IReadOnlyList<string> warnings,
        IReadOnlyList<ScriptEntry> entries)
    {
        var sb = new StringBuilder();
        sb.Append("-- Schema sync script: ").Append(sourceName).Append(" -> ").AppendLine(targetName);
        sb.Append("-- Summary: ")
            .Append(diff.AddedCount).Append(" added, ")
            .Append(diff.ModifiedCount).Append(" modified, ")
            .Append(diff.RemovedCount).Append(" removed")
            .Append(" (").Append(statementCount).Append(" statements)").AppendLine();
        foreach (var warning in warnings)
            sb.Append("-- WARNING: ").AppendLine(warning);
        sb.AppendLine();

        // Pick an alternate terminator that doesn't appear in any PSQL statement body.
        var altTerm = "^";
        if (entries.Any(e => e.IsPsql && e.Sql.Contains(altTerm, StringComparison.Ordinal)))
            altTerm = new[] { "!!", "$$", "~", "##" }.FirstOrDefault(t => entries.All(e => !e.IsPsql || !e.Sql.Contains(t, StringComparison.Ordinal))) ?? "^";

        var currentTerm = ";";
        foreach (var entry in entries)
        {
            if (entry.IsComment)
            {
                sb.AppendLine(entry.Sql).AppendLine();
                continue;
            }

            var neededTerm = entry.IsPsql ? altTerm : ";";
            if (currentTerm != neededTerm)
            {
                sb.Append("SET TERM ").Append(neededTerm).Append(' ').AppendLine(currentTerm).AppendLine();
                currentTerm = neededTerm;
            }

            sb.Append(entry.Sql).AppendLine(currentTerm).AppendLine();
        }

        if (currentTerm != ";")
            sb.Append("SET TERM ; ").AppendLine(currentTerm);

        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    private static IEnumerable<string> BuildPositionChanges(
        string alterTable,
        TableDefinition srcTable,
        TableDefinition tgtTable,
        bool includeDrops)
    {
        var srcNames = srcTable.Columns.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var tgtNames = tgtTable.Columns.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);

        // After Phase 7 adds and Phase 9 drops, existing columns keep their relative target order and new columns sit at the end.
        var current = tgtTable.Columns
            .Select(c => c.Name)
            .Where(name => !includeDrops || srcNames.Contains(name))
            .Concat(srcTable.Columns.Select(c => c.Name).Where(name => !tgtNames.Contains(name)))
            .ToList();

        var wanted = srcTable.Columns.Select(c => c.Name).ToList();
        for (var i = 0; i < wanted.Count && i < current.Count; i++)
        {
            if (string.Equals(current[i], wanted[i], StringComparison.Ordinal))
                continue;
            var moved = wanted[i];
            var oldIndex = current.IndexOf(moved);
            if (oldIndex < 0)
                continue;
            current.RemoveAt(oldIndex);
            current.Insert(i, moved);
            yield return $"{alterTable} alter column {Ddl.Quote(moved)} position {(i + 1).ToString(CultureInfo.InvariantCulture)}";
        }
    }

    private static IReadOnlyList<string> OrderByDependency(
        IReadOnlyList<string> names,
        DatabaseObjectType type,
        IReadOnlyDictionary<SchemaObjectKey, IReadOnlyList<DependencyInfo>> uses,
        bool reverse)
    {
        var set = names.ToHashSet(StringComparer.Ordinal);
        var ordered = new List<string>(names.Count);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);

        void Visit(string name)
        {
            if (!visited.Add(name))
                return;
            visiting.Add(name);
            if (uses.TryGetValue(new SchemaObjectKey(type, name), out var deps))
            {
                foreach (var dep in deps)
                {
                    if (dep.Type == type && set.Contains(dep.Name) && !visiting.Contains(dep.Name))
                        Visit(dep.Name);
                }
            }
            visiting.Remove(name);
            ordered.Add(name);
        }

        foreach (var name in names.OrderBy(n => n, StringComparer.Ordinal))
            Visit(name);

        if (reverse)
            ordered.Reverse();
        return ordered;
    }

    private static IReadOnlyList<SchemaDiffItem> OrderRoutinesForDrop(
        IReadOnlyList<SchemaDiffItem> routines,
        IReadOnlyDictionary<SchemaObjectKey, IReadOnlyList<DependencyInfo>> uses,
        out bool hasCycle)
    {
        var byKey = routines.ToDictionary(r => r.Key);
        var ordered = new List<SchemaDiffItem>(routines.Count);
        var visiting = new HashSet<SchemaObjectKey>();
        var visited = new HashSet<SchemaObjectKey>();
        var foundCycle = false;

        void Visit(SchemaObjectKey key)
        {
            if (visited.Contains(key))
                return;
            if (!visiting.Add(key))
            {
                foundCycle = true;
                return;
            }
            if (uses.TryGetValue(key, out var deps))
            {
                foreach (var dep in deps)
                {
                    var depKey = new SchemaObjectKey(dep.Type, dep.Name);
                    if (byKey.ContainsKey(depKey))
                        Visit(depKey);
                }
            }
            visiting.Remove(key);
            visited.Add(key);
            ordered.Add(byKey[key]);
        }

        foreach (var r in routines.OrderBy(x => x.Name, StringComparer.Ordinal))
            Visit(r.Key);

        hasCycle = foundCycle;
        ordered.Reverse();
        return ordered;
    }

    private static ForeignKeyConstraint? FindMatchingForeignKey(TableDefinition srcTable, ForeignKeyConstraint tgtFk)
    {
        if (srcTable.ForeignKeys is null)
            return null;
        if (!SchemaObjectDdl.IsSystemConstraintName(tgtFk.Name))
            return srcTable.ForeignKeys.FirstOrDefault(fk => string.Equals(fk.Name, tgtFk.Name, StringComparison.Ordinal));
        return srcTable.ForeignKeys.FirstOrDefault(fk =>
            fk.Columns.SequenceEqual(tgtFk.Columns, StringComparer.Ordinal)
            && string.Equals(fk.ReferencedTable, tgtFk.ReferencedTable, StringComparison.Ordinal)
            && fk.ReferencedColumns.SequenceEqual(tgtFk.ReferencedColumns, StringComparer.Ordinal)
            && string.Equals(NormAction(fk.OnUpdate), NormAction(tgtFk.OnUpdate), StringComparison.Ordinal)
            && string.Equals(NormAction(fk.OnDelete), NormAction(tgtFk.OnDelete), StringComparison.Ordinal));
    }

    private static bool IndexStructureChanged(IndexDefinition s, IndexDefinition t, bool ignoreWhitespace) =>
        !string.Equals(s.Table, t.Table, StringComparison.Ordinal)
        || !(s.Columns ?? []).SequenceEqual(t.Columns ?? [], StringComparer.Ordinal)
        || !SameSource(s.Expression, t.Expression, ignoreWhitespace)
        || !SameSource(s.Condition, t.Condition, ignoreWhitespace)
        || s.Unique != t.Unique
        || s.Descending != t.Descending;

    private static bool FunctionDefChanged(FunctionDefinition s, FunctionDefinition t, bool ignoreWhitespace) =>
        !ParametersEqual(s.Inputs, t.Inputs)
        || !SameType(s.ReturnType, t.ReturnType)
        || s.ReturnNotNull != t.ReturnNotNull
        || s.Deterministic != t.Deterministic
        || !SameText(s.EngineName, t.EngineName)
        || !SameText(s.Entrypoint, t.Entrypoint)
        || !SameSource(s.Source, t.Source, ignoreWhitespace)
        || !SameText(s.SqlSecurity, t.SqlSecurity);

    private static bool ProcedureDefChanged(ProcedureDefinition s, ProcedureDefinition t, bool ignoreWhitespace) =>
        !ParametersEqual(s.Inputs, t.Inputs)
        || !ParametersEqual(s.Outputs, t.Outputs)
        || !SameText(s.EngineName, t.EngineName)
        || !SameText(s.Entrypoint, t.Entrypoint)
        || !SameSource(s.Source, t.Source, ignoreWhitespace)
        || !SameText(s.SqlSecurity, t.SqlSecurity);

    private static bool TriggerDefChanged(TriggerDefinition s, TriggerDefinition t, bool ignoreWhitespace) =>
        s.Kind != t.Kind
        || !string.Equals(s.Table ?? string.Empty, t.Table ?? string.Empty, StringComparison.Ordinal)
        || s.Timing != t.Timing
        || (s.Kind == TriggerKind.Dml && (s.OnInsert != t.OnInsert || s.OnUpdate != t.OnUpdate || s.OnDelete != t.OnDelete))
        || (s.Kind == TriggerKind.Database && !SameType(s.DatabaseEvent, t.DatabaseEvent))
        || (s.Kind == TriggerKind.Ddl && !SameType(s.DdlEvents, t.DdlEvents))
        || s.Position != t.Position
        || !SameText(s.EngineName, t.EngineName)
        || !SameText(s.Entrypoint, t.Entrypoint)
        || !SameSource(s.Source, t.Source, ignoreWhitespace)
        || !SameText(s.SqlSecurity, t.SqlSecurity);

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

    private static void AddCommentIfPresent(string kind, string name, string? description, SchemaCompareOptions options, List<string> comments)
    {
        if (!options.IgnoreDescriptions && !string.IsNullOrWhiteSpace(description))
            comments.Add(Ddl.Comment(kind, name, description));
    }

    private static bool SameText(string? a, string? b) =>
        string.Equals(NormText(a), NormText(b), StringComparison.Ordinal);

    private static bool SameType(string? a, string? b) =>
        string.Equals(NormText(a), NormText(b), StringComparison.OrdinalIgnoreCase);

    private static bool SameSource(string? a, string? b, bool ignoreWhitespace)
    {
        var na = NormText(a);
        var nb = NormText(b);
        if (ignoreWhitespace)
        {
            na = System.Text.RegularExpressions.Regex.Replace(na, @"\s+", " ");
            nb = System.Text.RegularExpressions.Regex.Replace(nb, @"\s+", " ");
        }
        return string.Equals(na, nb, StringComparison.Ordinal);
    }

    private static string NormText(string? s) =>
        (s ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal).Trim();

    private static string NormAction(string? action) =>
        string.IsNullOrWhiteSpace(action) ? "NO ACTION" : action.Trim().ToUpperInvariant();
}
