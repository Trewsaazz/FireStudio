using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Features.Debugger.Psql;

// Reads Firebird PSQL (procedure, function and trigger bodies, sub-routines, package bodies) into the tree in
// PsqlAst.cs. Recursive descent over SqlLexer's tokens; SQL statements and expressions stay as spans of the
// text, with only what the debugger needs pulled out of them (INTO and RETURNING targets, call sites, flags).
// Text it cannot read throws PsqlSyntaxException with the position; a construct it does not support yet is
// marked Unsupported.
public static class PsqlParser
{
    // A body on its own: [declarations] BEGIN ... END, as the editors hold it (what follows AS).
    public static PsqlRoutine ParseBody(string text, PsqlRoutineKind kind = PsqlRoutineKind.Procedure) =>
        new Reader(new PsqlSource(text)).ParseBody(kind);

    // A whole CREATE [OR ALTER] / RECREATE / ALTER PROCEDURE, FUNCTION, TRIGGER or PACKAGE BODY statement.
    public static PsqlCreate ParseCreate(string ddl) => new Reader(new PsqlSource(ddl)).ParseCreate();

    private sealed class Reader(PsqlSource src)
    {
        private readonly string _text = src.Text;
        private readonly IReadOnlyList<SqlToken> _t = src.CodeTokens;
        private int _p;

        // ---- tokens ----

        private static bool IsWordKind(SqlTokenKind kind) =>
            kind is SqlTokenKind.Identifier or SqlTokenKind.Keyword or SqlTokenKind.Type or SqlTokenKind.BuiltIn or SqlTokenKind.Function;

        // The upper-case text of a word token, or null for anything else (strings, quoted names, operators).
        private string? W(int i) => i >= 0 && i < _t.Count && IsWordKind(_t[i].Kind) ? SqlLexer.Word(_text, _t[i]) : null;

        private bool IsOp(int i, char c) => i >= 0 && i < _t.Count && _t[i].Kind == SqlTokenKind.Operator && _text[_t[i].Start] == c;

        private bool IsName(int i) => i >= 0 && i < _t.Count && (IsWordKind(_t[i].Kind) || _t[i].Kind == SqlTokenKind.QuotedIdentifier);

        private bool IsParameter(int i) => i >= 0 && i < _t.Count && _t[i].Kind == SqlTokenKind.Parameter && _text[_t[i].Start] == ':';

        private int Offset(int i) => i < 0 ? 0 : i < _t.Count ? _t[i].Start : _text.Length;

        private TextSpan Between(int from, int toExclusive) =>
            from >= toExclusive ? new TextSpan(Offset(from), Offset(from)) : new TextSpan(_t[from].Start, _t[toExclusive - 1].End);

        private string NameOf(int i)
        {
            var token = _t[i];
            var text = _text.Substring(token.Start, token.Length);
            if (token.Kind == SqlTokenKind.Parameter)
                text = text[1..];
            if (text.Length >= 2 && text[0] == '"')
                return text[1..^(text[^1] == '"' ? 1 : 0)].Replace("\"\"", "\"");
            return text.ToUpperInvariant();
        }

        private PsqlSyntaxException Fail(int tokenIndex, string message, bool unsupported = false)
        {
            var offset = Offset(tokenIndex);
            var (line, column) = src.Lines.PositionOf(offset);
            var shown = unsupported
                ? $"FireStudio cannot debug this construct yet: {message} at line {line}"
                : $"{message} at line {line}, column {column}";
            return new PsqlSyntaxException(shown, offset, line, column, unsupported);
        }

        private void Expect(string word)
        {
            if (W(_p) != word)
                throw Fail(_p, $"{word} expected");
            _p++;
        }

        private int MatchParen(int open)
        {
            var depth = 0;
            for (var i = open; i < _t.Count; i++)
            {
                if (IsOp(i, '('))
                    depth++;
                else if (IsOp(i, ')') && --depth == 0)
                    return i;
            }
            throw Fail(open, "Unbalanced '('");
        }

