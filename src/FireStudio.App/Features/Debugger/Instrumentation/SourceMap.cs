using FireStudio.App.Features.Debugger.Psql;

namespace FireStudio.App.Features.Debugger.Instrumentation;

// One place the debugger can pause: a statement, a WHEN handler, or the END that closes a routine body.
// Routine is the path of the routine it belongs to ("" for the main body, "SP" or "SP/INNER" for sub-routines;
// with several frames, the path starts with the frame's own). Span, Line and Column are in Source, the text of
// the routine as it was parsed: every frame of a block has its own.
public sealed record StatementEntry(int Id, StatementKind Kind, TextSpan Span, int Line, int Column, int? ParentId, string Routine, PsqlSource Source);

// The statement table of a block: statements numbered 1, 2, 3... in source order (a statement before the
// statements inside it, a routine's body before its sub-routines, one frame after the other), with their text span
// and line. An id is unique in the whole table, so it can go into a trace row. A BEGIN block has no entry, as
// nothing happens when it starts; its statements do.
public sealed class StatementTable
{
    private readonly List<StatementEntry> _entries = [];
    private readonly Dictionary<object, int> _ids = new(ReferenceEqualityComparer.Instance);

    private StatementTable()
    {
    }

    public IReadOnlyList<StatementEntry> Entries => _entries;

    // The id of a statement or handler node of a routine that was built into this table.
    public int IdOf(object node) => _ids[node];

    // The id of the END entry that closes the routine's body.
    public int EndIdOf(PsqlRoutine routine) => _ids[routine];

    public StatementEntry? ById(int id) => id >= 1 && id <= _entries.Count ? _entries[id - 1] : null;

    // The entries of `source` that begin on this line, outermost first.
    public IReadOnlyList<StatementEntry> StartingOnLine(PsqlSource source, int line) =>
        [.. _entries.Where(e => e.Source == source && e.Line == line)];

    // Where a breakpoint set on `line` of `source` lands: the first statement that begins on that line, else on the
    // next line that has one; null when no statement is left below. Handlers and END rows are not breakpoint targets.
    public StatementEntry? ForBreakpointAtLine(PsqlSource source, int line) =>
        _entries.Where(e => e.Source == source && e.Kind is not (StatementKind.Handler or StatementKind.End) && e.Line >= line)
            .OrderBy(e => e.Line).ThenBy(e => e.Id).FirstOrDefault();

    // The innermost entry of `source` whose span holds the offset.
    public StatementEntry? Innermost(PsqlSource source, int offset) =>
        _entries.Where(e => e.Source == source && e.Span.Contains(offset)).OrderBy(e => e.Span.Length).ThenByDescending(e => e.Id).FirstOrDefault();

    public static StatementTable Build(PsqlRoutine routine) => Build([(string.Empty, routine)]);

    // One table for several frames (the entry routine and its callees), numbered one after the other. `Path` is the
    // frame's name, the start of the routine path of its entries ("" for a lone entry routine).
    public static StatementTable Build(IEnumerable<(string Path, PsqlRoutine Routine)> frames)
    {
        var table = new StatementTable();
        foreach (var (path, routine) in frames)
            table.AddRoutine(routine, path);
        return table;
    }

    private void AddRoutine(PsqlRoutine routine, string path)
    {
        if (routine.Body is { } body)
        {
            foreach (var statement in body.Statements)
                AddStatement(statement, null, routine, path);
            foreach (var handler in body.Handlers)
            {
                var id = Add(StatementKind.Handler, handler.Span, null, routine, path, handler);
                AddStatement(handler.Body, id, routine, path);
            }

            Add(StatementKind.End, body.End, null, routine, path, routine);
        }

        foreach (var sub in routine.SubRoutines)
            AddRoutine(sub, path.Length == 0 ? sub.Name : $"{path}/{sub.Name}");
    }

    private void AddStatement(PsqlStatement statement, int? parent, PsqlRoutine routine, string path)
    {
        if (statement is BlockStatement block)
        {
            foreach (var child in block.Statements)
                AddStatement(child, parent, routine, path);
            foreach (var handler in block.Handlers)
            {
                var handlerId = Add(StatementKind.Handler, handler.Span, parent, routine, path, handler);
                AddStatement(handler.Body, handlerId, routine, path);
            }
            return;
        }

        var id = Add(statement.Kind, statement.Span, parent, routine, path, statement);
        switch (statement)
        {
            case IfStatement s:
                AddStatement(s.Then, id, routine, path);
                if (s.Else is { } otherwise)
                    AddStatement(otherwise, id, routine, path);
                break;
            case WhileStatement s:
                AddStatement(s.Body, id, routine, path);
                break;
            case ForStatement s:
                AddStatement(s.Body, id, routine, path);
                break;
            case AutonomousStatement s:
                AddStatement(s.Body, id, routine, path);
                break;
        }
    }

    private int Add(StatementKind kind, TextSpan span, int? parent, PsqlRoutine routine, string path, object node)
    {
        var (line, column) = routine.Source.Lines.PositionOf(span.Start);
        var id = _entries.Count + 1;
        _entries.Add(new StatementEntry(id, kind, span, line, column, parent, path, routine.Source));
        _ids[node] = id;
        return id;
    }
}
