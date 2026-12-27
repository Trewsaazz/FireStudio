using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Features.Debugger.Instrumentation;

public enum SideEffectKind
{
    // GEN_ID with a step other than 0, or NEXT VALUE FOR: sequences are not transactional, so a rollback keeps them.
    Generator,

    // IN AUTONOMOUS TRANSACTION: its own commit survives the rollback. Contained by default.
    AutonomousTransaction,

    // EXECUTE STATEMENT ... ON EXTERNAL [DATA SOURCE]: runs in another database.
    ExecuteStatementExternal,

    // EXECUTE STATEMENT ... WITH AUTONOMOUS TRANSACTION.
    ExecuteStatementAutonomous,

    // EXECUTE STATEMENT with a literal that starts a DDL statement.
    ExecuteStatementDdl,

    // POST_EVENT: delivered only on commit, so a debug run never delivers it.
    PostEvent,

    // Active database triggers (CONNECT, TRANSACTION START, TRANSACTION ROLLBACK) that fire on the debug attachment.
    DatabaseTrigger,

    // Active DML trigger on a table written by the routine.
    TableTrigger,

    // External/UDR/legacy UDF routine called by the routine.
    ExternalRoutine,

    ExecuteStatementDynamic,
    IdentityInsert,
}

public sealed record SideEffect(SideEffectKind Kind, TextSpan Span, string Detail);

// Finds what a routine does that a rollback cannot undo or that runs outside the debug transaction (plan
// section 9, item 3). It reads the routine's tokens, sub-routines included. What needs the database (external
// routines and UDFs the code calls, triggers on tables it writes) is decided later, with the schema at hand.
public static class SideEffectScanner
{
    private static readonly string[] DdlWords = ["CREATE", "ALTER", "DROP", "RECREATE", "GRANT", "REVOKE", "COMMENT"];

    public static IReadOnlyList<SideEffect> Scan(PsqlRoutine routine)
    {
        var source = routine.Source;
        var text = source.Text;
        var tokens = source.CodeTokens;
        var found = new List<SideEffect>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Start < routine.Span.Start || token.End > routine.Span.End || !IsWord(token))
                continue;

