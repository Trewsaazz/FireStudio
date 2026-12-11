using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Features.Debugger.Psql;

// A range of the parsed text: Start inclusive, End exclusive, in characters.
public readonly record struct TextSpan(int Start, int End)
{
    public int Length => End - Start;

    public bool Contains(int offset) => offset >= Start && offset < End;
}

public enum PsqlRoutineKind
{
    Procedure,
    Function,
    Trigger,
}

// What a statement is. The last two exist only in the StatementTable: a WHEN handler (its HANDLER trace
// row) and the END that closes a routine body (its LEAVE row).
public enum StatementKind
{
    Block,
    Assign,
    If,
    While,
    ForSelect,
    ForExecuteStatement,
    Select,
    Insert,
    Update,
    Delete,
    Merge,
    UpdateOrInsert,
    OtherSql,
    ExecuteProcedure,
    ExecuteStatement,
    Suspend,
    Exit,
    Leave,
    Continue,
    Return,
    Exception,
    PostEvent,
    Open,
    Fetch,
    Close,
    Autonomous,
    Handler,
    End,
}

// A variable, parameter or NEW/OLD column that a statement assigns to. Name is normalised: an unquoted
// name in upper case, a quoted one without its quotes. Qualifier is "NEW" or "OLD" for NEW.col / OLD.col.
public sealed record Target(string Name, string? Qualifier, TextSpan Span);

// One argument of a call: its text span. Calls are found by PsqlExpressions.FindCalls.
public sealed record CallSite(string Name, string? Qualifier, TextSpan Span, TextSpan NameSpan, IReadOnlyList<TextSpan> Arguments);

public abstract record PsqlStatement
{
    public abstract StatementKind Kind { get; }

    // From the statement's first token to its last, without the closing semicolon.
    public TextSpan Span { get; init; }

    // The label written before a loop or block ("lp: while ..."), normalised like names.
    public string? Label { get; init; }
}

public sealed record BlockStatement : PsqlStatement
{
    public override StatementKind Kind => StatementKind.Block;

    public IReadOnlyList<PsqlDeclaration> Declarations { get; init; } = [];

    public IReadOnlyList<PsqlStatement> Statements { get; init; } = [];

    public IReadOnlyList<WhenHandler> Handlers { get; init; } = [];

    // The END token that closes the block.
    public TextSpan End { get; init; }
}

// WHEN ... DO <statement>; Conditions is the text between WHEN and DO.
public sealed record WhenHandler(TextSpan Span, TextSpan Conditions, bool IsAny, PsqlStatement Body);

public sealed record AssignStatement : PsqlStatement
{
    public override StatementKind Kind => StatementKind.Assign;

    public required Target Target { get; init; }

    public TextSpan Value { get; init; }
}

public sealed record IfStatement : PsqlStatement
{
    public override StatementKind Kind => StatementKind.If;

    // The condition, without its parentheses.
    public TextSpan Condition { get; init; }

    public required PsqlStatement Then { get; init; }

    public PsqlStatement? Else { get; init; }
}

public sealed record WhileStatement : PsqlStatement
{
    public override StatementKind Kind => StatementKind.While;

    public TextSpan Condition { get; init; }

    public required PsqlStatement Body { get; init; }
}

// FOR SELECT ... [INTO ...] [AS CURSOR c] DO body, or FOR EXECUTE STATEMENT ... [INTO ...] DO body.
public sealed record ForStatement : PsqlStatement
{
    public bool IsExecuteStatement { get; init; }

    public override StatementKind Kind => IsExecuteStatement ? StatementKind.ForExecuteStatement : StatementKind.ForSelect;

    // The SELECT (or the EXECUTE STATEMENT ...) without INTO, AS CURSOR and DO.
    public TextSpan Sql { get; init; }

    public IReadOnlyList<Target> Into { get; init; } = [];

    public string? CursorName { get; init; }

    public required PsqlStatement Body { get; init; }
}

// An SQL statement run as it stands: SELECT ... INTO, INSERT, UPDATE, DELETE, MERGE, UPDATE OR INSERT or a
// management statement. Into holds the SELECT INTO or RETURNING ... INTO targets.
public sealed record SqlStatement : PsqlStatement
{
    public required StatementKind SqlKind { get; init; }

    public override StatementKind Kind => SqlKind;

    public IReadOnlyList<Target> Into { get; init; } = [];
}

public sealed record ExecuteProcedureStatement : PsqlStatement
{
    public override StatementKind Kind => StatementKind.ExecuteProcedure;

    public required string Name { get; init; }

    // The package, when the call is package.name.
    public string? Package { get; init; }

    public IReadOnlyList<TextSpan> Arguments { get; init; } = [];

    // The arguments were written inside one pair of parentheses.
    public bool Parenthesised { get; init; }

    public IReadOnlyList<Target> Returning { get; init; } = [];
}

public sealed record ExecuteStatementStatement : PsqlStatement
{
    public override StatementKind Kind => StatementKind.ExecuteStatement;

    public IReadOnlyList<Target> Into { get; init; } = [];

    public bool OnExternal { get; init; }

    public bool Autonomous { get; init; }
}

