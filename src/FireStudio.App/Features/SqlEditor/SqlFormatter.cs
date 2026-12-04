using System.Text;
using FireStudio.App.Features.Preferences;

namespace FireStudio.App.Features.SqlEditor;

// Lays out Firebird SQL and PSQL (Format, Ctrl+Shift+F): each clause on its own line, one select-list
// column per line, joins and AND / OR indented, BEGIN ... END bodies indented, keywords in the case
// Preferences chose. Strings, quoted names and comments are kept as written, and so is everything
// between statements (blank lines, comments, SET TERM). It never changes what the text means: the
// result must lex to the same tokens and split into the same statements, or TryFormat refuses.
public static class SqlFormatter
{
    private const string IndentUnit = "    ";

    public static bool TryFormat(string sql, KeywordCase keywordCase, out string formatted)
    {
        var tokens = SqlLexer.Tokenize(sql);
        var statements = SqlScript.Split(sql, tokens);
        var newLine = sql.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        var output = new StringBuilder(sql.Length + sql.Length / 4);
        var position = 0;
        var t = 0;
        for (var s = 0; s < statements.Count; s++)
        {
            var statement = statements[s];

            // What comes before it as it is, except that it starts on a line of its own.
            var gap = sql[position..statement.Start];
            output.Append(s > 0 && string.IsNullOrWhiteSpace(gap) && !gap.Contains('\n') ? newLine : gap);

            while (t < tokens.Count && tokens[t].Start < statement.Start)
                t++;
            var first = t;
            while (t < tokens.Count && tokens[t].End <= statement.End)
                t++;
            output.Append(new Layout(sql, tokens, first, t, keywordCase, newLine).Run());

            // Its terminator right after it, unless a comment comes in between.
            var terminator = sql[statement.End..statement.Stop];
            output.Append(terminator.Contains("--", StringComparison.Ordinal) || terminator.Contains("/*", StringComparison.Ordinal)
                ? terminator
                : terminator.Trim());
            position = statement.Stop;
        }
        output.Append(sql[position..]);

        formatted = output.ToString();
        if (SameMeaning(sql, formatted))
            return true;
        formatted = sql;
        return false;
    }