            switch (SqlLexer.Word(text, token))
            {
                case "GEN_ID" when IsOp(text, tokens, i + 1, '('):
                {
                    var close = Close(text, tokens, i + 1);
                    var arguments = Split(text, tokens, i + 2, close);
                    if (arguments.Count == 2 && IsZero(text, tokens, arguments[1]))
                        break; // GEN_ID(g, 0) only reads the current value.
                    found.Add(new SideEffect(SideEffectKind.Generator, Between(tokens, i, close), Text(text, tokens, arguments.Count > 0 ? arguments[0] : (i + 2, i + 2))));
                    break;
                }
                case "NEXT" when IsWordAt(text, tokens, i + 1, "VALUE") && IsWordAt(text, tokens, i + 2, "FOR") && i + 3 < tokens.Count:
                    found.Add(new SideEffect(SideEffectKind.Generator, Between(tokens, i, i + 3), Normalize(text, tokens[i + 3])));
                    break;
                case "IN" when IsWordAt(text, tokens, i + 1, "AUTONOMOUS") && IsWordAt(text, tokens, i + 2, "TRANSACTION"):
                    found.Add(new SideEffect(SideEffectKind.AutonomousTransaction, Between(tokens, i, i + 2), string.Empty));
                    break;
                case "POST_EVENT":
                    found.Add(new SideEffect(SideEffectKind.PostEvent, Between(tokens, i, i), string.Empty));
                    break;
                case "EXECUTE" when IsWordAt(text, tokens, i + 1, "STATEMENT"):
                    ScanExecuteStatement(source, i, found);
                    break;
            }
        }
        return found;
    }

    // Table names written by INSERT, UPDATE, DELETE, MERGE or UPDATE OR INSERT statements inside the routine.
    public static IReadOnlyList<string> FindWrittenTables(PsqlRoutine routine, ISet<string>? insertTargets = null)
    {
        var tables = new HashSet<string>(StringComparer.Ordinal);
        var source = routine.Source;
        var text = source.Text;
        var tokens = source.CodeTokens;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Start < routine.Span.Start || token.End > routine.Span.End || !IsWord(token))
                continue;

            int nameIdx = -1;
            var verb = SqlLexer.Word(text, token);
            switch (verb)
            {
                case "INSERT" when IsWordAt(text, tokens, i + 1, "INTO"):
                    nameIdx = i + 2;
                    break;
                case "UPDATE" when IsWordAt(text, tokens, i + 1, "OR") && IsWordAt(text, tokens, i + 2, "INSERT") && IsWordAt(text, tokens, i + 3, "INTO"):
                    nameIdx = i + 4;
                    break;
                case "UPDATE":
                    nameIdx = i + 1;
                    break;
                case "DELETE" when IsWordAt(text, tokens, i + 1, "FROM"):
                    nameIdx = i + 2;
                    break;
                case "MERGE" when IsWordAt(text, tokens, i + 1, "INTO"):
                    nameIdx = i + 2;
                    break;
            }
            if (nameIdx >= 0 && nameIdx < tokens.Count && (IsWord(tokens[nameIdx]) || tokens[nameIdx].Kind == SqlTokenKind.QuotedIdentifier))
            {
                var name = Normalize(text, tokens[nameIdx]);
                tables.Add(name);
                // UPDATE OR INSERT also has an INSERT INTO token pair.
                if (verb is "INSERT" or "MERGE")
                    insertTargets?.Add(name);
            }
        }
        return [.. tables];
    }

    private static void ScanExecuteStatement(PsqlSource source, int start, List<SideEffect> found)
    {
        var text = source.Text;
        var tokens = source.CodeTokens;
        var depth = 0;
        var end = start;
        for (var i = start + 2; i < tokens.Count; i++)
        {
            end = i;
            if (IsOp(text, tokens, i, '('))
                depth++;
            else if (IsOp(text, tokens, i, ')'))
                depth--;
            else if (depth == 0 && (IsOp(text, tokens, i, ';') || IsWordAt(text, tokens, i, "DO") || IsWordAt(text, tokens, i, "END")))
            {
                end = i - 1;
                break;
            }
        }

        var span = Between(tokens, start, end);
        var first = start + 2;
        // A parenthesized literal can be followed by a separate parameter list.
        while (first <= end && IsOp(text, tokens, first, '('))
            first++;
        var next = first + 1;
        while (next <= end && IsOp(text, tokens, next, ')'))
            next++;
        if (first > end || tokens[first].Kind != SqlTokenKind.String || IsOp(text, tokens, next, '|'))
            found.Add(new SideEffect(SideEffectKind.ExecuteStatementDynamic, span, string.Empty));

        for (var i = start + 2; i <= end; i++)
        {
            if (IsWordAt(text, tokens, i, "ON") && IsWordAt(text, tokens, i + 1, "EXTERNAL"))
                found.Add(new SideEffect(SideEffectKind.ExecuteStatementExternal, span, string.Empty));
            else if (IsWordAt(text, tokens, i, "WITH") && IsWordAt(text, tokens, i + 1, "AUTONOMOUS"))
                found.Add(new SideEffect(SideEffectKind.ExecuteStatementAutonomous, span, string.Empty));
            else if (tokens[i].Kind == SqlTokenKind.String && LiteralStartsDdl(text, tokens[i]))
                found.Add(new SideEffect(SideEffectKind.ExecuteStatementDdl, span, text.Substring(tokens[i].Start, tokens[i].Length)));
        }
    }

    private static bool LiteralStartsDdl(string text, SqlToken token)
    {
        var literal = text.Substring(token.Start, token.Length).TrimStart('\'', 'q', 'Q', '{', '[', '(', '<').TrimStart();
        return DdlWords.Any(word => literal.StartsWith(word, StringComparison.OrdinalIgnoreCase)
            && (literal.Length == word.Length || !char.IsLetterOrDigit(literal[word.Length])));
    }

    private static bool IsWord(SqlToken token) =>
        token.Kind is SqlTokenKind.Identifier or SqlTokenKind.Keyword or SqlTokenKind.Type or SqlTokenKind.BuiltIn or SqlTokenKind.Function;

    private static bool IsWordAt(string text, IReadOnlyList<SqlToken> tokens, int i, string word) =>
        i >= 0 && i < tokens.Count && IsWord(tokens[i]) && SqlLexer.Word(text, tokens[i]) == word;

    private static bool IsOp(string text, IReadOnlyList<SqlToken> tokens, int i, char c) =>
        i >= 0 && i < tokens.Count && tokens[i].Kind == SqlTokenKind.Operator && text[tokens[i].Start] == c;

    private static int Close(string text, IReadOnlyList<SqlToken> tokens, int open)
    {
        var depth = 0;
        for (var i = open; i < tokens.Count; i++)
        {
            if (IsOp(text, tokens, i, '('))
                depth++;
            else if (IsOp(text, tokens, i, ')') && --depth == 0)
                return i;
        }
        return tokens.Count - 1;
    }

    // [from, to) as token ranges cut at depth-0 commas.
    private static List<(int From, int To)> Split(string text, IReadOnlyList<SqlToken> tokens, int from, int to)
    {
        var parts = new List<(int, int)>();
        var depth = 0;
        var start = from;
        for (var i = from; i < to; i++)
        {
            if (IsOp(text, tokens, i, '('))
                depth++;
            else if (IsOp(text, tokens, i, ')'))
                depth--;
            else if (depth == 0 && IsOp(text, tokens, i, ','))
            {
                parts.Add((start, i));
                start = i + 1;
            }
        }
        if (to > start)
            parts.Add((start, to));
        return parts;
    }

    private static bool IsZero(string text, IReadOnlyList<SqlToken> tokens, (int From, int To) part) =>
        part.To - part.From == 1 && tokens[part.From].Kind == SqlTokenKind.Number && text.Substring(tokens[part.From].Start, tokens[part.From].Length) == "0";

    private static TextSpan Between(IReadOnlyList<SqlToken> tokens, int first, int last) =>
        new(tokens[first].Start, tokens[Math.Min(last, tokens.Count - 1)].End);

    private static string Text(string text, IReadOnlyList<SqlToken> tokens, (int From, int To) part) =>
        part.To > part.From ? text[tokens[part.From].Start..tokens[part.To - 1].End].Trim('\'') : string.Empty;

    private static string Normalize(string text, SqlToken token) => PsqlExpressions.Normalize(text, token);
}