        // The ';' that ends a declaration or header item, at parenthesis depth 0.
        private int FindSemicolon(int from)
        {
            var depth = 0;
            for (var i = from; i < _t.Count; i++)
            {
                if (IsOp(i, '('))
                    depth++;
                else if (IsOp(i, ')'))
                    depth--;
                else if (depth == 0 && IsOp(i, ';'))
                    return i;
            }
            throw Fail(from, "Missing ';'");
        }

        // The token that ends the simple statement starting at `from`: its ';', or the END, WHEN or ELSE that
        // follows when the semicolon was left out. A CASE ... END and a MERGE's WHEN do not end it.
        private int EndOfSimple(int from, bool merge = false)
        {
            int depth = 0, cases = 0;
            for (var i = from; i < _t.Count; i++)
            {
                if (IsOp(i, '('))
                    depth++;
                else if (IsOp(i, ')'))
                    depth--;
                else if (depth == 0)
                {
                    if (IsOp(i, ';'))
                        return i;
                    var w = W(i);
                    if (w == "CASE")
                        cases++;
                    else if (w == "END")
                    {
                        if (cases == 0)
                            return i;
                        cases--;
                    }
                    else if (cases == 0 && (w == "ELSE" || (w == "WHEN" && !merge)))
                        return i;
                }
            }
            return _t.Count;
        }

        // The DO that ends a FOR ... or WHEN ... clause.
        private int FindDo(int from)
        {
            int depth = 0, cases = 0;
            for (var i = from; i < _t.Count; i++)
            {
                if (IsOp(i, '('))
                    depth++;
                else if (IsOp(i, ')'))
                    depth--;
                else if (depth == 0)
                {
                    var w = W(i);
                    if (w == "CASE")
                        cases++;
                    else if (w == "END" && cases > 0)
                        cases--;
                    else if (w == "DO" && cases == 0)
                        return i;
                    else if (IsOp(i, ';'))
                        break;
                }
            }
            throw Fail(from, "DO expected");
        }

        // The last token in [from, to) at depth 0 that is this word, or -1.
        private int FindLast(int from, int to, string word)
        {
            var depth = 0;
            var found = -1;
            for (var i = from; i < to; i++)
            {
                if (IsOp(i, '('))
                    depth++;
                else if (IsOp(i, ')'))
                    depth--;
                else if (depth == 0 && W(i) == word)
                    found = i;
            }
            return found;
        }

        private bool HasWords(int from, int to, string first, string second)
        {
            var depth = 0;
            for (var i = from; i < to; i++)
            {
                if (IsOp(i, '('))
                    depth++;
                else if (IsOp(i, ')'))
                    depth--;
                else if (depth == 0 && W(i) == first && W(i + 1) == second)
                    return true;
            }
            return false;
        }

        // [from, to) cut at the commas that are not inside parentheses.
        private List<(int From, int To)> SplitCommas(int from, int to)
        {
            var parts = new List<(int, int)>();
            if (from >= to)
                return parts;
            var depth = 0;
            var start = from;
            for (var i = from; i < to; i++)
            {
                if (IsOp(i, '('))
                    depth++;
                else if (IsOp(i, ')'))
                    depth--;
                else if (depth == 0 && IsOp(i, ','))
                {
                    parts.Add((start, i));
                    start = i + 1;
                }
            }
            parts.Add((start, to));
            return parts;
        }

        // :a, b, NEW.c, :OLD.d
        private List<Target> ParseTargets(int from, int to)
        {
            if (from < to && IsOp(from, '(') && MatchParen(from) == to - 1)
            {
                from++;
                to--;
            }

            var targets = new List<Target>();
            foreach (var (a, b) in SplitCommas(from, to))
            {
                var simple = b - a == 1 && (IsName(a) || IsParameter(a));
                var qualified = b - a == 3 && IsOp(a + 1, '.') && (IsName(a) || IsParameter(a)) && IsName(a + 2);
                if (!simple && !qualified)
                    throw Fail(Math.Min(a, _t.Count - 1), "this INTO target", unsupported: true);
                targets.Add(qualified
                    ? new Target(NameOf(a + 2), NameOf(a), Between(a, b))
                    : new Target(NameOf(a), null, Between(a, b)));
            }

            if (targets.Count == 0)
                throw Fail(Math.Min(from, _t.Count - 1), "A target list was expected");
            return targets;
        }

