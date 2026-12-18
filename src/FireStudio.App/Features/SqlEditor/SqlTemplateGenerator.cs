using System.Text;
using FireStudio.App.Features.TableData;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

public enum SqlTemplateKind
{
    Select,
    Insert,
    Update,
    Delete,
    ExecuteProcedure,
}

/// <summary>
/// Generates starter Firebird SQL templates for Explorer tables, views, and procedures.
/// </summary>
public static class SqlTemplateGenerator
{
    public static string Generate(DatabaseObjectType type, string name, SqlTemplateKind kind, SchemaOutline? outline)
    {
        var quotedName = TableQuery.Quote(name);
        if (kind == SqlTemplateKind.ExecuteProcedure || type == DatabaseObjectType.Procedure)
        {
            var proc = outline?.Routines.FirstOrDefault(r =>
                !r.IsSystem && r.Kind == OutlineRoutineKind.Procedure && string.IsNullOrEmpty(r.Package)
                && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));

            var args = proc?.Inputs.Select(p => $":{p.Name}").ToList() ?? [];
            var argList = args.Count > 0 ? $"({string.Join(", ", args)})" : string.Empty;
            return proc?.Selectable == true
                ? $"select * from {quotedName}{argList};"
                : $"execute procedure {quotedName}{argList};";
        }

        var relation = outline?.Relations.FirstOrDefault(r =>
            !r.IsSystem && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
        var columns = relation?.Columns.Select(c => c.Name).ToList() ?? [];
        var pk = relation?.PrimaryKey ?? [];

        return kind switch
        {
            SqlTemplateKind.Select => BuildSelect(quotedName, columns),
            SqlTemplateKind.Insert => BuildInsert(quotedName, columns),
            SqlTemplateKind.Update => BuildUpdate(quotedName, columns, pk),
            SqlTemplateKind.Delete => BuildDelete(quotedName, columns, pk),
            _ => $"select * from {quotedName};",
        };
    }

    private static string BuildSelect(string quotedName, IReadOnlyList<string> columns)
    {
        if (columns.Count == 0)
            return $"select *\r\nfrom {quotedName};";

        var list = string.Join(",\r\n    ", columns.Select(TableQuery.Quote));
        return $"select\r\n    {list}\r\nfrom {quotedName};";
    }

    private static string BuildInsert(string quotedName, IReadOnlyList<string> columns)
    {
        if (columns.Count == 0)
            return $"insert into {quotedName} ()\r\nvalues ();";

        var colList = string.Join(", ", columns.Select(TableQuery.Quote));
        var paramList = string.Join(", ", columns.Select(c => ":" + c));
        return $"insert into {quotedName} ({colList})\r\nvalues ({paramList});";
    }

    private static string BuildUpdate(string quotedName, IReadOnlyList<string> columns, IReadOnlyList<string> pk)
    {
        var nonPk = columns.Where(c => !pk.Contains(c, StringComparer.OrdinalIgnoreCase)).ToList();
        var setCols = nonPk.Count > 0 ? nonPk : columns;
        var setClause = setCols.Count > 0
            ? string.Join(",\r\n    ", setCols.Select(c => $"{TableQuery.Quote(c)} = :{c}"))
            : "-- column = :value";

        var sb = new StringBuilder();
        sb.AppendLine($"update {quotedName}");
        sb.AppendLine($"set {setClause}");
        sb.Append(BuildWhere(pk.Count > 0 ? pk : columns.Take(1).ToList()));
        sb.Append(';');
        return sb.ToString();
    }

    private static string BuildDelete(string quotedName, IReadOnlyList<string> columns, IReadOnlyList<string> pk)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"delete from {quotedName}");
        sb.Append(BuildWhere(pk.Count > 0 ? pk : columns.Take(1).ToList()));
        sb.Append(';');
        return sb.ToString();
    }

    private static string BuildWhere(IReadOnlyList<string> keyColumns) =>
        keyColumns.Count > 0
            ? "where " + string.Join(" and ", keyColumns.Select(c => $"{TableQuery.Quote(c)} = :{c}"))
            : "where -- condition";
}
