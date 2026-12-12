using System.ComponentModel;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;

namespace FireStudio.App.Features.Debugger;

// What a debug session shows in an editor: the statement the run is at (Current) and the statements of the callers
// that wait for it (Callers), as spans of the editor's text. A document that has a presentation is part of a session,
// so its body is read-only until the session ends (null).
public sealed record DebugPresentation(TextSpan? Current, IReadOnlyList<TextSpan> Callers);

// An editor whose routine the debugger can run: the procedure and the trigger editor.
public interface IDebuggableDocument : INotifyPropertyChanged
{
    ActiveConnection Connection { get; }

    // The key of the routine in the breakpoint store (BreakpointStore.KeyOf), and its stored name; both null for a
    // routine that does not exist yet.
    string? RoutineKey { get; }

    string? RoutineName { get; }

    // The body exactly as the editor holds it: breakpoint lines and statement spans refer to this text.
    string DebugBody { get; }

    // Loads what DebugTarget needs and is not at hand (a trigger's table columns). Called before DebugTarget is read to start.
    Task PrepareDebugAsync() => Task.CompletedTask;

    // The routine as the form describes it, or null with the reason in WhyNotDebuggable.
    DebugTarget? DebugTarget { get; }

    string? WhyNotDebuggable { get; }

    // Whether the form differs from what the database stores (plan decision D2: the run uses the form).
    bool DiffersFromDatabase { get; }

    // 1-based line of the caret in the body.
    int CaretLine { get; }

    // The breakpoints of the body, kept in step with the editor (the margin moves them as the text changes).
    IReadOnlyList<Breakpoint> Breakpoints
    {
        get => [.. BreakpointLines.Select(l => new Breakpoint(l))];
        set => BreakpointLines = [.. value.Select(b => b.Line).Distinct().Order()];
    }

    // The breakpoint lines of the body, kept in step with the editor (the margin moves them as the text changes).
    IReadOnlyList<int> BreakpointLines { get; set; }

    DebugPresentation? Presentation { get; set; }

    // The value of a variable of the statement the run is at, by name, as text; null when there is none. Set by the
    // debugger while it shows this document (the editor's hover reads it).
    Func<string, string?>? ValueLookup { get; set; }

    // Adds or removes the breakpoint on a line (a line without a statement moves to the next one). Returns why it
    // could not be set, null when it was.
    string? ToggleBreakpoint(int line)
    {
        var current = Breakpoints;
        if (current.Any(b => b.Line == line))
        {
            Breakpoints = [.. current.Where(b => b.Line != line)];
            return null;
        }

        var (landed, reason) = BreakpointResolver.Resolve(DebugBody, line, DebugTarget?.Kind ?? PsqlRoutineKind.Procedure);
        if (landed is not { } target)
            return reason;
        Breakpoints = current.Any(b => b.Line == target)
            ? [.. current.Where(b => b.Line != target)]
            : [.. current.Append(new Breakpoint(target)).OrderBy(b => b.Line)];
        return null;
    }

    // Adds or updates a breakpoint on its resolved line.
    string? SetBreakpoint(Breakpoint breakpoint)
    {
        var (landed, reason) = BreakpointResolver.Resolve(DebugBody, breakpoint.Line, DebugTarget?.Kind ?? PsqlRoutineKind.Procedure);
        if (landed is not { } target)
            return reason;
        var resolved = breakpoint with { Line = target };
        Breakpoints = [.. Breakpoints.Where(b => b.Line != target).Append(resolved).OrderBy(b => b.Line)];
        return null;
    }

    void RemoveBreakpoint(int line) => Breakpoints = [.. Breakpoints.Where(b => b.Line != line)];

    // Raised when the user asks to edit or add a conditional/logpoint breakpoint from the margin context menu.
    event EventHandler<(int Line, string Mode)>? BreakpointEditRequested
    {
        add { }
        remove { }
    }

    // Moves the caret to a position of the body and shows it as a problem (a syntax error of the debugged text).
    void ShowProblem(int offset);

    // Asks the editor to scroll to an offset of the body.
    void Reveal(int offset);

    // Raised when the debugger wants the editor to scroll to an offset of the body (the statement it paused at).
    event EventHandler<int>? RevealRequested;
}