        // ---- statements ----

        private PsqlStatement ParseStatement()
        {
            if (_p >= _t.Count)
                throw Fail(_p, "A statement was expected");

            string? label = null;
            if (IsName(_p) && IsOp(_p + 1, ':') && W(_p + 2) is "WHILE" or "FOR" or "BEGIN")
            {
                label = NameOf(_p);
                _p += 2;
            }

            var start = _p;
            if (label is null && IsAssignmentStart(_p))
                return ParseAssign();

            switch (W(_p))
            {
                case "BEGIN":
                    return ParseBlock(label);
                case "IF":
                    return ParseIf();
                case "WHILE":
                    return ParseWhile(label);
                case "FOR":
                    return ParseFor(label);
                case "SELECT" or "WITH":
                    return ParseSql(StatementKind.Select);
                case "INSERT":
                    return ParseSql(StatementKind.Insert);
                case "UPDATE":
                    return ParseSql(W(_p + 1) == "OR" ? StatementKind.UpdateOrInsert : StatementKind.Update);
                case "DELETE":
                    return ParseSql(StatementKind.Delete);
                case "MERGE":
                    return ParseSql(StatementKind.Merge);
                case "EXECUTE":
                    return ParseExecute();
                case "SUSPEND":
                    return ParseNoArguments(StatementKind.Suspend);
                case "EXIT":
                    return ParseNoArguments(StatementKind.Exit);
                case "LEAVE":
                    return ParseWithName(StatementKind.Leave);
                case "CONTINUE":
                    return ParseWithName(StatementKind.Continue);
                case "EXCEPTION":
                    return ParseWithName(StatementKind.Exception);
                case "RETURN":
                    return ParseWithArgs(StatementKind.Return);
                case "POST_EVENT":
                    return ParseWithArgs(StatementKind.PostEvent);
                case "OPEN":
                    return ParseCursorStatement(StatementKind.Open);
                case "CLOSE":
                    return ParseCursorStatement(StatementKind.Close);
                case "FETCH":
                    return ParseFetch();
                case "IN":
                    return ParseAutonomous();
                default:
                    throw Fail(start, _p < _t.Count ? $"'{_text.Substring(_t[_p].Start, _t[_p].Length)}'" : "end of text", unsupported: true);
            }
        }

        private bool IsAssignmentStart(int i) =>
            IsName(i) && (IsOp(i + 1, '=') || (IsOp(i + 1, '.') && IsName(i + 2) && IsOp(i + 3, '=')));

        private AssignStatement ParseAssign()
        {
            var start = _p;
            Target target;
            if (IsOp(_p + 1, '.'))
            {
                target = new Target(NameOf(_p + 2), NameOf(_p), Between(_p, _p + 3));
                _p += 4;
            }
            else
            {
                target = new Target(NameOf(_p), null, Between(_p, _p + 1));
                _p += 2;
            }

            var end = EndOfSimple(_p);
            if (end == _p)
                throw Fail(_p, "An expression was expected");
            var statement = new AssignStatement { Target = target, Value = Between(_p, end), Span = Between(start, end) };
            Finish(end);
            return statement;
        }

        // Moves past the simple statement that ends at `end` (and its ';').
        private void Finish(int end) => _p = end < _t.Count && IsOp(end, ';') ? end + 1 : end;