// SUSPEND, EXIT, LEAVE [label], CONTINUE [label], RETURN [value], EXCEPTION [name ...], POST_EVENT value.
// Args is what follows the keyword (empty when nothing does); Name is the label or exception name.
public sealed record SimpleStatement : PsqlStatement
{
    public required StatementKind SimpleKind { get; init; }

    public override StatementKind Kind => SimpleKind;

    public string? Name { get; init; }

    public TextSpan Args { get; init; }
}

// OPEN c, FETCH [direction] c INTO ..., CLOSE c.
public sealed record CursorStatement : PsqlStatement
{
    public required StatementKind CursorKind { get; init; }

    public override StatementKind Kind => CursorKind;

    public required string CursorName { get; init; }

    public IReadOnlyList<Target> Into { get; init; } = [];

}

// IN AUTONOMOUS TRANSACTION DO body
public sealed record AutonomousStatement : PsqlStatement
{
    public override StatementKind Kind => StatementKind.Autonomous;

    public required PsqlStatement Body { get; init; }
}

public abstract record PsqlDeclaration
{
    public TextSpan Span { get; init; }
}

public sealed record VariableDeclaration(string Name, TextSpan Type, TextSpan? Default, bool NotNull) : PsqlDeclaration;

// DECLARE c [SCROLL] CURSOR FOR (select). Select is the query without its parentheses.
public sealed record CursorDeclaration(string Name, TextSpan Select, bool Scroll) : PsqlDeclaration;

public sealed record SubRoutineDeclaration(PsqlRoutine Routine) : PsqlDeclaration;

// A parameter or a RETURNS column. Type is the text after the name up to DEFAULT (NOT NULL and COLLATE stay in it).
public sealed record PsqlParameter(string Name, TextSpan Type, TextSpan? Default, bool NotNull, TextSpan Span);

// A procedure, function, trigger or sub-routine. Body is null for an external routine (EXTERNAL NAME ...).
public sealed record PsqlRoutine
{
    public required PsqlRoutineKind Kind { get; init; }

    // Normalised; empty for a body parsed on its own (ParseBody).
    public string Name { get; init; } = string.Empty;

    public IReadOnlyList<PsqlParameter> Parameters { get; init; } = [];

    // The RETURNS (...) columns of a procedure.
    public IReadOnlyList<PsqlParameter> Returns { get; init; } = [];

    // The RETURNS type of a function.
    public TextSpan? ReturnType { get; init; }

    public IReadOnlyList<PsqlDeclaration> Declarations { get; init; } = [];

    public BlockStatement? Body { get; init; }

    public bool IsExternal { get; init; }

    // The whole routine, from its CREATE / DECLARE / PROCEDURE keyword to its last token.
    public TextSpan Span { get; init; }

    public required PsqlSource Source { get; init; }

    public IEnumerable<PsqlRoutine> SubRoutines => Declarations.OfType<SubRoutineDeclaration>().Select(d => d.Routine);
}

public enum PsqlCreateKind
{
    Procedure,
    Function,
    Trigger,
    PackageBody,
}

// What ParseCreate returns: one routine for a procedure, function or trigger; the routines of a package body.
public sealed record PsqlCreate(PsqlCreateKind Kind, string Name, IReadOnlyList<PsqlRoutine> Routines, PsqlSource Source);

// The parsed text with its tokens (comments included), so spans can be turned back into text and positions.
public sealed class PsqlSource
{
    public PsqlSource(string text)
    {
        Text = text;
        Tokens = SqlLexer.Tokenize(text);
        CodeTokens = [.. Tokens.Where(t => t.Kind != SqlTokenKind.Comment)];
        Lines = new LineIndex(text);
    }

    public string Text { get; }

    public IReadOnlyList<SqlToken> Tokens { get; }

    // The tokens the parser reads: all but the comments.
    public IReadOnlyList<SqlToken> CodeTokens { get; }

    public LineIndex Lines { get; }

    public string TextOf(TextSpan span) => Text[span.Start..span.End];
}

// Where each line of a text starts; turns offsets into 1-based line and column (columns count characters,
// a tab is one).
public sealed class LineIndex
{
    private readonly int[] _starts;

    public LineIndex(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
                starts.Add(i + 1);
        }
        _starts = [.. starts];
    }

    public int LineCount => _starts.Length;

    public (int Line, int Column) PositionOf(int offset)
    {
        var found = Array.BinarySearch(_starts, offset);
        var line = found >= 0 ? found : ~found - 1;
        return (line + 1, offset - _starts[line] + 1);
    }

    public int LineOf(int offset) => PositionOf(offset).Line;

    public int StartOfLine(int line) => _starts[Math.Clamp(line - 1, 0, _starts.Length - 1)];
}

// The text is not PSQL this debugger can read: a syntax error, or a construct it does not support yet
// (Unsupported). Offset is where, Line and Column are that position counted from 1.
public sealed class PsqlSyntaxException(string message, int offset, int line, int column, bool unsupported) : Exception(message)
{
    public int Offset { get; } = offset;

    public int Line { get; } = line;

    public int Column { get; } = column;

    public bool Unsupported { get; } = unsupported;
}
