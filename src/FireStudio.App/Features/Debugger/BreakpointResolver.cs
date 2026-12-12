using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.Debugger;

// Where a breakpoint set on a line of a routine's body really lands (plan section 5, step 2): a line with no statement
// moves to the next one that has one, so the dot is drawn where the run will stop.
public static class BreakpointResolver
{
    // The line a breakpoint requested on `line` takes, or the reason there is none. A body FireStudio cannot read keeps the
    // line as asked: the run will not start until the text is fixed, and the user's dots must not vanish meanwhile.
    public static (int? Line, string? Reason) Resolve(string body, int line, PsqlRoutineKind kind = PsqlRoutineKind.Procedure)
    {
        PsqlRoutine routine;
        try
        {
            routine = PsqlParser.ParseBody(body, kind);
        }
        catch (PsqlSyntaxException)
        {
            return (line, null);
        }

        var entry = StatementTable.Build(routine).ForBreakpointAtLine(routine.Source, line);
        if (entry is null)
            return (null, Strings.Debug_NoStatementBelow);
        // A sub-routine's statements are in the table but are not instrumented: a breakpoint there would never stop.
        if (entry.Routine.Length > 0)
            return (null, Strings.Debug_BreakpointInSubRoutine);
        return (entry.Line, null);
    }

    // Adds the breakpoint on the line a request lands on, or removes it when there is one already. The reason is set
    // (and the lines unchanged) when the line cannot hold a breakpoint.
    public static (IReadOnlyList<int> Lines, string? Reason) Toggle(IReadOnlyList<int> current, string body, int line, PsqlRoutineKind kind = PsqlRoutineKind.Procedure)
    {
        if (current.Contains(line))
            return ([.. current.Where(l => l != line)], null);

        var (landed, reason) = Resolve(body, line, kind);
        if (landed is not { } target)
            return (current, reason);
        return (current.Contains(target) ? [.. current.Where(l => l != target)] : [.. current, target], null);
    }
}