        private BlockStatement ParseBlock(string? label)
        {
            var start = _p;
            Expect("BEGIN");
            var declarations = ParseDeclarations();
            var statements = new List<PsqlStatement>();
            var handlers = new List<WhenHandler>();
            while (true)
            {
                if (_p >= _t.Count)
                    throw Fail(_p, "END expected");
                if (W(_p) == "END")
                    break;
                if (IsOp(_p, ';'))
                {
                    _p++;
                    continue;
                }

                if (W(_p) == "WHEN")
                    handlers.Add(ParseHandler());
                else if (handlers.Count > 0)
                    throw Fail(_p, "A statement after a WHEN handler (only END or another WHEN can follow)");
                else
                    statements.Add(ParseStatement());
            }

            var end = _p++;
            return new BlockStatement
            {
                Label = label,
                Declarations = declarations,
                Statements = statements,
                Handlers = handlers,
                End = Between(end, end + 1),
                Span = Between(start, end + 1),
            };
        }

        private WhenHandler ParseHandler()
        {
            var start = _p++;
            var doIndex = FindDo(_p);
            var conditions = Between(_p, doIndex);
            var isAny = W(_p) == "ANY" && doIndex == _p + 1;
            _p = doIndex + 1;
            var body = ParseStatement();
            return new WhenHandler(new TextSpan(_t[start].Start, body.Span.End), conditions, isAny, body);
        }

        private IfStatement ParseIf()
        {
            var start = _p++;
            if (!IsOp(_p, '('))
                throw Fail(_p, "'(' expected");
            var close = MatchParen(_p);
            var condition = Between(_p + 1, close);
            _p = close + 1;
            Expect("THEN");
            var then = ParseStatement();
            PsqlStatement? otherwise = null;
            if (W(_p) == "ELSE")
            {
                _p++;
                otherwise = ParseStatement();
            }

            return new IfStatement { Condition = condition, Then = then, Else = otherwise, Span = new TextSpan(_t[start].Start, (otherwise ?? then).Span.End) };
        }

        private WhileStatement ParseWhile(string? label)
        {
            var start = _p++;
            if (!IsOp(_p, '('))
                throw Fail(_p, "'(' expected");
            var close = MatchParen(_p);
            var condition = Between(_p + 1, close);
            _p = close + 1;
            Expect("DO");
            var body = ParseStatement();
            return new WhileStatement { Label = label, Condition = condition, Body = body, Span = new TextSpan(_t[start].Start, body.Span.End) };
        }

        private ForStatement ParseFor(string? label)
        {
            var start = _p++;
            var isExecute = W(_p) == "EXECUTE" && W(_p + 1) == "STATEMENT";
            if (W(_p) is not ("SELECT" or "WITH") && !isExecute)
                throw Fail(_p, "FOR over something other than SELECT or EXECUTE STATEMENT", unsupported: true);

            var sqlStart = _p;
            var doIndex = FindDo(_p);
            var tail = doIndex;
            string? cursor = null;
            if (W(doIndex - 3) == "AS" && W(doIndex - 2) == "CURSOR" && IsName(doIndex - 1))
            {
                cursor = NameOf(doIndex - 1);
                tail = doIndex - 3;
            }

            var sqlEnd = tail;
            IReadOnlyList<Target> into = [];
            var intoIndex = FindLast(sqlStart, tail, "INTO");
            if (intoIndex >= 0)
            {
                into = ParseTargets(intoIndex + 1, tail);
                sqlEnd = intoIndex;
            }

            _p = doIndex + 1;
            var body = ParseStatement();
            return new ForStatement
            {
                Label = label,
                IsExecuteStatement = isExecute,
                Sql = Between(sqlStart, sqlEnd),
                Into = into,
                CursorName = cursor,
                Body = body,
                Span = new TextSpan(_t[start].Start, body.Span.End),
            };
        }

        private SqlStatement ParseSql(StatementKind kind)
        {
            var start = _p;
            var end = EndOfSimple(_p, merge: kind == StatementKind.Merge);
            IReadOnlyList<Target> into = [];
            if (kind == StatementKind.Select)
            {
                var intoIndex = FindLast(start, end, "INTO");
                if (intoIndex >= 0)
                    into = ParseTargets(intoIndex + 1, end);
            }
            else
            {
                var returning = FindLast(start, end, "RETURNING");
                var intoIndex = returning < 0 ? -1 : FindLast(returning, end, "INTO");
                if (intoIndex >= 0)
                    into = ParseTargets(intoIndex + 1, end);
            }

            var statement = new SqlStatement { SqlKind = kind, Into = into, Span = Between(start, end) };
            Finish(end);
            return statement;
        }

