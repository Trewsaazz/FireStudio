using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Features.Debugger.Psql;

// What the debugger needs to know about the expressions and SQL text the parser leaves as spans.
// What SelectFromProcedure found: the procedure, its argument texts, the columns selected, and optional package.
public sealed record ProcedureSelect(
    string Procedure, IReadOnlyList<TextSpan> Arguments, IReadOnlyList<(string? Qualifier, string Column)> Items, string? Package = null);

public static class PsqlExpressions
{
    // The calls of user routines (functions, and selectable procedures after FROM) written inside `within`, in
    // order: a name that SqlLexer reads as a function and that is followed by "(", with an optional package
    // qualifier. Built-in functions are not calls. Calls inside the arguments of a call are listed too.
    public static IReadOnlyList<CallSite> FindCalls(PsqlSource source, TextSpan within)
    {
        var tokens = source.CodeTokens;
        var text = source.Text;
        var calls = new List<CallSite>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var isCandidate = token.Kind == SqlTokenKind.Function
                || (token.Kind is SqlTokenKind.Identifier or SqlTokenKind.QuotedIdentifier
                    && !(i > 0 && (Is(text, tokens[i - 1], "INTO") || Is(text, tokens[i - 1], "TABLE")
                        || Is(text, tokens[i - 1], "VIEW") || Is(text, tokens[i - 1], "REFERENCES"))));
            if (token.Start < within.Start || token.End > within.End || !isCandidate || !IsOp(text, tokens, i + 1, '('))
                continue;

            var close = Match(text, tokens, i + 1);
            if (close < 0 || tokens[close].End > within.End)
                continue;

            string? qualifier = null;
            var first = i;
            if (i >= 2 && IsOp(text, tokens, i - 1, '.') && IsNameToken(tokens[i - 2]))
            {
                qualifier = Normalize(text, tokens[i - 2]);
                first = i - 2;
            }

            calls.Add(new CallSite(
                Normalize(text, token), qualifier, new TextSpan(tokens[first].Start, tokens[close].End), new TextSpan(token.Start, token.End), Arguments(text, tokens, i + 2, close)));
        }
        return calls;
    }

    // Whether the expression is exactly one call (`f(x)` or `pkg.f(x)`), so a debugger can step into it.
    public static CallSite? SingleCall(PsqlSource source, TextSpan expression)
    {
        var tokens = source.CodeTokens;
        var first = tokens.Count(t => t.End <= expression.Start);
        var last = tokens.Count(t => t.Start < expression.End) - 1;
        if (last < first)
            return null;
        var spanOfTokens = new TextSpan(tokens[first].Start, tokens[last].End);
        return FindCalls(source, spanOfTokens).FirstOrDefault(call => call.Span == spanOfTokens);
    }


    // `SELECT a, b, t.c, * FROM [pkg.]proc(args) [AS] [alias]` and nothing else: no join, WHERE, ORDER BY, DISTINCT, or expression.
    // Items are the columns asked for (Column "*" for all of them); null when the text is anything else.
    public static ProcedureSelect? SelectFromProcedure(PsqlSource source, TextSpan sql)
    {
        var text = source.Text;
        var t = source.CodeTokens.Where(x => x.Start >= sql.Start && x.End <= sql.End).ToList();
        if (t.Count < 4 || !Is(text, t[0], "SELECT"))
            return null;

        var from = -1;
        var depth = 0;
        for (var i = 1; i < t.Count && from < 0; i++)
        {
            if (IsOp(text, t, i, '('))
                depth++;
            else if (IsOp(text, t, i, ')'))
                depth--;
            else if (depth == 0 && Is(text, t[i], "FROM"))
                from = i;
        }

        if (from < 2)
            return null;

        var items = new List<(string? Qualifier, string Column)>();
        var start = 1;
        for (var i = 1; i <= from; i++)
        {
            if (i < from && !IsOp(text, t, i, ','))
                continue;
            var item = t.GetRange(start, i - start);
            start = i + 1;
            if (item.Count == 1 && (IsOp(text, item, 0, '*') || IsNameToken(item[0])))
                items.Add((null, IsOp(text, item, 0, '*') ? "*" : Normalize(text, item[0])));
            else if (item.Count == 3 && IsNameToken(item[0]) && IsOp(text, item, 1, '.') && (IsOp(text, item, 2, '*') || IsNameToken(item[2])))
                items.Add((Normalize(text, item[0]), IsOp(text, item, 2, '*') ? "*" : Normalize(text, item[2])));
            else
                return null;
        }

        var name = from + 1;
        if (name >= t.Count || !IsNameToken(t[name]) || Is(text, t[name], "SELECT"))
            return null;
        string? package = null;
        string procedure;
        int next;
        if (name + 2 < t.Count && IsOp(text, t, name + 1, '.') && IsNameToken(t[name + 2]))
        {
            package = Normalize(text, t[name]);
            procedure = Normalize(text, t[name + 2]);
            next = name + 3;
        }
        else
        {
            procedure = Normalize(text, t[name]);
            next = name + 1;
        }
        var arguments = new List<TextSpan>();
        if (IsOp(text, t, next, '('))
        {
            var close = Match(text, t, next);
            if (close < 0)
                return null;
            arguments = Arguments(text, t, next + 1, close);
            next = close + 1;
        }

        if (next < t.Count && Is(text, t[next], "AS"))
            next++;
        if (next < t.Count && t[next].Kind is SqlTokenKind.Identifier or SqlTokenKind.QuotedIdentifier)
            next++;
        return next == t.Count ? new ProcedureSelect(procedure, arguments, items, package) : null;
    }

    private static bool Is(string text, SqlToken token, string word) =>
        token.Length == word.Length && string.Compare(text, token.Start, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0;

    internal static string Normalize(string text, SqlToken token)
    {
        var s = text.Substring(token.Start, token.Length);
        if (s.Length >= 2 && s[0] == '"')
            return s[1..^(s[^1] == '"' ? 1 : 0)].Replace("\"\"", "\"");
        return s.ToUpperInvariant();
    }

    private static bool IsNameToken(SqlToken token) =>
        token.Kind is SqlTokenKind.Identifier or SqlTokenKind.QuotedIdentifier or SqlTokenKind.Keyword or SqlTokenKind.Type or SqlTokenKind.BuiltIn or SqlTokenKind.Function;

    private static bool IsOp(string text, IReadOnlyList<SqlToken> tokens, int i, char c) =>
        i >= 0 && i < tokens.Count && tokens[i].Kind == SqlTokenKind.Operator && text[tokens[i].Start] == c;

    private static int Match(string text, IReadOnlyList<SqlToken> tokens, int open)
    {
        var depth = 0;
        for (var i = open; i < tokens.Count; i++)
        {
            if (IsOp(text, tokens, i, '('))
                depth++;
            else if (IsOp(text, tokens, i, ')') && --depth == 0)
                return i;
        }
        return -1;
    }

    // The tokens in [from, to) cut at depth-0 commas, as spans.
    private static List<TextSpan> Arguments(string text, IReadOnlyList<SqlToken> tokens, int from, int to)
    {
        var arguments = new List<TextSpan>();
        if (from >= to)
            return arguments;
        var depth = 0;
        var start = from;
        for (var i = from; i <= to; i++)
        {
            if (i < to && IsOp(text, tokens, i, '('))
                depth++;
            else if (i < to && IsOp(text, tokens, i, ')'))
                depth--;
            else if (i == to || (depth == 0 && IsOp(text, tokens, i, ',')))
            {
                if (i > start)
                    arguments.Add(new TextSpan(tokens[start].Start, tokens[i - 1].End));
                start = i + 1;
            }
        }
        return arguments;
    }
}
