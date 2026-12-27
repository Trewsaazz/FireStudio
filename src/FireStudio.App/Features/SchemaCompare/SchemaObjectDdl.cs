using System.Globalization;
using System.Text;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SchemaCompare;

// Canonical Firebird DDL rendering shared by diff previews and sync script generation.
public static class SchemaObjectDdl
{
    public static bool IsSystemConstraintName(string? name) =>
        !string.IsNullOrEmpty(name) && name.StartsWith("INTEG_", StringComparison.Ordinal);

    private static string ConstraintPrefix(string? name) =>
        IsSystemConstraintName(name) || string.IsNullOrEmpty(name)
            ? string.Empty
            : $"constraint {Ddl.Quote(name)} ";

    public static string DomainCreate(DomainDefinition domain)
    {
        var sql = $"create domain {Ddl.Quote(domain.Name)} as {domain.DataType.Trim()}";
        if (!string.IsNullOrWhiteSpace(domain.DefaultValue))
            sql += $" default {domain.DefaultValue.Trim()}";
        if (domain.NotNull)
            sql += " not null";
        if (!string.IsNullOrWhiteSpace(domain.Check))
            sql += $" check ({domain.Check.Trim()})";
        if (!string.IsNullOrWhiteSpace(domain.Collation))
            sql += $" collate {domain.Collation.Trim()}";
        return sql;
    }

    public static string Domain(DomainDefinition domain, bool includeComment = true) =>
        WithComment(DomainCreate(domain), includeComment ? CommentIfPresent("domain", domain.Name, domain.Description) : null);

    public static string GeneratorCreate(GeneratorDefinition generator) =>
        GeneratorCreate(generator, sourceOdsMajor: 13, targetOdsMajor: 13);

    // Firebird 4 (ODS 13+) changed START WITH from the current value to the first value returned.
    public static string GeneratorCreate(GeneratorDefinition generator, int sourceOdsMajor, int targetOdsMajor)
    {
        var start = generator.InitialValue;
        var sourceFb4 = sourceOdsMajor >= 13;
        var targetFb4 = targetOdsMajor >= 13;
        if (sourceFb4 && !targetFb4)
            start -= generator.Increment;
        else if (!sourceFb4 && targetFb4)
            start += generator.Increment;

        return string.Create(CultureInfo.InvariantCulture,
            $"create sequence {Ddl.Quote(generator.Name)} start with {start} increment by {generator.Increment}");
    }

    public static string Generator(GeneratorDefinition generator, bool includeComment = true) =>
        WithComment(GeneratorCreate(generator), includeComment ? CommentIfPresent("sequence", generator.Name, generator.Description) : null);

    public static string ExceptionCreate(ExceptionDefinition exception) =>
        $"create exception {Ddl.Quote(exception.Name)} {Ddl.Literal(exception.Message ?? string.Empty)}";

    public static string Exception(ExceptionDefinition exception, bool includeComment = true) =>
        WithComment(ExceptionCreate(exception), includeComment ? CommentIfPresent("exception", exception.Name, exception.Description) : null);

    public static string RoleCreate(RoleDefinition role) =>
        $"create role {Ddl.Quote(role.Name)}";

    public static string Role(RoleDefinition role, bool includeComment = true) =>
        WithComment(RoleCreate(role), includeComment ? CommentIfPresent("role", role.Name, role.Description) : null);

    public static string IdentityClause(ColumnDefinition column, int targetOdsMajor = 13)
    {
        var kind = column.IdentityAlways && targetOdsMajor >= 13 ? "always" : "by default";
        var sql = $"generated {kind} as identity";
        // Firebird 3 stores the value before the first insert and only supports a unit increment.
        if (targetOdsMajor < 13)
            return column.IdentityStart == 1 ? sql : string.Create(CultureInfo.InvariantCulture, $"{sql} (start with {column.IdentityStart - 1})");
        if (column.IdentityStart != 1 || column.IdentityIncrement != 1)
            sql += string.Create(CultureInfo.InvariantCulture, $" (start with {column.IdentityStart} increment by {column.IdentityIncrement})");
        return sql;
    }

