using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Features.Debugger.Psql;

// What the debugger needs to know about the expressions and SQL text the parser leaves as spans.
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
            if (token.Start < within.Start || token.End > within.End || token.Kind != SqlTokenKind.Function || !IsOp(text, tokens, i + 1, '('))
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