        private PsqlStatement ParseExecute()
        {
            var start = _p;
            if (W(_p + 1) == "BLOCK")
                throw Fail(_p, "EXECUTE BLOCK inside a routine", unsupported: true);

            if (W(_p + 1) == "STATEMENT")
            {
                var end = EndOfSimple(_p + 2);
                IReadOnlyList<Target> into = [];
                var intoIndex = FindLast(_p, end, "INTO");
                if (intoIndex >= 0)
                    into = ParseTargets(intoIndex + 1, end);
                var statement = new ExecuteStatementStatement
                {
                    Into = into,
                    OnExternal = HasWords(_p, end, "ON", "EXTERNAL"),
                    Autonomous = HasWords(_p, end, "WITH", "AUTONOMOUS"),
                    Span = Between(start, end),
                };
                Finish(end);
                return statement;
            }

            if (W(_p + 1) != "PROCEDURE")
                throw Fail(_p, "PROCEDURE or STATEMENT expected after EXECUTE");

            _p += 2;
            if (!IsName(_p))
                throw Fail(_p, "A procedure name was expected");
            string? package = null;
            var name = NameOf(_p++);
            if (IsOp(_p, '.') && IsName(_p + 1))
            {
                package = name;
                name = NameOf(_p + 1);
                _p += 2;
            }

            var stop = EndOfSimple(_p);
            var returningIndex = FindLast(_p, stop, "RETURNING_VALUES");
            var argsEnd = returningIndex >= 0 ? returningIndex : stop;
            var parenthesised = _p < argsEnd && IsOp(_p, '(') && MatchParen(_p) == argsEnd - 1;
            var arguments = (parenthesised ? SplitCommas(_p + 1, argsEnd - 1) : SplitCommas(_p, argsEnd))
                .Select(part => Between(part.From, part.To)).ToList();
            var call = new ExecuteProcedureStatement
            {
                Name = name,
                Package = package,
                Arguments = arguments,
                Parenthesised = parenthesised,
                Returning = returningIndex >= 0 ? ParseTargets(returningIndex + 1, stop) : [],
                Span = Between(start, stop),
            };
            Finish(stop);
            return call;
        }

        private SimpleStatement ParseNoArguments(StatementKind kind)
        {
            var start = _p++;
            var end = EndOfSimple(_p);
            if (end != _p)
                throw Fail(_p, $"';' expected after {kind.ToString().ToUpperInvariant()}");
            var statement = new SimpleStatement { SimpleKind = kind, Span = Between(start, end) };
            Finish(end);
            return statement;
        }

        // LEAVE [label], CONTINUE [label], EXCEPTION [name [message | USING (...)]]
        private SimpleStatement ParseWithName(StatementKind kind)
        {
            var start = _p++;
            var end = EndOfSimple(_p);
            var name = _p < end && IsName(_p) ? NameOf(_p) : null;
            var argsFrom = name is null ? _p : _p + 1;
            if (kind != StatementKind.Exception && end > argsFrom)
                throw Fail(argsFrom, $"';' expected after {kind.ToString().ToUpperInvariant()}");
            var statement = new SimpleStatement { SimpleKind = kind, Name = name, Args = Between(argsFrom, end), Span = Between(start, end) };
            Finish(end);
            return statement;
        }

        // RETURN [value], POST_EVENT value
        private SimpleStatement ParseWithArgs(StatementKind kind)
        {
            var start = _p++;
            var end = EndOfSimple(_p);
            if (kind == StatementKind.PostEvent && end == _p)
                throw Fail(_p, "An event name was expected");
            var statement = new SimpleStatement { SimpleKind = kind, Args = Between(_p, end), Span = Between(start, end) };
            Finish(end);
            return statement;
        }

