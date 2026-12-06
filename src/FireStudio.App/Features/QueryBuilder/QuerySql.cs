using System.Text;
using System.Text.RegularExpressions;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Features.QueryBuilder;

// Writes the SELECT a query model stands for.
public static partial class QuerySql
{
    // Words a criterion can start with that already make it a condition ("like 'A%'", "is null").
    private static readonly HashSet<string> ConditionWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "LIKE", "NOT", "IN", "IS", "BETWEEN", "STARTING", "CONTAINING", "SIMILAR",
    };

    // The statement laid out by the SQL formatter, keywords in the given case; empty with no tables.
    public static string Build(QueryModel model, KeywordCase keywordCase)
    {
        var text = Text(model);
        return text.Length > 0 && SqlFormatter.TryFormat(text, keywordCase, out var formatted) ? formatted : text;
    }

    // The statement on one line, keywords in upper case; empty with no tables.
    public static string Text(QueryModel model)
    {
        if (model.Tables.Count == 0)
            return "";

        var sql = new StringBuilder("SELECT ");
        if (model.First > 0)
            sql.Append("FIRST ").Append(model.First).Append(' ');
        if (model.Distinct)
            sql.Append("DISTINCT ");

        var shown = model.Columns.Where(c => c.Shown).ToList();
        sql.Append(shown.Count == 0 ? "*" : string.Join(", ", shown.Select(Output)));
        sql.Append(" FROM ").Append(From(model));

        var filtered = model.Columns.Where(c => !string.IsNullOrWhiteSpace(c.Criteria)).ToList();
        AppendConditions(sql, " WHERE ", filtered.Where(c => c.Aggregate == QueryAggregate.None));

        if (shown.Any(c => c.Aggregate != QueryAggregate.None))
        {
            var groups = shown.Where(c => c.Aggregate == QueryAggregate.None).Select(c => c.Column.Reference).Distinct().ToList();
            if (groups.Count > 0)
                sql.Append(" GROUP BY ").Append(string.Join(", ", groups));
        }
        AppendConditions(sql, " HAVING ", filtered.Where(c => c.Aggregate != QueryAggregate.None));

        var sorted = model.Columns.Where(c => c.Sort != QuerySort.None).ToList();
        if (sorted.Count > 0)
            sql.Append(" ORDER BY ").Append(string.Join(", ",
                sorted.Select(c => Expression(c) + (c.Sort == QuerySort.Descending ? " DESC" : ""))));

        return sql.ToString();
    }

    // FROM's tables in canvas order, each joined to those before it: the first table, then each time
    // the first table joined to one already written, with every join to those in its ON. A table
    // joined to none of them comes in with CROSS JOIN.
    private static string From(QueryModel model)
    {
        var tables = model.Tables;
        var written = new List<QueryTable> { tables[0] };
        var from = new StringBuilder(tables[0].Reference);

        bool Connects(QueryJoin join, QueryTable table) =>
            (join.Left.Table == table && written.Contains(join.Right.Table))
            || (join.Right.Table == table && written.Contains(join.Left.Table));

        while (written.Count < tables.Count)
        {
            var next = tables.FirstOrDefault(t => !written.Contains(t) && model.Joins.Any(j => Connects(j, t)));
            if (next is null)
            {
                next = tables.First(t => !written.Contains(t));
                from.Append(" CROSS JOIN ").Append(next.Reference);
                written.Add(next);
                continue;
            }

            var joins = model.Joins.Where(j => Connects(j, next)).ToList();

            // A left join keeps the left column's table: written first, it stays LEFT; written
            // second, the same join reads as RIGHT.
            var kind = joins[0].Kind;
            if (joins[0].Left.Table == next)
                kind = kind switch
                {
                    QueryJoinKind.Left => QueryJoinKind.Right,
                    QueryJoinKind.Right => QueryJoinKind.Left,
                    _ => kind,
                };

            from.Append(kind switch
            {
                QueryJoinKind.Left => " LEFT JOIN ",
                QueryJoinKind.Right => " RIGHT JOIN ",
                QueryJoinKind.Full => " FULL JOIN ",
                _ => " JOIN ",
            });
            from.Append(next.Reference).Append(" ON ")
                .Append(string.Join(" AND ", joins.Select(j => j.Left.Reference + " = " + j.Right.Reference)));
            written.Add(next);
        }
        return from.ToString();
    }

    private static string Expression(QueryOutputColumn column) => column.Aggregate switch
    {
        QueryAggregate.None => column.Column.Reference,
        var aggregate => aggregate.ToString().ToUpperInvariant() + "(" + column.Column.Reference + ")",
    };

    private static string Output(QueryOutputColumn column) =>
        string.IsNullOrWhiteSpace(column.OutputName)
            ? Expression(column)
            : Expression(column) + " AS " + SqlCompletion.NameText(Ddl.StoredName(column.OutputName));

    private static void AppendConditions(StringBuilder sql, string keyword, IEnumerable<QueryOutputColumn> columns)
    {
        var conditions = columns.Select(c => Condition(Expression(c), c.Criteria)).ToList();
        if (conditions.Count == 0)
            return;
        if (conditions.Count > 1)
            conditions = [.. conditions.Select(c => OrWord().IsMatch(c) ? "(" + c + ")" : c)];
        sql.Append(keyword).Append(string.Join(" AND ", conditions));
    }

    // "> 10" and "like 'A%'" go after the expression as they are; "null" means IS NULL, and any
    // other value is compared with =.
    public static string Condition(string expression, string criteria)
    {
        var text = criteria.Trim();
        if (text.Equals("NULL", StringComparison.OrdinalIgnoreCase))
            return expression + " IS NULL";
        var word = new string([.. text.TakeWhile(char.IsAsciiLetter)]);
        var isCondition = "=<>!~^".Contains(text[0]) || (word.Length > 0 && ConditionWords.Contains(word));
        return expression + (isCondition ? " " : " = ") + text;
    }

    [GeneratedRegex(@"\bOR\b", RegexOptions.IgnoreCase)]
    private static partial Regex OrWord();
}