    internal static string ComputedClause(ColumnDefinition column) => $"computed by ({column.ComputedBy.Trim()})";

    public static string ColumnDefinitionSql(ColumnDefinition column, int targetOdsMajor = 13)
    {
        if (!string.IsNullOrEmpty(column.ComputedBy))
            return $"{Ddl.Quote(column.Name)} {ComputedClause(column)}";

        var type = !string.IsNullOrEmpty(column.Domain)
            ? Ddl.Quote(column.Domain)
            : column.DataType.Trim();

        if (column.Identity)
            return $"{Ddl.Quote(column.Name)} {type} {IdentityClause(column, targetOdsMajor)}";

        var sql = $"{Ddl.Quote(column.Name)} {type}";
        if (!string.IsNullOrWhiteSpace(column.DefaultValue))
            sql += $" default {column.DefaultValue.Trim()}";
        if (column.NotNull)
            sql += " not null";
        if (!string.IsNullOrWhiteSpace(column.Collation))
            sql += $" collate {column.Collation.Trim()}";
        return sql;
    }

    public static string PrimaryKeyClause(string? name, IReadOnlyList<string> columns) =>
        $"{ConstraintPrefix(name)}primary key ({JoinQuoted(columns)})";

    public static string UniqueClause(UniqueConstraint constraint) =>
        $"{ConstraintPrefix(constraint.Name)}unique ({JoinQuoted(constraint.Columns)})";

    public static string CheckClause(CheckConstraint constraint) =>
        $"{ConstraintPrefix(constraint.Name)}check ({constraint.Condition.Trim()})";

    public static string ForeignKeyClause(ForeignKeyConstraint constraint)
    {
        var sql = $"{ConstraintPrefix(constraint.Name)}foreign key ({JoinQuoted(constraint.Columns)}) references {Ddl.Quote(constraint.ReferencedTable)} ({JoinQuoted(constraint.ReferencedColumns)})";
        if (!string.IsNullOrWhiteSpace(constraint.OnUpdate) && !string.Equals(constraint.OnUpdate, "NO ACTION", StringComparison.OrdinalIgnoreCase))
            sql += $" on update {constraint.OnUpdate.Trim().ToLowerInvariant()}";
        if (!string.IsNullOrWhiteSpace(constraint.OnDelete) && !string.Equals(constraint.OnDelete, "NO ACTION", StringComparison.OrdinalIgnoreCase))
            sql += $" on delete {constraint.OnDelete.Trim().ToLowerInvariant()}";
        return sql;
    }

    public static string TableCreate(TableSchemaEntry entry, bool includeForeignKeys = true, int targetOdsMajor = 13)
    {
        var table = entry.Definition;
        var parts = new List<string>(table.Columns.Count + 4);
        foreach (var column in table.Columns)
            parts.Add(ColumnDefinitionSql(column, targetOdsMajor));
        if (table.PrimaryKey is { Count: > 0 } pk)
            parts.Add(PrimaryKeyClause(table.PrimaryKeyName, pk));
        if (table.UniqueKeys is { Count: > 0 } uniques)
        {
            foreach (var unique in uniques)
                parts.Add(UniqueClause(unique));
        }
        if (table.Checks is { Count: > 0 } checks)
        {
            foreach (var check in checks)
                parts.Add(CheckClause(check));
        }
        if (includeForeignKeys && table.ForeignKeys is { Count: > 0 } fks)
        {
            foreach (var fk in fks)
                parts.Add(ForeignKeyClause(fk));
        }

        var indent = Environment.NewLine + "    ";
        var prefix = entry.Flags.Any(f => string.Equals(f, "global temporary", StringComparison.OrdinalIgnoreCase))
            ? "create global temporary table"
            : "create table";
        return $"{prefix} {Ddl.Quote(table.Name)} ({indent}{string.Join("," + indent, parts)}{Environment.NewLine})";
    }