        private CursorStatement ParseCursorStatement(StatementKind kind)
        {
            var start = _p++;
            if (!IsName(_p))
                throw Fail(_p, "A cursor name was expected");
            var name = NameOf(_p++);
            var end = EndOfSimple(_p);
            if (end != _p)
                throw Fail(_p, $"';' expected after {kind.ToString().ToUpperInvariant()} {name}");
            var statement = new CursorStatement { CursorKind = kind, CursorName = name, Span = Between(start, end) };
            Finish(end);
            return statement;
        }

        private CursorStatement ParseFetch()
        {
            var start = _p++;
            var end = EndOfSimple(_p);
            var intoIndex = FindLast(_p, end, "INTO");
            if (intoIndex < 0 || !IsName(intoIndex - 1))
                throw Fail(_p, "FETCH [direction FROM] cursor INTO ... was expected");
            var statement = new CursorStatement
            {
                CursorKind = StatementKind.Fetch,
                CursorName = NameOf(intoIndex - 1),
                Into = ParseTargets(intoIndex + 1, end),
                Span = Between(start, end),
            };
            Finish(end);
            return statement;
        }

        private AutonomousStatement ParseAutonomous()
        {
            var start = _p;
            if (W(_p + 1) != "AUTONOMOUS" || W(_p + 2) != "TRANSACTION" || W(_p + 3) != "DO")
                throw Fail(_p, "IN AUTONOMOUS TRANSACTION DO was expected");
            _p += 4;
            var body = ParseStatement();
            return new AutonomousStatement { Body = body, Span = new TextSpan(_t[start].Start, body.Span.End) };
        }

        // ---- declarations ----

        private List<PsqlDeclaration> ParseDeclarations()
        {
            var declarations = new List<PsqlDeclaration>();
            while (W(_p) == "DECLARE")
            {
                var start = _p++;
                if (W(_p) == "VARIABLE")
                    _p++;
                if (W(_p) is "PROCEDURE" or "FUNCTION")
                {
                    declarations.Add(new SubRoutineDeclaration(ParseRoutine(start)) { Span = Between(start, _p) });
                    continue;
                }

                if (!IsName(_p))
                    throw Fail(_p, "A name was expected after DECLARE");
                var name = NameOf(_p++);
                var scrollIndex = W(_p) == "NO" ? _p + 1 : _p;
                var isCursor = W(scrollIndex) == "CURSOR" || (W(scrollIndex) == "SCROLL" && W(scrollIndex + 1) == "CURSOR");
                declarations.Add(isCursor ? ParseCursorDeclaration(start, name) : ParseVariableDeclaration(start, name));
            }
            return declarations;
        }

        private VariableDeclaration ParseVariableDeclaration(int start, string name)
        {
            var end = FindSemicolon(_p);
            var depth = 0;
            var typeEnd = end;
            for (var i = _p; i < end; i++)
            {
                if (IsOp(i, '('))
                    depth++;
                else if (IsOp(i, ')'))
                    depth--;
                else if (depth == 0 && (IsOp(i, '=') || W(i) == "DEFAULT"))
                {
                    typeEnd = i;
                    break;
                }
            }

            if (typeEnd == _p)
                throw Fail(_p, "A data type was expected");
            var declaration = new VariableDeclaration(
                name,
                Between(_p, typeEnd),
                typeEnd < end ? Between(typeEnd + 1, end) : null,
                HasWords(_p, typeEnd, "NOT", "NULL")) { Span = Between(start, end) };
            _p = end + 1;
            return declaration;
        }

