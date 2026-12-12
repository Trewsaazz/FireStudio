using System.Globalization;
using System.Text;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Trace;
using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Features.Debugger;

// The expression cannot be evaluated; the message says why, for the user.
public sealed class EvaluationException(string message) : Exception(message);

// Evaluates an expression of the paused run (plan 7.8): each variable of the frame in it becomes a typed literal of its
// value at this step, and `select (<expression>) from rdb$database` runs in the debug transaction, so it sees what the
// routine has written so far. The expression must be one value expression: no comments, no `;`, balanced parentheses and
// quotes, so nothing can close the parenthesis that holds it. A routine it calls runs for real inside the rolled-back
// transaction.
public static class ExpressionEvaluator
{
    // The query for an expression in a frame; valueOf gives the value of a variable of the frame at the step.
    public static string BuildQuery(string expression, FrameTemplate frame, Func<VariableInfo, DebugValue> valueOf) =>
        $"select (\n{InlineVariables(expression, frame, valueOf, out _)}\n) from rdb$database";

    // The query for a Firebird search condition (supports `x > 5`, `a is null`, `exists(select ...)`).
    public static string BuildConditionQuery(string condition, FrameTemplate frame, Func<VariableInfo, DebugValue> valueOf) =>
        $"select case when (\n{InlineVariables(condition, frame, valueOf, out _)}\n) then 1 else 0 end from rdb$database";

    // Inlines every in-scope variable reference in `expression` as a typed literal, validating single-expression safety.
    public static string InlineVariables(string expression, FrameTemplate frame, Func<VariableInfo, DebugValue> valueOf, out bool touchesDatabase)
    {
        touchesDatabase = false;
        if (string.IsNullOrWhiteSpace(expression))
            throw new EvaluationException("Write an expression.");

        var tokens = SqlLexer.Tokenize(expression);
        var text = expression;
        var isTrigger = frame.Target.Kind == Psql.PsqlRoutineKind.Trigger;
        var output = new StringBuilder();
        var at = 0;
        var groups = new Stack<bool>(); // one per open parenthesis: whether it holds a SELECT
        var inSelect = false;

        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var word = text.Substring(token.Start, token.Length);
            switch (token.Kind)
            {
                case SqlTokenKind.Comment:
                    throw new EvaluationException("An expression cannot contain a comment.");
                case SqlTokenKind.String when word.Length < 2 || word[^1] != '\'':
                    throw new EvaluationException("A quote is not closed.");
                case SqlTokenKind.QuotedIdentifier when word.Length < 2 || word[^1] != '"':
                    throw new EvaluationException("A quoted name is not closed.");
                case SqlTokenKind.Operator when word == ";":
                    throw new EvaluationException("An expression is one value: it cannot contain ';'.");
                case SqlTokenKind.Operator when word == "(":
                    var next = i + 1 < tokens.Count ? text.Substring(tokens[i + 1].Start, tokens[i + 1].Length) : string.Empty;
                    var startsSelect = next.Equals("select", StringComparison.OrdinalIgnoreCase) || next.Equals("with", StringComparison.OrdinalIgnoreCase);
                    if (startsSelect)
                        touchesDatabase = true;
                    groups.Push(startsSelect);
                    inSelect = groups.Contains(true);
                    continue;
                case SqlTokenKind.Operator when word == ")":
                    if (groups.Count == 0)
                        throw new EvaluationException("A ')' has no '(' before it.");
                    groups.Pop();
                    inSelect = groups.Contains(true);
                    continue;
            }

            if (token.Kind is not (SqlTokenKind.Identifier or SqlTokenKind.QuotedIdentifier or SqlTokenKind.Keyword or SqlTokenKind.Type
                or SqlTokenKind.BuiltIn or SqlTokenKind.Function or SqlTokenKind.Parameter))
                continue;
            if (i > 0 && IsDot(text, tokens[i - 1]))
                continue;

            var colon = token.Kind == SqlTokenKind.Parameter && word.StartsWith(':');
            if (token.Kind == SqlTokenKind.Parameter && !colon)
                continue; // a ? has no value here
            var name = NameOf(token, word);
            var end = token.End;

            // NEW.col and OLD.col of a trigger are variables named "NEW.COL".
            if (isTrigger && name is "NEW" or "OLD" && i + 2 < tokens.Count && IsDot(text, tokens[i + 1]) && ColumnOf(text, tokens[i + 2]) is { } column)
            {
                name = $"{name}.{column}";
                end = tokens[i + 2].End;
            }
            else if (token.Kind != SqlTokenKind.Parameter && IsCall(text, tokens, i))
            {
                if (token.Kind == SqlTokenKind.Function)
                    touchesDatabase = true;
                continue;
            }

            // Inside a subquery a bare name may be a column: only :name reads the variable there.
            if (inSelect && !colon)
                continue;
            if (frame.Variables.FirstOrDefault(v => v.Name == name) is not { } variable)
                continue;

            output.Append(text, at, token.Start - at).Append(Literal(variable, valueOf(variable)));
            at = end;
            if (end != token.End)
                i += 2;
        }

