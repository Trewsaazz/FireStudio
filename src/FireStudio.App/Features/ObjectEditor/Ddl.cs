using System.Text.RegularExpressions;
using FireStudio.App.Features.TableData;

namespace FireStudio.App.Features.ObjectEditor;

// Pieces of DDL text that the object editors build their statements from.
public static partial class Ddl
{
    // An identifier exactly as stored, quoted so mixed case and reserved words survive.
    public static string Quote(string identifier) => TableQuery.Quote(identifier);

    // A string literal: 'it''s'.
    public static string Literal(string text) => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

    // The name Firebird would store for what the user typed: a plain identifier (letters, digits,
    // _ and $, starting with a letter) is upper-cased, as it would be unquoted; a "quoted" one keeps
    // its case and loses the quotes; anything else is kept as typed (and quoted when written).
    public static string StoredName(string typed)
    {
        var name = typed.Trim();
        if (name.Length >= 2 && name[0] == '"' && name[^1] == '"')
            return name[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal);
        return PlainIdentifier().IsMatch(name) ? name.ToUpperInvariant() : name;
    }

    // The inverse of StoredName: how to type a stored name so it stays the same. Plain upper-case
    // names as they are; anything else (mixed case, spaces, reserved-looking text) in quotes.
    public static string TypedName(string stored) =>
        StoredUpperIdentifier().IsMatch(stored) ? stored : Quote(stored);

    // Splits "A, \"B, c\", D" into its names, leaving commas inside quotes alone; empty parts are
    // dropped. Each part is returned as typed (see StoredName).
    public static IReadOnlyList<string> SplitNames(string typed)
    {
        var names = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var c in typed)
        {
            if (c == '"')
                quoted = !quoted;
            if (c == ',' && !quoted)
            {
                Add();
                continue;
            }
            current.Append(c);
        }
        Add();
        return names;

        void Add()
        {
            if (current.ToString().Trim() is { Length: > 0 } name)
                names.Add(name);
            current.Clear();
        }
    }

    // COMMENT ON for an object's description; an empty description removes it.
    public static string Comment(string objectKind, string name, string description) =>
        $"comment on {objectKind} {Quote(name)} is {DescriptionValue(description)}";

    // COMMENT ON COLUMN for a column's description; an empty description removes it.
    public static string ColumnComment(string table, string column, string description) =>
        $"comment on column {Quote(table)}.{Quote(column)} is {DescriptionValue(description)}";

    private static string DescriptionValue(string description) =>
        string.IsNullOrWhiteSpace(description) ? "null" : Literal(description);

    // The statements as one script, each ending with ";", for the preview.
    public static string Script(IEnumerable<string> statements) =>
        string.Join(Environment.NewLine + Environment.NewLine, statements.Select(statement => statement + ";"));

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_$]*$")]
    private static partial Regex PlainIdentifier();

    [GeneratedRegex("^[A-Z][A-Z0-9_$]*$")]
    private static partial Regex StoredUpperIdentifier();
}