        private CursorDeclaration ParseCursorDeclaration(int start, string name)
        {
            var scroll = false;
            if (W(_p) == "NO")
            {
                _p++;
                Expect("SCROLL");
            }
            else if (W(_p) == "SCROLL")
            {
                scroll = true;
                _p++;
            }

            Expect("CURSOR");
            Expect("FOR");
            TextSpan select;
            int end;
            if (IsOp(_p, '(') && IsOp(MatchParen(_p) + 1, ';'))
            {
                var close = MatchParen(_p);
                select = Between(_p + 1, close);
                end = close + 1;
            }
            else
            {
                end = FindSemicolon(_p);
                select = Between(_p, end);
            }

            var declaration = new CursorDeclaration(name, select, scroll) { Span = Between(start, end) };
            _p = end + 1;
            return declaration;
        }

        // name type [DEFAULT x | = x], ...
        private List<PsqlParameter> ParseParameters(int from, int to)
        {
            var parameters = new List<PsqlParameter>();
            foreach (var (a, b) in SplitCommas(from, to))
            {
                if (!IsName(a))
                    throw Fail(Math.Min(a, _t.Count - 1), "A parameter name was expected");
                var depth = 0;
                var typeEnd = b;
                for (var i = a + 1; i < b; i++)
                {
                    if (IsOp(i, '('))
                        depth++;
                    else if (IsOp(i, ')'))
                        depth--;
                    else if (depth == 0 && (IsOp(i, '=') || W(i) == "DEFAULT"))
                    {
                        typeEnd = i;
                        break;
                    }
                }

                if (typeEnd == a + 1)
                    throw Fail(a, "A data type was expected");
                parameters.Add(new PsqlParameter(
                    NameOf(a), Between(a + 1, typeEnd), typeEnd < b ? Between(typeEnd + 1, b) : null, HasWords(a + 1, typeEnd, "NOT", "NULL"), Between(a, b)));
            }
            return parameters;
        }

        // ---- routines ----

        // At a PROCEDURE or FUNCTION keyword: name, parameters, RETURNS, AS, declarations, body. `spanStart` is the
        // token the routine's span begins at (a DECLARE or CREATE before the keyword).
        private PsqlRoutine ParseRoutine(int spanStart)
        {
            var kind = W(_p) == "PROCEDURE" ? PsqlRoutineKind.Procedure : PsqlRoutineKind.Function;
            _p++;
            if (!IsName(_p))
                throw Fail(_p, "A name was expected");
            var name = NameOf(_p++);
            IReadOnlyList<PsqlParameter> parameters = [];
            if (IsOp(_p, '('))
            {
                var close = MatchParen(_p);
                parameters = ParseParameters(_p + 1, close);
                _p = close + 1;
            }

            IReadOnlyList<PsqlParameter> returns = [];
            TextSpan? returnType = null;
            if (W(_p) == "RETURNS")
            {
                _p++;
                if (kind == PsqlRoutineKind.Procedure)
                {
                    if (!IsOp(_p, '('))
                        throw Fail(_p, "'(' expected after RETURNS");
                    var close = MatchParen(_p);
                    returns = ParseParameters(_p + 1, close);
                    _p = close + 1;
                }
                else
                {
                    var typeStart = _p;
                    var depth = 0;
                    while (_p < _t.Count && !(depth == 0 && W(_p) is "AS" or "EXTERNAL" or "DETERMINISTIC" or "SQL"))
                    {
                        if (IsOp(_p, '('))
                            depth++;
                        else if (IsOp(_p, ')'))
                            depth--;
                        _p++;
                    }

                    returnType = Between(typeStart, _p);
                }
            }

            var routine = ParseHeaderEndAndBody(kind, name, spanStart);
            return routine with { Parameters = parameters, Returns = returns, ReturnType = returnType };
        }