    public static string Table(TableSchemaEntry entry, bool includeForeignKeys = true, bool includeComments = true, int targetOdsMajor = 13)
    {
        var statements = new List<string> { TableCreate(entry, includeForeignKeys, targetOdsMajor) };
        if (includeComments)
        {
            if (CommentIfPresent("table", entry.Definition.Name, entry.Definition.Description) is { } tableComment)
                statements.Add(tableComment);
            foreach (var column in entry.Definition.Columns)
            {
                if (!string.IsNullOrWhiteSpace(column.Description))
                    statements.Add(Ddl.ColumnComment(entry.Definition.Name, column.Name, column.Description));
            }
        }
        return Ddl.Script(statements);
    }

    public static string IndexCreate(IndexDefinition index)
    {
        var kind = (index.Unique ? "unique " : string.Empty) + (index.Descending ? "descending " : string.Empty);
        var key = !string.IsNullOrWhiteSpace(index.Expression)
            ? $"computed by ({index.Expression.Trim()})"
            : $"({JoinQuoted(index.Columns)})";
        var where = string.IsNullOrWhiteSpace(index.Condition) ? string.Empty : $" where {index.Condition.Trim()}";
        return $"create {kind}index {Ddl.Quote(index.Name)} on {Ddl.Quote(index.Table)} {key}{where}";
    }

    public static string Index(IndexDefinition index, bool includeInactiveAlter = true, bool includeComment = true)
    {
        var statements = new List<string> { IndexCreate(index) };
        if (includeInactiveAlter && !index.Active)
            statements.Add($"alter index {Ddl.Quote(index.Name)} inactive");
        if (includeComment && CommentIfPresent("index", index.Name, index.Description) is { } comment)
            statements.Add(comment);
        return Ddl.Script(statements);
    }

    public static string ViewCreate(ViewDefinition view, string verb = "create view")
    {
        var columns = view.Columns is { Count: > 0 } cols
            ? $" ({JoinQuoted(cols)})"
            : string.Empty;
        return $"{verb} {Ddl.Quote(view.Name)}{columns} as{Environment.NewLine}{NormalizeLineEndings(view.Source)}";
    }

    public static string View(ViewDefinition view, string verb = "create view", bool includeComment = true) =>
        WithComment(ViewCreate(view, verb), includeComment ? CommentIfPresent("view", view.Name, view.Description) : null);

    public static string ProcedureStatement(
        ProcedureDefinition procedure,
        string verb = "create procedure",
        int targetOdsMajor = 13,
        bool stubOnly = false)
    {
        var sb = new StringBuilder();
        sb.Append(verb).Append(' ').Append(Ddl.Quote(procedure.Name));

        if (procedure.Inputs is { Count: > 0 } inputs)
        {
            sb.Append(" (").AppendLine();
            for (var i = 0; i < inputs.Count; i++)
            {
                sb.Append("    ").Append(ParameterSql(inputs[i], includeDefault: true));
                if (i + 1 < inputs.Count)
                    sb.Append(',');
                sb.AppendLine();
            }
            sb.Append(')');
        }

        if (procedure.Outputs is { Count: > 0 } outputs)
        {
            sb.AppendLine().Append("returns (").AppendLine();
            for (var i = 0; i < outputs.Count; i++)
            {
                sb.Append("    ").Append(ParameterSql(outputs[i], includeDefault: false));
                if (i + 1 < outputs.Count)
                    sb.Append(',');
                sb.AppendLine();
            }
            sb.Append(')');
        }

        if (targetOdsMajor >= 13 && !string.IsNullOrWhiteSpace(procedure.SqlSecurity))
            sb.AppendLine().Append("sql security ").Append(procedure.SqlSecurity.Trim().ToLowerInvariant());

        if (!stubOnly && !string.IsNullOrWhiteSpace(procedure.EngineName))
        {
            sb.AppendLine()
                .Append("external name ").Append(Ddl.Literal(procedure.Entrypoint ?? string.Empty))
                .Append(" engine ").Append(Ddl.Quote(procedure.EngineName.Trim()));
            return sb.ToString();
        }

        var body = stubOnly
            ? (procedure.Outputs is { Count: > 0 } ? "begin\r\n    suspend;\r\nend" : "begin\r\nend")
            : NormalizeLineEndings(procedure.Source);
        sb.AppendLine().Append("as").AppendLine().Append(body);
        return sb.ToString();
    }

