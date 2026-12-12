using System.Text.RegularExpressions;

namespace FireStudio.App.Features.SqlEditor;

// One statement of a script: Text runs from its first token to its last (leading comments and the
// terminator left out); Stop is where it ends, terminator included.
public sealed record SqlStatement(int Start, string Text, int Stop)
{
    public int End => Start + Text.Length;
}

// Where "Run from Caret" begins in an editor's text, with the SET TERM terminator active there.
public sealed record CaretScriptStart(int Offset, int Line, int Column, string Terminator);

// Splits a script into the statements Firebird runs one at a time, as isql does: they end at ";"
// outside strings, comments and quoted names. A routine (CREATE PROCEDURE, FUNCTION, TRIGGER or
// PACKAGE, and EXECUTE BLOCK) ends after its body, so the ";" inside it does not split it; SET TERM
// changes the terminator, as scripts written for isql do, and is not itself a statement.
public static partial class SqlScript
{
    private const string DefaultTerminator = ";";

    public static IReadOnlyList<SqlStatement> Split(string text, int offset = 0) =>
        Split(text, SqlLexer.Tokenize(text), offset);

    // offset is added to every position, for a script that is part of a larger text (a selection).
    public static IReadOnlyList<SqlStatement> Split(string text, IReadOnlyList<SqlToken> tokens, int offset = 0) =>
        SplitCore(text, tokens, offset, DefaultTerminator, final: true, terminators: null, out _, out _);

    // Splits the start of a script read a chunk at a time (see ScriptReader): `text` is the unread
    // rest, which may end in the middle of a statement or even a token. Starts with `terminator` and
    // follows SET TERM. Gives the statements whose end is certain: when `final` is false, only those
    // ended by a terminator found a few characters before the end of `text` (the lexer looks ahead,
    // so tokens right at the end may still change when more text arrives); when it is true, `text` is
    // the whole rest, and a last statement without a terminator counts too. `terminators` receives,
    // for each statement returned, the terminator it was read with. `consumed` is where the next call
    // should start (just past the last terminator, or SET TERM, taken; the end of `text` when
    // `final`), and `terminatorAfter` the terminator in force there. Statements are placed in `text`.
    public static IReadOnlyList<SqlStatement> SplitChunk(
        string text, string terminator, bool final, List<string> terminators, out int consumed, out string terminatorAfter) =>
        SplitCore(text, SqlLexer.Tokenize(text), 0, terminator, final, terminators, out consumed, out terminatorAfter);

    // Explain Plan needs to recognize SET TERM itself and respect the terminator at a selection.
    internal static IReadOnlyList<SqlStatement> SplitForPlan(string text, int start, int length)
    {
        var terminator = DefaultTerminator;
        if (start > 0)
        {
            var prefix = text[..start];
            SplitCore(prefix, SqlLexer.Tokenize(prefix), 0, terminator, final: true,
                terminators: null, out _, out terminator);
        }

        var selection = text.Substring(start, length);
        return SplitCore(selection, SqlLexer.Tokenize(selection), start, terminator, final: true,
            terminators: null, out _, out _, includeSetTerm: true);
    }

    private static List<SqlStatement> SplitCore(
        string text, IReadOnlyList<SqlToken> tokens, int offset, string startTerminator, bool final,
        List<string>? terminators, out int consumed, out string terminatorAfter, bool includeSetTerm = false)
    {
        var statements = new List<SqlStatement>();
        var terminator = startTerminator;
        var state = new StatementState();
        var first = -1; // Index of the statement's first token.
        var end = 0;    // End of its last token so far.
        var taken = 0;  // Just past the last terminator (or SET TERM) taken.

        void Finish(int stop)
        {
            if (first < 0)
                return;
            var start = tokens[first].Start;
            var statement = text[start..end];
            var setTerm = SetTermPattern().Match(statement);
            if (includeSetTerm || !setTerm.Success)
            {
                statements.Add(new SqlStatement(start + offset, statement, stop + offset));
                terminators?.Add(terminator);
            }
            if (setTerm.Success)
                terminator = setTerm.Groups[1].Value;
            first = -1;
            state = new StatementState();
        }

        for (var t = 0; t < tokens.Count; t++)
        {
            var token = tokens[t];
            // Not the whole rest of the script: a token that close to the end of the text may be cut
            // short, or be read differently once the next characters are known.
            if (!final && token.End + Math.Max(LookAhead, terminator.Length + 2) > text.Length)
                break;
            if (token.Kind == SqlTokenKind.Comment)
                continue;

            if (token.Kind == SqlTokenKind.Operator
                && string.CompareOrdinal(text, token.Start, terminator, 0, terminator.Length) == 0
                && (terminator != DefaultTerminator || state.CanEnd))
            {
                var stop = token.Start + terminator.Length;
                Finish(stop);
                taken = stop;
                // A terminator of several characters ("!!") spans several tokens.
                while (t + 1 < tokens.Count && tokens[t + 1].Start < stop)
                    t++;
                continue;
            }

            if (first < 0)
                first = t;
            end = token.End;
            state.Read(text, token);
        }

        if (final)
        {
            Finish(end);
            taken = text.Length;
        }
        consumed = taken;
        terminatorAfter = terminator;
        return statements;
    }

    // How many characters past a token's end the lexer may look to decide where it ends (an exponent
    // such as 2e+5, a q'{...}' string's opening), with a little to spare.
    private const int LookAhead = 4;

