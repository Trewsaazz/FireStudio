using System.Globalization;
using System.Text;

namespace FireStudio.App.Features.TableData;

// Builds the SELECT that the table data grid runs for one page.
public static class TableQuery
{
    // Quotes an identifier exactly as stored in the system tables, so mixed-case and reserved
    // names work: CUSTOMERS -> "CUSTOMERS", My "odd" name -> "My ""odd"" name".
    public static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    // SELECT * from the table, optionally filtered by a WHERE condition the user typed, sorted by
    // one column, returning rows [skip+1, skip+take+1]: one more than asked for, so the caller can
    // tell whether another page exists (run it with maxRows = take).
    public static string Build(
        string table, string? filter, string? sortColumn, bool descending, int skip, int take,
        IReadOnlyList<string>? tieBreak = null, bool useDbKeyFallback = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfLessThan(take, 1);

        return BuildSelect(table, filter, sortColumn, descending, tieBreak, useDbKeyFallback)
            + string.Create(CultureInfo.InvariantCulture, $" rows {skip + 1} to {skip + take + 1}");
    }

    internal static string BuildSelect(
        string table, string? filter, string? sortColumn, bool descending,
        IReadOnlyList<string>? tieBreak = null, bool useDbKeyFallback = false)
    {
        var sql = new StringBuilder("select * from ").Append(Quote(table));

        if (!string.IsNullOrWhiteSpace(filter))
            // Keep trailing -- comments inside the parentheses so ORDER BY / ROWS stay active.
            sql.Append(" where (\n").Append(filter.Trim()).Append("\n)");

        var order = new List<string>();
        if (!string.IsNullOrEmpty(sortColumn))
            order.Add(Quote(sortColumn) + (descending ? " desc" : " asc"));
        if (tieBreak is { Count: > 0 })
            order.AddRange(tieBreak.Where(c => !string.Equals(c, sortColumn, StringComparison.Ordinal)).Select(Quote));
        else if (useDbKeyFallback)
            order.Add("rdb$db_key");

        if (order.Count > 0)
            sql.Append(" order by ").AppendJoin(", ", order);

        return sql.ToString();
    }
}