    public static string Procedure(ProcedureDefinition procedure, int targetOdsMajor = 13, bool includeComment = true) =>
        WithComment(ProcedureStatement(procedure, "create procedure", targetOdsMajor), includeComment ? CommentIfPresent("procedure", procedure.Name, procedure.Description) : null);

    public static string FunctionStatement(
        FunctionDefinition function,
        string verb = "create function",
        int targetOdsMajor = 13,
        bool stubOnly = false)
    {
        if (function.Legacy)
            return $"-- Legacy UDF {Ddl.Quote(function.Name)} ({function.Entrypoint} in {function.ModuleName}) cannot be synced automatically";

        var sb = new StringBuilder();
        sb.Append(verb).Append(' ').Append(Ddl.Quote(function.Name));

        if (function.Inputs is { Count: > 0 } inputs)
        {
            sb.Append(" (").AppendLine();
            for (var i = 0; i < inputs.Count; i++)
            {
                sb.Append("    ").Append(ParameterSql(inputs[i], includeDefault: true));
                if (i + 1 < inputs.Count)
                    sb.Append(',');
                sb.AppendLine();
            }
            sb.Append(')');
        }

        sb.AppendLine().Append("returns ").Append(function.ReturnType.Trim());
        if (function.ReturnNotNull)
            sb.Append(" not null");
        if (function.Deterministic)
            sb.Append(" deterministic");

        if (targetOdsMajor >= 13 && !string.IsNullOrWhiteSpace(function.SqlSecurity))
            sb.AppendLine().Append("sql security ").Append(function.SqlSecurity.Trim().ToLowerInvariant());

        if (!stubOnly && !string.IsNullOrWhiteSpace(function.EngineName))
        {
            sb.AppendLine()
                .Append("external name ").Append(Ddl.Literal(function.Entrypoint ?? string.Empty))
                .Append(" engine ").Append(Ddl.Quote(function.EngineName.Trim()));
            return sb.ToString();
        }

        var body = stubOnly
            ? "begin\r\n    return null;\r\nend"
            : NormalizeLineEndings(function.Source);
        sb.AppendLine().Append("as").AppendLine().Append(body);
        return sb.ToString();
    }

    public static string Function(FunctionDefinition function, int targetOdsMajor = 13, bool includeComment = true)
    {
        if (function.Legacy)
            return FunctionStatement(function);
        return WithComment(FunctionStatement(function, "create function", targetOdsMajor), includeComment ? CommentIfPresent("function", function.Name, function.Description) : null);
    }

    public static string PackageHeaderStatement(PackageDefinition package, string verb = "create or alter package", int targetOdsMajor = 13)
    {
        var sb = new StringBuilder();
        sb.Append(verb).Append(' ').Append(Ddl.Quote(package.Name));
        if (targetOdsMajor >= 13 && !string.IsNullOrWhiteSpace(package.SqlSecurity))
            sb.Append(" sql security ").Append(package.SqlSecurity.Trim().ToLowerInvariant());
        sb.AppendLine().Append("as").AppendLine().Append(NormalizeLineEndings(package.HeaderSource));
        return sb.ToString();
    }

    // Firebird has no CREATE OR ALTER PACKAGE BODY; use CREATE or RECREATE PACKAGE BODY.
    public static string PackageBodyStatement(PackageDefinition package, string verb = "recreate package body") =>
        $"{verb} {Ddl.Quote(package.Name)} as{Environment.NewLine}{NormalizeLineEndings(package.BodySource)}";