    // Whether two texts are the same SQL: the same tokens (keywords in any case, line comments without
    // their line ending) and the same statements.
    public static bool SameMeaning(string before, string after)
    {
        var a = SqlLexer.Tokenize(before);
        var b = SqlLexer.Tokenize(after);
        if (a.Count != b.Count)
            return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Kind != b[i].Kind)
                return false;
            var comparison = IsCaseFree(a[i].Kind) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!string.Equals(Text(before, a[i]), Text(after, b[i]), comparison))
                return false;
        }
        return SqlScript.Split(before, a).Count == SqlScript.Split(after, b).Count;
    }

    private static bool IsCaseFree(SqlTokenKind kind) => kind is SqlTokenKind.Keyword or SqlTokenKind.Type or SqlTokenKind.BuiltIn;

    private static string Text(string sql, SqlToken token)
    {
        var text = sql.Substring(token.Start, token.Length);
        return token.Kind == SqlTokenKind.Comment && text.StartsWith("--", StringComparison.Ordinal) ? text.TrimEnd() : text;
    }

    private static bool IsWord(SqlTokenKind kind) =>
        kind is SqlTokenKind.Keyword or SqlTokenKind.Identifier or SqlTokenKind.Type or SqlTokenKind.BuiltIn or SqlTokenKind.Function;

    private enum FrameKind
    {
        Root,     // The statement itself.
        Block,    // BEGIN ... END.
        Single,   // The one statement after THEN, ELSE or DO, indented under it.
        Subquery, // ( SELECT ... ).
        Parens,   // Any other parentheses: laid out inline.
        Case,     // CASE ... END: inline.
    }

    // Indent is where the frame's clauses or statements start (in indent units).
    private sealed class Frame(FrameKind kind, int indent)
    {
        public FrameKind Kind { get; } = kind;

        public int Indent { get; } = indent;

        public string? Clause { get; set; }

        public bool AwaitsBetweenAnd { get; set; }

        // Clauses, commas and AND / OR are laid out here; inside other parentheses and CASE they stay inline.
        public bool LaysOut => Kind is FrameKind.Root or FrameKind.Block or FrameKind.Single or FrameKind.Subquery;

        public bool HoldsStatements => Kind is FrameKind.Block or FrameKind.Single;
    }

    // One statement, from its first token to its last (the terminator is not in it).
    private sealed class Layout(string sql, List<SqlToken> tokens, int first, int end, KeywordCase keywordCase, string newLine)
    {
        private readonly StringBuilder _out = new();
        private readonly Stack<Frame> _frames = new();
        private readonly List<string> _leadingWords = [];

        private bool _pendingLine;
        private int _pendingIndent;
        private bool _pendingBlank;
        private int _lineIndent;
        private SqlToken? _previous;     // The last token written that is not a comment.
        private string? _previousWord;   // Its upper-case text, when it is a word.
        private bool _afterComment;
        private bool _statementStart = true; // The next token starts a PSQL statement.
        private string? _statementWord;      // The first word of the PSQL statement being written.
        private bool _routine;
        private bool _sawBody;

        private Frame Top => _frames.Peek();

        public string Run()
        {
            _frames.Push(new Frame(FrameKind.Root, 0));
            for (var i = first; i < end; i++)
            {
                var token = tokens[i];
                if (token.Kind == SqlTokenKind.Comment)
                    WriteComment(i);
                else if (token.Kind == SqlTokenKind.Operator)
                    OnOperator(i, sql[token.Start]);
                else if (token.Kind is SqlTokenKind.Keyword or SqlTokenKind.Identifier)
                    OnWord(i, SqlLexer.Word(sql, token));
                else
                    Write(i);
            }
            return _out.ToString();
        }

        private void OnWord(int i, string word)
        {
            var top = Top;
            var isKeyword = tokens[i].Kind == SqlTokenKind.Keyword;
            switch (word)
            {
                case "BEGIN" when top.Kind is not (FrameKind.Parens or FrameKind.Case):
                    Line(top.Indent);
                    Write(i);
                    if (_routine && top.Kind == FrameKind.Root)
                        _sawBody = true;
                    var block = new Frame(FrameKind.Block, top.Indent + 1);
                    _frames.Push(block);
                    Line(block.Indent);
                    _statementStart = true;
                    return;

                case "END":
                    OnEnd(i);
                    return;

                case "CASE":
                    Write(i);
                    _frames.Push(new Frame(FrameKind.Case, top.Indent));
                    return;
            }

            if (top.LaysOut && isKeyword && OnClauseWord(i, word, top))
                return;

            if (_routine && !_sawBody && top.Kind == FrameKind.Root && word is "RETURNS" or "AS" or "DECLARE")
            {
                // The routine's header: what it returns, AS and each declaration on a line of its own.
                Line(0);
                Write(i);
                if (word == "AS")
                    Line(0);
                return;
            }

            if (top.HoldsStatements)
            {
                switch (word)
                {
                    case "THEN":
                        Write(i);
                        StartBody(i);
                        return;
                    case "DO":
                        if (_statementWord == "FOR")
                            Line(top.Indent);
                        Write(i);
                        StartBody(i);
                        return;
                    case "ELSE":
                        Line(top.Indent);
                        Write(i);
                        if (!NextIsWord(i, "IF"))
                            StartBody(i);
                        return;
                }
            }

            Write(i);
        }

        // SELECT, FROM, WHERE and the rest start lines; returns false for any other word.
        private bool OnClauseWord(int i, string word, Frame top)
        {
            switch (word)
            {
                case "SELECT":
                    if (_previousWord != "FOR")
                        Line(top.Indent);
                    break;
                case "FROM":
                    if (_previousWord is not ("DELETE" or "DISTINCT"))
                        Line(top.Indent);
                    break;
                case "INTO":
                    if (_previousWord is not ("INSERT" or "MERGE"))
                        Line(top.Indent);
                    break;
                case "WHERE" or "HAVING" or "RETURNING" or "PLAN" or "VALUES" or "ROWS":
                    Line(top.Indent);
                    break;
                case "UNION":
                    Line(top.Indent);
                    Write(i);
                    top.Clause = null;
                    return true;
                case "GROUP" or "ORDER" when NextIsWord(i, "BY"):
                    Line(top.Indent);
                    break;
                case "SET" when _statementWord == "UPDATE":
                    Line(top.Indent);
                    break;
                case "LEFT" or "RIGHT" or "FULL" or "INNER" or "CROSS" or "NATURAL" when top.Clause == "FROM":
                    Line(top.Indent + 1);
                    Write(i);
                    return true;
                case "JOIN" when top.Clause == "FROM":
                    if (_previousWord is not ("LEFT" or "RIGHT" or "FULL" or "INNER" or "CROSS" or "NATURAL" or "OUTER"))
                        Line(top.Indent + 1);
                    Write(i);
                    return true;
                case "BETWEEN":
                    top.AwaitsBetweenAnd = true;
                    Write(i);
                    return true;
                case "AND" or "OR":
                    if (word == "AND" && top.AwaitsBetweenAnd)
                        top.AwaitsBetweenAnd = false;
                    else if (top.Clause is "WHERE" or "HAVING")
                        Line(top.Indent + 1);
                    else if (top.Clause == "FROM")
                        Line(top.Indent + 2);
                    Write(i);
                    return true;
                default:
                    return false;
            }

            Write(i);
            top.Clause = word;
            return true;
        }

        private void OnEnd(int i)
        {
            if (Top.Kind == FrameKind.Case)
            {
                _frames.Pop();
                Write(i);
                return;
            }
            if (!_frames.Any(frame => frame.Kind == FrameKind.Block))
            {
                Write(i);
                return;
            }

            Frame block;
            do
                block = _frames.Pop();
            while (block.Kind != FrameKind.Block);
            Line(block.Indent - 1);
            Write(i);

            // A block needs no ";" after it: unless ";" or ELSE follows, the statement it was the body
            // of is over.
            var next = NextSignificant(i);
            if (next < 0 || IsOperator(next, ';') || IsWordAt(next, "ELSE"))
                return;
            while (Top.Kind == FrameKind.Single)
                _frames.Pop();
            Line(Top.Indent);
            _statementStart = true;
        }

        // After THEN, ELSE or DO: a block goes on its own line (BEGIN does that), one statement is indented.
        private void StartBody(int i)
        {
            var next = NextSignificant(i);
            if (next < 0 || IsWordAt(next, "BEGIN"))
                return;
            var single = new Frame(FrameKind.Single, Top.Indent + 1);
            _frames.Push(single);
            Line(single.Indent);
            _statementStart = true;
        }

        private void OnOperator(int i, char c)
        {
            var top = Top;
            switch (c)
            {
                case '(':
                    Write(i);
                    var next = NextSignificant(i);
                    if (next >= 0 && (IsWordAt(next, "SELECT") || IsWordAt(next, "WITH")))
                    {
                        var subquery = new Frame(FrameKind.Subquery, _lineIndent + 1);
                        _frames.Push(subquery);
                        Line(subquery.Indent);
                    }
                    else
                    {
                        _frames.Push(new Frame(FrameKind.Parens, _lineIndent + 1));
                    }
                    return;

                case ')':
                    var open = _frames.FirstOrDefault(frame => frame.Kind is FrameKind.Subquery or FrameKind.Parens or FrameKind.Block);
                    if (open is null || open.Kind == FrameKind.Block)
                    {
                        Write(i);
                        return;
                    }
                    while (_frames.Pop() != open)
                    {
                    }
                    if (open.Kind == FrameKind.Subquery)
                        Line(open.Indent - 1);
                    Write(i);
                    return;

                case ',':
                    Write(i);
                    if (top.LaysOut && top.Clause is "SELECT" or "SET")
                        Line(top.Indent + 1);
                    return;

                case ';':
                    Write(i);
                    if (top.Kind is FrameKind.Parens or FrameKind.Case or FrameKind.Subquery)
                        return;
                    while (Top.Kind == FrameKind.Single)
                        _frames.Pop();
                    Top.Clause = null;
                    Top.AwaitsBetweenAnd = false;
                    Line(Top.Indent);
                    _statementStart = true;
                    // A blank line between statements stays.
                    var following = i + 1 < end ? tokens[i + 1].Start : tokens[i].End;
                    if (CountLines(tokens[i].End, following) >= 2)
                        _pendingBlank = true;
                    return;

                default:
                    Write(i);
                    return;
            }
        }

        // A comment stays on its own line when it was on one, and at the end of the line it ended.
        private void WriteComment(int i)
        {
            var token = tokens[i];
            var before = i > first ? tokens[i - 1].End : token.Start;
            var lineBefore = CountLines(before, token.Start) > 0;
            var text = Text(sql, token);

            if (lineBefore)
            {
                if (!_pendingLine)
                    Line(Top.Indent);
                Append(text, space: false);
            }
            else
            {
                // A trailing comment: before the line break the layout would put here.
                var (pending, indent, blank) = (_pendingLine, _pendingIndent, _pendingBlank);
                _pendingLine = false;
                _pendingBlank = false;
                Append(text, space: _out.Length > 0);
                (_pendingLine, _pendingIndent, _pendingBlank) = (pending, indent, blank);
            }
            _afterComment = true;

            var lineComment = text.StartsWith("--", StringComparison.Ordinal);
            var after = i + 1 < end ? tokens[i + 1].Start : token.End;
            if (!_pendingLine && (lineComment || CountLines(token.End, after) > 0))
                Line(Top.Indent);
        }

        private void Write(int i)
        {
            var token = tokens[i];
            Append(Display(token), SpaceBefore(token));
            _previous = token;
            _afterComment = false;

            var isWord = IsWord(token.Kind);
            var word = isWord ? SqlLexer.Word(sql, token) : null;
            _previousWord = word;
            if (_statementStart)
            {
                _statementWord = word;
                _statementStart = false;
            }
            if (word is not null && _leadingWords.Count < 4)
            {
                _leadingWords.Add(word);
                _routine = _routine || SqlScript.IsRoutine(_leadingWords);
            }
        }

        private void Append(string text, bool space)
        {
            if (_pendingLine && _out.Length > 0)
            {
                while (_out.Length > 0 && _out[^1] is ' ' or '\t')
                    _out.Length--;
                _out.Append(newLine);
                if (_pendingBlank)
                    _out.Append(newLine);
                for (var n = 0; n < _pendingIndent; n++)
                    _out.Append(IndentUnit);
                _lineIndent = _pendingIndent;
            }
            else if (space && _out.Length > 0)
            {
                _out.Append(' ');
            }
            _pendingLine = false;
            _pendingBlank = false;
            _out.Append(text);
        }

        private void Line(int indent)
        {
            _pendingLine = true;
            _pendingIndent = Math.Max(0, indent);
        }

        private bool SpaceBefore(SqlToken token)
        {
            if (_previous is not { } previous)
                return false;
            if (_afterComment)
                return true;

            var gap = token.Start > previous.End;
            var isOperator = token.Kind == SqlTokenKind.Operator;
            var c = isOperator ? sql[token.Start] : '\0';
            var p = previous.Kind == SqlTokenKind.Operator ? sql[previous.Start] : '\0';

            if (c is ',' or ';' or ')' or '.')
                return false;
            if (p is '(' or '.')
                return false;
            if (c == '(')
                return previous.Kind is SqlTokenKind.Function or SqlTokenKind.BuiltIn ? false : p == ',' || gap;
            if (p == ',')
                return true;
            // Operators of several characters (||, <>, >=) stay together, and so does whatever the
            // text wrote without a space around an operator.
            if (isOperator || p != '\0')
                return gap;
            return true;
        }

        private string Display(SqlToken token)
        {
            var text = sql.Substring(token.Start, token.Length);
            if (!IsCaseFree(token.Kind))
                return text;
            return keywordCase switch
            {
                KeywordCase.Upper => text.ToUpperInvariant(),
                KeywordCase.Lower => text.ToLowerInvariant(),
                _ => text,
            };
        }

        private int CountLines(int from, int to)
        {
            var count = 0;
            for (var k = from; k < to && k < sql.Length; k++)
            {
                if (sql[k] == '\n')
                    count++;
            }
            return count;
        }

        private int NextSignificant(int i)
        {
            for (var j = i + 1; j < end; j++)
            {
                if (tokens[j].Kind != SqlTokenKind.Comment)
                    return j;
            }
            return -1;
        }

        private bool NextIsWord(int i, string word) => NextSignificant(i) is var next && next >= 0 && IsWordAt(next, word);

        private bool IsWordAt(int j, string word) =>
            tokens[j].Kind is SqlTokenKind.Keyword or SqlTokenKind.Identifier && SqlLexer.Word(sql, tokens[j]) == word;

        private bool IsOperator(int j, char c) => tokens[j].Kind == SqlTokenKind.Operator && sql[tokens[j].Start] == c;
    }
}