    // The statement to run for a caret at offset: the one it is in (or right after), else the
    // closest one before it, else the first one after it. Null when there is none.
    public static SqlStatement? StatementAt(IReadOnlyList<SqlStatement> statements, int offset)
    {
        SqlStatement? before = null;
        foreach (var statement in statements)
        {
            if (statement.Start <= offset && offset <= statement.Stop)
                return statement;
            if (statement.Stop < offset)
                before = statement;
            else
                return before ?? statement;
        }
        return before;
    }

    // Where a "Run from Caret" script starts: the statement containing caret (up to its last token),
    // or the first statement after caret, with the terminator in force there (SET TERM respected).
    // Null when there is no statement at or after caret.
    public static CaretScriptStart? FindStartFromCaret(string text, int caret)
    {
        var terminators = new List<string>();
        var statements = SplitChunk(text, DefaultTerminator, final: true, terminators, out _, out _);
        if (statements.Count == 0)
            return null;

        var clamped = Math.Clamp(caret, 0, text.Length);
        var index = -1;
        for (var i = 0; i < statements.Count; i++)
        {
            if (clamped <= statements[i].End)
            {
                index = i;
                break;
            }
        }
        if (index < 0)
            return null;

        var start = statements[index].Start;
        var (line, column) = LineColumnAt(text, start);
        return new CaretScriptStart(start, line, column, terminators[index]);
    }

    private static (int Line, int Column) LineColumnAt(string text, int offset)
    {
        var line = 1;
        var column = 1;
        for (var i = 0; i < offset && i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                column = 1;
            }
            else if (text[i] != '\r')
            {
                column++;
            }
        }
        return (line, column);
    }

    // Where Firebird's "line 2, column 5" (counted from 1, within the statement) is in the statement's
    // text. Firebird counts columns in UTF-8 bytes, so a line with accents or emoji before the
    // position is walked character by character. A column past the end of its line stops there.
    public static int OffsetOf(string statement, int line, int column)
    {
        var lineStart = 0;
        for (var l = 1; l < line; l++)
        {
            var next = statement.IndexOf('\n', lineStart);
            if (next < 0)
                break;
            lineStart = next + 1;
        }

        var i = lineStart;
        for (var bytes = 0; i < statement.Length && bytes < column - 1 && statement[i] != '\n';)
        {
            if (char.IsHighSurrogate(statement[i]) && i + 1 < statement.Length && char.IsLowSurrogate(statement[i + 1]))
            {
                bytes += 4;
                i += 2;
            }
            else
            {
                bytes += statement[i] < 0x80 ? 1 : statement[i] < 0x800 ? 2 : 3;
                i++;
            }
        }
        return i;
    }

    // The position named by a Firebird error message ("... - line 1, column 8"), if any.
    public static (int Line, int Column)? ErrorPosition(string message) =>
        ErrorPositionPattern().Match(message) is { Success: true } match
            ? (int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value))
            : null;

    [GeneratedRegex(@"^SET\s+TERM\s+(\S+)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex SetTermPattern();

    [GeneratedRegex(@"line (\d+), column (\d+)")]
    private static partial Regex ErrorPositionPattern();

    // Whether a statement starting with these (upper-case) words has a PSQL body: EXECUTE BLOCK,
    // CREATE [OR ALTER] / ALTER / RECREATE PROCEDURE, FUNCTION, TRIGGER or PACKAGE.
    internal static bool IsRoutine(IReadOnlyList<string> words)
    {
        if (words is ["EXECUTE", "BLOCK", ..])
            return true;

        var i = 0;
        if (i < words.Count && words[i] is "CREATE" or "ALTER" or "RECREATE")
            i++;
        else
            return false;
        if (i + 1 < words.Count && words[i] == "OR" && words[i + 1] == "ALTER")
            i += 2;
        return i < words.Count && words[i] is "PROCEDURE" or "FUNCTION" or "TRIGGER" or "PACKAGE";
    }

    // What the statement read so far says about where it can end.
    private sealed class StatementState
    {
        private readonly List<string> _leadingWords = [];
        private bool _routine;
        private bool _sawAs;   // The routine's AS: declarations and the body follow.
        private bool _sawBody; // Its BEGIN.
        private int _blocks;   // Open BEGIN and CASE, each closed by an END.
        private int _parentheses;

        // A routine can end before its AS (an EXTERNAL one, ALTER TRIGGER ... INACTIVE) or after
        // its body; any other statement wherever it is not inside BEGIN ... END or CASE ... END.
        public bool CanEnd => _blocks == 0 && (!_routine || !_sawAs || _sawBody);

        public void Read(string text, SqlToken token)
        {
            if (token.Kind == SqlTokenKind.Operator)
            {
                if (text[token.Start] == '(')
                    _parentheses++;
                else if (text[token.Start] == ')' && _parentheses > 0)
                    _parentheses--;
                return;
            }

            if (token.Kind is SqlTokenKind.String or SqlTokenKind.Number or SqlTokenKind.QuotedIdentifier or SqlTokenKind.Parameter)
                return;

            var word = SqlLexer.Word(text, token);
            if (_leadingWords.Count < 4)
            {
                _leadingWords.Add(word);
                _routine = _routine || IsRoutine(_leadingWords);
            }

            switch (word)
            {
                case "AS" when _routine && !_sawAs && _parentheses == 0 && _blocks == 0:
                    _sawAs = true;
                    break;
                case "BEGIN":
                    _blocks++;
                    _sawBody = _sawBody || _sawAs;
                    break;
                case "CASE":
                    _blocks++;
                    break;
                case "END" when _blocks > 0:
                    _blocks--;
                    break;
            }
        }
    }
}