        // From the end of a header: skips to AS (then reads declarations and the body) or EXTERNAL.
        private PsqlRoutine ParseHeaderEndAndBody(PsqlRoutineKind kind, string name, int spanStart)
        {
            var depth = 0;
            while (_p < _t.Count && !(depth == 0 && W(_p) is "AS" or "EXTERNAL"))
            {
                if (IsOp(_p, '('))
                    depth++;
                else if (IsOp(_p, ')'))
                    depth--;
                _p++;
            }

            if (_p >= _t.Count)
                throw Fail(_p, "AS expected");

            if (W(_p) == "EXTERNAL")
            {
                var end = FindSemicolonOrEnd(_p);
                _p = end < _t.Count ? end + 1 : end;
                return new PsqlRoutine { Kind = kind, Name = name, IsExternal = true, Span = Between(spanStart, end), Source = src };
            }

            _p++;
            var declarations = ParseDeclarations();
            if (W(_p) != "BEGIN")
                throw Fail(_p, "BEGIN expected");
            var body = ParseBlock(null);
            var last = _p;
            if (IsOp(_p, ';'))
                _p++;
            return new PsqlRoutine
            {
                Kind = kind,
                Name = name,
                Declarations = declarations,
                Body = body,
                Span = Between(spanStart, last),
                Source = src,
            };
        }

        private int FindSemicolonOrEnd(int from)
        {
            var depth = 0;
            for (var i = from; i < _t.Count; i++)
            {
                if (IsOp(i, '('))
                    depth++;
                else if (IsOp(i, ')'))
                    depth--;
                else if (depth == 0 && IsOp(i, ';'))
                    return i;
            }
            return _t.Count;
        }

        public PsqlRoutine ParseBody(PsqlRoutineKind kind)
        {
            var start = _p;
            var declarations = ParseDeclarations();
            if (W(_p) != "BEGIN")
                throw Fail(_p, "BEGIN expected");
            var body = ParseBlock(null);
            var last = _p;
            if (IsOp(_p, ';'))
                _p++;
            if (_p < _t.Count)
                throw Fail(_p, "Unexpected text after the closing END");
            return new PsqlRoutine { Kind = kind, Declarations = declarations, Body = body, Span = Between(start, last), Source = src };
        }

        public PsqlCreate ParseCreate()
        {
            if (W(0) is not ("CREATE" or "ALTER" or "RECREATE"))
                throw Fail(0, "CREATE, ALTER or RECREATE was expected");
            _p = 1;
            if (W(0) == "CREATE" && W(1) == "OR" && W(2) == "ALTER")
                _p = 3;

            PsqlCreate result;
            switch (W(_p))
            {
                case "PROCEDURE" or "FUNCTION":
                {
                    var routine = ParseRoutine(0);
                    result = new PsqlCreate(
                        routine.Kind == PsqlRoutineKind.Procedure ? PsqlCreateKind.Procedure : PsqlCreateKind.Function, routine.Name, [routine], src);
                    break;
                }
                case "TRIGGER":
                {
                    _p++;
                    if (!IsName(_p))
                        throw Fail(_p, "A trigger name was expected");
                    var name = NameOf(_p++);
                    result = new PsqlCreate(PsqlCreateKind.Trigger, name, [ParseHeaderEndAndBody(PsqlRoutineKind.Trigger, name, 0)], src);
                    break;
                }
                case "PACKAGE" when W(_p + 1) == "BODY":
                    result = ParsePackageBody();
                    break;
                default:
                    throw Fail(_p, "PROCEDURE, FUNCTION, TRIGGER or PACKAGE BODY was expected");
            }

            if (_p < _t.Count)
                throw Fail(_p, "Unexpected text after the statement");
            return result;
        }

        private PsqlCreate ParsePackageBody()
        {
            _p += 2;
            if (!IsName(_p))
                throw Fail(_p, "A package name was expected");
            var name = NameOf(_p++);
            Expect("AS");
            Expect("BEGIN");
            var routines = new List<PsqlRoutine>();
            while (_p < _t.Count && W(_p) != "END")
            {
                if (W(_p) is "PROCEDURE" or "FUNCTION")
                    routines.Add(ParseRoutine(_p));
                else if (IsOp(_p, ';'))
                    _p++;
                else
                    throw Fail(_p, "PROCEDURE, FUNCTION or END was expected in a package body", unsupported: true);
            }

            Expect("END");
            if (IsOp(_p, ';'))
                _p++;
            return new PsqlCreate(PsqlCreateKind.PackageBody, name, routines, src);
        }
    }
}
