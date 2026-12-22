using System.Text;
using FireStudio.App.Features.TableData;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

// Turns result rows into text to copy: TSV (what spreadsheets paste), CSV (RFC 4180) or INSERT
// statements. Values are written in full and in invariant formats, unlike the grid, which
// shortens binary values; NULL is an empty field in TSV and CSV.
public static class ResultExport
{
    // The table INSERTs name when the columns do not all come from one table: for the user to replace.
    public const string TableNamePlaceholder = "TABLE_NAME";

    private const string LineEnd = "\r\n";

    public static string ToTsv(IReadOnlyList<ResultColumn> columns, IEnumerable<object?[]> rows) =>
        Delimited(columns, rows, '\t');

    public static string ToCsv(IReadOnlyList<ResultColumn> columns, IEnumerable<object?[]> rows) =>
        Delimited(columns, rows, ',');

    // One INSERT per row, into the table every column comes from (or TABLE_NAME), naming each
    // column by its field (or its name, for an expression).
    public static string ToInserts(IReadOnlyList<ResultColumn> columns, IEnumerable<object?[]> rows)
    {
        var relations = columns.Select(column => column.Relation).Distinct(StringComparer.Ordinal).ToList();
        var table = relations is [{ Length: > 0 } relation] ? relation : TableNamePlaceholder;
        var prefix = $"insert into {TableQuery.Quote(table)} ("
            + string.Join(", ", columns.Select(column => TableQuery.Quote(string.IsNullOrEmpty(column.Field) ? column.Name : column.Field)))
            + ") values (";

        var text = new StringBuilder();
        foreach (var row in rows)
            text.Append(prefix).AppendJoin(", ", row.Select((value, i) => Literal(value, columns[i].Kind))).Append(");").Append(LineEnd);
        return text.ToString();
    }

    // A value as plain text, in full.
    public static string Text(object? value) => value switch
    {
        null => string.Empty,
        byte[] bytes => "0x" + Convert.ToHexString(bytes),
        _ => ValueFormatter.Format(value),
    };

    private static string Delimited(IReadOnlyList<ResultColumn> columns, IEnumerable<object?[]> rows, char separator)
    {
        var text = new StringBuilder();
        text.AppendJoin(separator, columns.Select(column => Field(column.Name, separator))).Append(LineEnd);
        foreach (var row in rows)
            text.AppendJoin(separator, row.Select(value => Field(Text(value), separator))).Append(LineEnd);
        return text.ToString();
    }

    // Quotes a field holding the separator, a quote or a line break, doubling its quotes.
    internal static string Field(string text, char separator) =>
        text.AsSpan().IndexOfAny([separator, '"', '\r', '\n']) >= 0
            ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : text;

    internal static string Literal(object? value, ResultColumnKind kind) => value switch
    {
        null => "null",
        bool b => b ? "true" : "false",
        long or decimal or double => ValueFormatter.Format(value),
        DateOnly => $"date '{ValueFormatter.Format(value)}'",
        TimeOnly => $"time '{ValueFormatter.Format(value)}'",
        DateTime => $"timestamp '{ValueFormatter.Format(value)}'",
        byte[] bytes => $"x'{Convert.ToHexString(bytes)}'",
        // DECIMAL values too wide for System.Decimal arrive as text holding the number.
        string s when kind == ResultColumnKind.Decimal => s,
        _ => "'" + Text(value).Replace("'", "''", StringComparison.Ordinal) + "'",
    };
}