        if (groups.Count > 0)
            throw new EvaluationException("A '(' is not closed.");
        output.Append(text, at, text.Length - at);
        return output.ToString();
    }

    // The value of the expression at the step the session is paused at, in the frame at depth, as text.
    public static async Task<string> EvaluateAsync(DebugSession session, int depth, string expression, CancellationToken cancellationToken = default)
    {
        var frame = session.Trace.Stack[depth].Template;
        var (value, _) = await EvaluateAsync(session, frame, variable => session.Trace.ValueOf(depth, variable.Index), expression, cancellationToken);
        return value;
    }

    // The value of the expression against an explicit frame and value source (used for Watch and time travel).
    public static async Task<(string Value, bool TouchesDatabase)> EvaluateAsync(
        DebugSession session, FrameTemplate frame, Func<VariableInfo, DebugValue> valueOf, string expression,
        CancellationToken cancellationToken = default)
    {
        var inlined = InlineVariables(expression, frame, valueOf, out var touchesDatabase);
        var sql = $"select (\n{inlined}\n) from rdb$database";
        try
        {
            var result = await session.ControlAsync(sql, cancellationToken);
            var text = result.Rows.Count > 0 && result.Rows[0].Length > 0 ? ValueText(result.Rows[0][0]) ?? "NULL" : "NULL";
            return (text, touchesDatabase);
        }
        catch (FireStudio.Bridge.CoreException ex)
        {
            throw new EvaluationException(ex.Message);
        }
    }

    // Evaluates a breakpoint condition in the paused transaction.
    public static async Task<bool> EvaluateConditionAsync(
        DebugSession session, int depth, string condition, CancellationToken cancellationToken = default)
    {
        var frame = session.Trace.Stack[depth].Template;
        var sql = BuildConditionQuery(condition, frame, variable => session.Trace.ValueOf(depth, variable.Index));
        try
        {
            var result = await session.ControlAsync(sql, cancellationToken);
            return result.Rows.Count > 0 && result.Rows[0].Length > 0 && Convert.ToInt64(result.Rows[0][0] ?? 0L) != 0;
        }
        catch (FireStudio.Bridge.CoreException ex)
        {
            throw new EvaluationException(ex.Message);
        }
    }

    // Formats a logpoint template: `{expr}` evaluates `expr`; `{{` and `}}` emit literal braces.
    public static async Task<string> EvaluateLogMessageAsync(
        DebugSession session, int depth, string template, CancellationToken cancellationToken = default)
    {
        var output = new StringBuilder();
        for (var i = 0; i < template.Length; i++)
        {
            var c = template[i];
            if (c == '{')
            {
                if (i + 1 < template.Length && template[i + 1] == '{')
                {
                    output.Append('{');
                    i++;
                    continue;
                }

                var end = template.IndexOf('}', i + 1);
                if (end < 0)
                {
                    output.Append(template, i, template.Length - i);
                    break;
                }

                var expr = template.Substring(i + 1, end - i - 1).Trim();
                if (expr.Length == 0)
                    output.Append("{}");
                else
                {
                    try
                    {
                        output.Append(await EvaluateAsync(session, depth, expr, cancellationToken));
                    }
                    catch (EvaluationException ex)
                    {
                        output.Append("<error: ").Append(ex.Message).Append('>');
                    }
                }
                i = end;
            }
            else if (c == '}' && i + 1 < template.Length && template[i + 1] == '}')
            {
                output.Append('}');
                i++;
            }
            else
            {
                output.Append(c);
            }
        }
        return output.ToString();
    }

    // Formats a user-entered value (for "Set value...") into a safe SQL literal cast to the variable's declared type.
    public static string BuildTypedLiteral(ResolvedType type, string? text, bool isNull)
    {
        if (isNull)
            return $"cast(null as {type.Display})";
        var raw = text ?? string.Empty;
        switch (type.Kind)
        {
            case CaptureKind.Scalar:
                return $"cast({Quoted(raw)} as {type.Display})";
            case CaptureKind.Double:
                if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
                    throw new EvaluationException($"'{raw}' is not a valid number.");
                return $"cast({Quoted(number.ToString("R", CultureInfo.InvariantCulture))} as {type.Display})";
            case CaptureKind.String or CaptureKind.BlobText:
                return $"cast(_utf8 {Quoted(raw)} as {type.Display})";
            case CaptureKind.Bytes or CaptureKind.BlobBytes:
                var bytesType = type.Kind == CaptureKind.Bytes && !type.Display.Contains("CHARACTER SET", StringComparison.OrdinalIgnoreCase)
                    ? type.Display + " character set octets" : type.Display;
                var hex = raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? raw[2..] : raw;
                try
                {
                    var bytes = hex.Length == 0 ? [] : Convert.FromHexString(hex);
                    return bytes.Length > 0 ? $"cast(x'{Convert.ToHexString(bytes)}' as {bytesType})" : $"cast('' as {bytesType})";
                }
                catch (FormatException)
                {
                    throw new EvaluationException($"'{raw}' is not valid hex bytes.");
                }
            default:
                throw new EvaluationException("Arrays cannot be assigned.");
        }
    }

    // A value as the debugger shows it: invariant, dates in Firebird's form, NULL as null, binary as hex.
    public static string? ValueText(object? value) => value switch
    {
        null => null,
        byte[] bytes => "0x" + Convert.ToHexString(bytes),
        bool b => b ? "TRUE" : "FALSE", // as Firebird writes a boolean
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss.ffff", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm:ss.ffff", CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    // The value as a literal cast to the variable's type, so the expression computes with the type the routine has.
    // A value the trace cut short cannot be inlined.
    private static string Literal(VariableInfo variable, DebugValue value)
    {
        var type = variable.Type.Display;
        if (value.IsNull)
            return $"cast(null as {type})";
        if (value.Truncated)
            throw new EvaluationException($"{variable.Name} is longer than the trace recorded ({value.Length}), so its value cannot be used here.");

        switch (variable.Type.Kind)
        {
            case CaptureKind.Scalar:
                return $"cast({Quoted(value.Text!)} as {type})";
            case CaptureKind.Double:
                if (value.Number is not { } number || !double.IsFinite(number))
                    throw new EvaluationException($"{variable.Name} has a value that cannot be written as a literal.");
                return $"cast({Quoted(number.ToString("R", CultureInfo.InvariantCulture))} as {type})";
            case CaptureKind.String or CaptureKind.BlobText:
                return $"cast(_utf8 {Quoted(value.Text!)} as {type})";
            case CaptureKind.Bytes or CaptureKind.BlobBytes:
                // The type name has no character set, and bytes cast to the connection's one are not text.
                var bytesType = variable.Type.Kind == CaptureKind.Bytes && !type.Contains("CHARACTER SET", StringComparison.OrdinalIgnoreCase)
                    ? type + " character set octets" : type;
                return value.Bytes is { Length: > 0 } bytes ? $"cast(x'{Convert.ToHexString(bytes)}' as {bytesType})" : $"cast('' as {bytesType})";
            default:
                throw new EvaluationException($"{variable.Name} is an array: the debugger does not record arrays.");
        }
    }

    private static string Quoted(string text) => "'" + text.Replace("'", "''") + "'";

    private static bool IsDot(string text, SqlToken token) => token.Kind == SqlTokenKind.Operator && text[token.Start] == '.';

    // A name followed by "(" is a function call (a variable cannot be called).
    private static bool IsCall(string text, List<SqlToken> tokens, int i) =>
        i + 1 < tokens.Count && tokens[i + 1].Kind == SqlTokenKind.Operator && text[tokens[i + 1].Start] == '(';

    // The name as the engine stores it: upper case when unquoted, the text between the quotes when quoted.
    private static string NameOf(SqlToken token, string word)
    {
        if (token.Kind == SqlTokenKind.QuotedIdentifier)
            return word.Trim('"').Replace("\"\"", "\"", StringComparison.Ordinal);
        return word.TrimStart(':').ToUpperInvariant();
    }

    private static string? ColumnOf(string text, SqlToken token)
    {
        var word = text.Substring(token.Start, token.Length);
        return token.Kind switch
        {
            SqlTokenKind.QuotedIdentifier => word.Trim('"').Replace("\"\"", "\"", StringComparison.Ordinal),
            SqlTokenKind.Identifier or SqlTokenKind.Keyword or SqlTokenKind.Type or SqlTokenKind.BuiltIn or SqlTokenKind.Function => word.ToUpperInvariant(),
            _ => null,
        };
    }
}