    public static string Package(PackageDefinition package, int targetOdsMajor = 13, bool includeComment = true)
    {
        var statements = new List<string> { PackageHeaderStatement(package, "create package", targetOdsMajor) };
        if (!string.IsNullOrWhiteSpace(package.BodySource))
            statements.Add(PackageBodyStatement(package, "create package body"));
        if (includeComment && CommentIfPresent("package", package.Name, package.Description) is { } comment)
            statements.Add(comment);
        return Ddl.Script(statements);
    }

    public static string TriggerStatement(TriggerDefinition trigger, string verb = "create trigger", int targetOdsMajor = 13)
    {
        var sb = new StringBuilder();
        sb.Append(verb).Append(' ').Append(Ddl.Quote(trigger.Name));

        var state = trigger.Active ? "active" : "inactive";
        var timing = trigger.Timing == TriggerTiming.Before ? "before" : "after";

        switch (trigger.Kind)
        {
            case TriggerKind.Dml:
                var actions = new List<string>(3);
                if (trigger.OnInsert) actions.Add("insert");
                if (trigger.OnUpdate) actions.Add("update");
                if (trigger.OnDelete) actions.Add("delete");
                sb.Append(" for ").Append(Ddl.Quote(trigger.Table)).AppendLine();
                sb.Append(state).Append(' ').Append(timing).Append(' ').Append(string.Join(" or ", actions))
                    .Append(" position ").Append(trigger.Position.ToString(CultureInfo.InvariantCulture));
                break;

            case TriggerKind.Database:
                sb.AppendLine();
                sb.Append(state).Append(" on ").Append((trigger.DatabaseEvent ?? string.Empty).Trim().ToLowerInvariant())
                    .Append(" position ").Append(trigger.Position.ToString(CultureInfo.InvariantCulture));
                break;

            case TriggerKind.Ddl:
                sb.AppendLine();
                sb.Append(state).Append(' ').Append(timing).Append(' ').Append((trigger.DdlEvents ?? string.Empty).Trim())
                    .Append(" position ").Append(trigger.Position.ToString(CultureInfo.InvariantCulture));
                break;
        }

        if (targetOdsMajor >= 13 && !string.IsNullOrWhiteSpace(trigger.SqlSecurity))
            sb.AppendLine().Append("sql security ").Append(trigger.SqlSecurity.Trim().ToLowerInvariant());

        if (!string.IsNullOrWhiteSpace(trigger.EngineName))
        {
            sb.AppendLine()
                .Append("external name ").Append(Ddl.Literal(trigger.Entrypoint ?? string.Empty))
                .Append(" engine ").Append(Ddl.Quote(trigger.EngineName.Trim()));
            return sb.ToString();
        }

        sb.AppendLine().Append("as").AppendLine().Append(NormalizeLineEndings(trigger.Source));
        return sb.ToString();
    }

    public static string Trigger(TriggerDefinition trigger, int targetOdsMajor = 13, bool includeComment = true) =>
        WithComment(TriggerStatement(trigger, "create trigger", targetOdsMajor), includeComment ? CommentIfPresent("trigger", trigger.Name, trigger.Description) : null);

    public static string ParameterSql(ProcedureParameter parameter, bool includeDefault)
    {
        var sql = $"{Ddl.Quote(parameter.Name)} {parameter.DataType.Trim()}";
        if (parameter.NotNull)
            sql += " not null";
        if (includeDefault && !string.IsNullOrWhiteSpace(parameter.DefaultValue))
            sql += $" default {parameter.DefaultValue.Trim()}";
        return sql;
    }

    private static string JoinQuoted(IEnumerable<string> names) =>
        string.Join(", ", names.Select(Ddl.Quote));

    private static string? CommentIfPresent(string kind, string name, string? description) =>
        string.IsNullOrWhiteSpace(description) ? null : Ddl.Comment(kind, name, description);

    private static string WithComment(string statement, string? comment) =>
        comment is null ? statement + ";" : Ddl.Script([statement, comment]);

    private static string NormalizeLineEndings(string? text) =>
        (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal).Trim().Replace("\n", Environment.NewLine, StringComparison.Ordinal);
}
