using System.Globalization;
using System.Text;
using FireStudio.App.Features.Scripts;

namespace FireStudio.App.Features.SqlEditor;

public enum SqlSafetyWarningKind
{
    None,
    UnguardedDml,
    ProductionDrop,
    ProductionUnguardedDml,
}

public sealed record SqlSafetyCheckResult(SqlSafetyWarningKind Kind, string StatementKind);

public sealed record SqlParameterValue(string Value, bool IsNull);

public sealed record SqlParameterInput(
    string Name,
    string InitialValue,
    bool InitialIsNull,
    string Description = "",
    string TypeHint = "");

/// <summary>
/// Inspects SQL statements before execution for unsafe DML/DROP and named (:param) placeholders.
/// </summary>
public static class SqlExecutionGuard
{
    public static SqlSafetyCheckResult CheckSafety(
        IReadOnlyList<SqlStatement> statements,
        bool isProduction,
        bool warnUnsafeDml)
    {
        foreach (var statement in statements)
        {
            var tokens = SqlLexer.Tokenize(statement.Text);
            var first = FirstSignificantTokenIndex(tokens);
            if (first < 0 || tokens[first].Kind != SqlTokenKind.Keyword)
                continue;

            var keyword = SqlLexer.Word(statement.Text, tokens[first]);
            if (keyword == "DROP")
            {
                var next = NextSignificantTokenIndex(tokens, first + 1);
                if (next >= 0 && tokens[next].Kind == SqlTokenKind.Keyword && SqlLexer.Word(statement.Text, tokens[next]) == "DATABASE")
                    continue;
                if (isProduction)
                    return new SqlSafetyCheckResult(SqlSafetyWarningKind.ProductionDrop, "DROP");
                continue;
            }

            if (keyword is "UPDATE" or "DELETE" && !HasTopLevelWhere(statement.Text, tokens, first + 1))
            {
                if (isProduction)
                    return new SqlSafetyCheckResult(SqlSafetyWarningKind.ProductionUnguardedDml, keyword);
                if (warnUnsafeDml)
                    return new SqlSafetyCheckResult(SqlSafetyWarningKind.UnguardedDml, keyword);
            }
        }

        return new SqlSafetyCheckResult(SqlSafetyWarningKind.None, string.Empty);
    }

    public static IReadOnlyList<string> ExtractNamedParameters(IReadOnlyList<SqlStatement> statements)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var statement in statements)
        {
            var tokens = SqlLexer.Tokenize(statement.Text);
            if (!SupportsNamedParameters(statement.Text, tokens))
                continue;

            foreach (var token in tokens)
            {
                if (token.Kind != SqlTokenKind.Parameter || token.Length <= 1 || statement.Text[token.Start] != ':')
                    continue;

                var name = statement.Text[(token.Start + 1)..token.End];
                if (name.Length > 0 && seen.Add(name))
                    names.Add(name);
            }
        }

        return names;
    }

    public static string ApplyParameters(string statementText, IReadOnlyDictionary<string, SqlParameterValue> values)
    {
        var tokens = SqlLexer.Tokenize(statementText);
        if (!SupportsNamedParameters(statementText, tokens))
            return statementText;

        var replacements = new List<(int Start, int Length, string Literal)>();
        foreach (var token in tokens)
        {
            if (token.Kind != SqlTokenKind.Parameter || token.Length <= 1 || statementText[token.Start] != ':')
                continue;

            var name = statementText[(token.Start + 1)..token.End];
            if (!values.TryGetValue(name, out var value))
                continue;

            replacements.Add((token.Start, token.Length, FormatLiteral(value)));
        }

        if (replacements.Count == 0)
            return statementText;

        var builder = new StringBuilder(statementText);
        for (var i = replacements.Count - 1; i >= 0; i--)
        {
            var (start, length, literal) = replacements[i];
            builder.Remove(start, length);
            builder.Insert(start, literal);
        }

        return builder.ToString();
    }

    private static bool SupportsNamedParameters(string text, IReadOnlyList<SqlToken> tokens)
    {
        var first = FirstSignificantTokenIndex(tokens);
        if (first < 0 || tokens[first].Kind != SqlTokenKind.Keyword)
            return false;

        var keyword = SqlLexer.Word(text, tokens[first]);
        if (keyword is "SELECT" or "WITH" or "INSERT" or "UPDATE" or "DELETE" or "MERGE")
            return true;

        if (keyword == "EXECUTE")
        {
            var second = NextSignificantTokenIndex(tokens, first + 1);
            return second < 0 || tokens[second].Kind != SqlTokenKind.Keyword || SqlLexer.Word(text, tokens[second]) != "BLOCK";
        }

        return false;
    }

    private static bool HasTopLevelWhere(string text, IReadOnlyList<SqlToken> tokens, int startIndex)
    {
        var depth = 0;
        for (var i = startIndex; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind == SqlTokenKind.Comment)
                continue;

            if (token.Kind == SqlTokenKind.Operator)
            {
                var ch = text[token.Start];
                if (ch == '(')
                    depth++;
                else if (ch == ')' && depth > 0)
                    depth--;
                continue;
            }

            if (depth == 0 && token.Kind == SqlTokenKind.Keyword && SqlLexer.Word(text, token) == "WHERE")
                return true;
        }

        return false;
    }

    private static int FirstSignificantTokenIndex(IReadOnlyList<SqlToken> tokens) =>
        NextSignificantTokenIndex(tokens, 0);

    private static int NextSignificantTokenIndex(IReadOnlyList<SqlToken> tokens, int startIndex)
    {
        for (var i = startIndex; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != SqlTokenKind.Comment)
                return i;
        }

        return -1;
    }

    private static string FormatLiteral(SqlParameterValue input)
    {
        if (input.IsNull)
            return "null";

        var trimmed = input.Value.Trim();
        if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
            || decimal.TryParse(trimmed, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _))
            return trimmed;

        if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
            return "true";
        if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
            return "false";

        if (trimmed.Length >= 2 && trimmed[0] == '\'' && trimmed[^1] == '\'')
            return trimmed;

        return "'" + input.Value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }
}
