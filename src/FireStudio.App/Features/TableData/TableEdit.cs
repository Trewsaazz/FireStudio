using System.Text;

namespace FireStudio.App.Features.TableData;

// One statement to run, with its "?" parameters: text (Firebird converts it to the column's type),
// or bytes for binary columns.
public sealed record EditStatement(string Sql, IReadOnlyList<object?> Parameters, bool TargetsOneRow = false);

// Builds the INSERT/UPDATE/DELETE statements that commit a table data grid's staged edits. Rows
// are targeted by their primary key, using the values as loaded, so editing a key column works.
public static class TableEdit
{
    // Inserts the columns the user filled in; the others get their defaults (and triggers, e.g.
    // generators for IDs, still run). A row with nothing filled in inserts all defaults.
    public static EditStatement Insert(string table, IReadOnlyList<string> columns, TableRow row)
    {
        var edited = Enumerable.Range(0, columns.Count).Where(row.IsColumnDirty).ToList();
        if (edited.Count == 0)
            return new EditStatement($"insert into {TableQuery.Quote(table)} default values", []);

        var sql = InsertSql(table, edited.Select(i => columns[i]).ToArray());
        return new EditStatement(sql, edited.Select(i => ToParameter(row[i])).ToList());
    }

    internal static string InsertSql(string table, IReadOnlyList<string> columns) =>
        $"insert into {TableQuery.Quote(table)} ({string.Join(", ", columns.Select(TableQuery.Quote))})"
        + $" values ({string.Join(", ", Enumerable.Repeat("?", columns.Count))})";

    // Sets the edited columns of the row whose primary key had the loaded values.
    public static EditStatement Update(string table, IReadOnlyList<string> columns, IReadOnlyList<int> key, TableRow row)
    {
        var edited = Enumerable.Range(0, columns.Count).Where(row.IsColumnDirty).ToList();
        if (edited.Count == 0)
            throw new InvalidOperationException("The row has no edited columns.");

        var sql = new StringBuilder("update ").Append(TableQuery.Quote(table)).Append(" set ")
            .AppendJoin(", ", edited.Select(i => TableQuery.Quote(columns[i]) + " = ?"));
        var parameters = edited.Select(i => ToParameter(row[i])).ToList();
        AppendKeyCondition(sql, parameters, columns, key, row);
        return new EditStatement(sql.ToString(), parameters, TargetsOneRow: true);
    }

    public static EditStatement Delete(string table, IReadOnlyList<string> columns, IReadOnlyList<int> key, TableRow row)
    {
        var sql = new StringBuilder("delete from ").Append(TableQuery.Quote(table));
        var parameters = new List<object?>();
        AppendKeyCondition(sql, parameters, columns, key, row);
        return new EditStatement(sql.ToString(), parameters, TargetsOneRow: true);
    }

    // A value as a parameter: bytes as they are, anything else as text in the same unambiguous,
    // invariant form the grid shows it in.
    public static object? ToParameter(object? value) => value switch
    {
        null => null,
        byte[] bytes => bytes,
        _ => ValueFormatter.Format(value),
    };

    private static void AppendKeyCondition(
        StringBuilder sql, List<object?> parameters, IReadOnlyList<string> columns, IReadOnlyList<int> key, TableRow row)
    {
        if (key.Count == 0)
            throw new InvalidOperationException("Rows can only be targeted through a primary key.");

        sql.Append(" where ").AppendJoin(" and ", key.Select(i => TableQuery.Quote(columns[i]) + " = ?"));
        parameters.AddRange(key.Select(i => ToParameter(row.Original(i))));
    }
}
