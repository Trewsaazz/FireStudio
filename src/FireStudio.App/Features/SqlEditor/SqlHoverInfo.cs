using System.Text;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

/// <summary>
/// Builds concise hover tooltip text for database objects under the pointer in SQL/PSQL editors.
/// </summary>
public static class SqlHoverInfo
{
    private const int MaxColumnsShown = 12;

    public static string? Describe(
        string text,
        int offset,
        SchemaOutline? outline,
        IReadOnlyList<SqlToken>? tokens = null)
    {
        if (outline is null || string.IsNullOrEmpty(text))
            return null;

        var target = SqlSymbolResolver.Resolve(text, offset, outline, tokens);
        if (target is null)
            return null;

        return target.Type switch
        {
            DatabaseObjectType.Table or DatabaseObjectType.View => DescribeRelation(outline, target),
            DatabaseObjectType.Procedure or DatabaseObjectType.Function => DescribeRoutine(outline, target),
            DatabaseObjectType.Package => DescribePackage(outline, target),
            _ => null,
        };
    }

    private static string? DescribeRelation(SchemaOutline outline, SqlSymbolTarget target)
    {
        var relation = outline.Relations.FirstOrDefault(r =>
            !r.IsSystem && string.Equals(r.Name, target.Name, StringComparison.Ordinal));
        if (relation is null)
            return null;

        var sb = new StringBuilder();
        sb.Append(relation.IsView ? "VIEW " : "TABLE ").Append(relation.Name);
        if (relation.Columns.Count == 0)
            return sb.ToString();

        var pk = relation.PrimaryKey.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var shown = Math.Min(relation.Columns.Count, MaxColumnsShown);
        for (var i = 0; i < shown; i++)
        {
            var col = relation.Columns[i];
            sb.AppendLine();
            sb.Append("  ").Append(col.Name).Append(": ").Append(col.DataType);
            if (pk.Contains(col.Name))
                sb.Append(" (PK)");
        }

        if (relation.Columns.Count > MaxColumnsShown)
        {
            sb.AppendLine();
            sb.Append($"  … +{relation.Columns.Count - MaxColumnsShown} more");
        }

        return sb.ToString();
    }

    private static string? DescribeRoutine(SchemaOutline outline, SqlSymbolTarget target)
    {
        var kind = target.Type == DatabaseObjectType.Procedure ? OutlineRoutineKind.Procedure : OutlineRoutineKind.Function;
        var routine = outline.Routines.FirstOrDefault(r =>
            !r.IsSystem && r.Kind == kind && string.IsNullOrEmpty(r.Package)
            && string.Equals(r.Name, target.Name, StringComparison.Ordinal));
        if (routine is null)
            return null;

        return FormatRoutine(routine, packageName: null);
    }

    private static string? DescribePackage(SchemaOutline outline, SqlSymbolTarget target)
    {
        if (target.RoutineName is { } routineName)
        {
            var member = outline.Routines.FirstOrDefault(r =>
                !r.IsSystem && string.Equals(r.Package, target.Name, StringComparison.Ordinal)
                && string.Equals(r.Name, routineName, StringComparison.Ordinal));
            if (member is not null)
                return FormatRoutine(member, target.Name);
        }

        var count = outline.Routines.Count(r => !r.IsSystem && string.Equals(r.Package, target.Name, StringComparison.Ordinal));
        return $"PACKAGE {target.Name} ({count} routines)";
    }

    private static string FormatRoutine(OutlineRoutine routine, string? packageName)
    {
        var kindLabel = routine.Kind == OutlineRoutineKind.Procedure ? "PROCEDURE" : "FUNCTION";
        var fullName = string.IsNullOrEmpty(packageName) ? routine.Name : $"{packageName}.{routine.Name}";
        var inputs = string.Join(", ", routine.Inputs.Select(p => $"{p.Name}: {p.DataType}"));
        var sb = new StringBuilder($"{kindLabel} {fullName}({inputs})");

        if (routine.Kind == OutlineRoutineKind.Function && !string.IsNullOrEmpty(routine.ReturnType))
            sb.Append($" RETURNS {routine.ReturnType}");
        else if (routine.Outputs.Count > 0)
        {
            var outputs = string.Join(", ", routine.Outputs.Select(p => $"{p.Name}: {p.DataType}"));
            sb.AppendLine();
            sb.Append($"  RETURNS ({outputs})");
        }

        return sb.ToString();
    }
}
