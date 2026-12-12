using FireStudio.App.Features.Debugger.Psql;

namespace FireStudio.App.Features.Debugger.Instrumentation;

public enum VariableRole
{
    Input,
    Output,
    Local,
}

// A variable of a frame, numbered in the order the block records them (the FS$V column).
public sealed record VariableInfo(int Index, string Name, ResolvedType Type, VariableRole Role);

// One routine as the block runs it: the entry routine is frame template 0, each cloned callee has its own.
// Variables are in index order.
public sealed record FrameTemplate(int Id, string Name, DebugTarget Target, PsqlRoutine Routine, IReadOnlyList<VariableInfo> Variables)
{
    public IEnumerable<VariableInfo> Outputs => Variables.Where(v => v.Role == VariableRole.Output);
}

// Where a stretch of the generated text came from: user text copied verbatim.
public sealed record GeneratedSegment(int GeneratedStart, int GeneratedEnd, PsqlSource Source, int OriginStart);

// What PsqlInstrumenter makes: the EXECUTE BLOCK text, the values for its `?` inputs, the table of statements the
// ids of the trace rows point into, the frames, and the map from generated text back to the user's text.
// IsSelectable tells a procedure that SUSPENDs rows (its result is the RESULT rows) from one that returns the outputs
// once at its end (its result is the output values at the final LEAVE).
public sealed record InstrumentedBlock(
    string Sql,
    IReadOnlyList<object?> Parameters,
    StatementTable Table,
    IReadOnlyList<FrameTemplate> Frames,
    string Prefix,
    IReadOnlyList<GeneratedSegment> Segments,
    bool IsSelectable,
    bool HasT2Frames = false)
{
    // The user text a generated offset lies in, with the offset there; null for text the generator wrote.
    public (PsqlSource Source, int Offset)? OriginOf(int generatedOffset)
    {
        foreach (var segment in Segments)
        {
            if (generatedOffset >= segment.GeneratedStart && generatedOffset < segment.GeneratedEnd)
                return (segment.Source, segment.OriginStart + (generatedOffset - segment.GeneratedStart));
        }
        return null;
    }
}

// A procedure or function a routine calls, as RoutineSource found it: NotInstrumented says why it runs for real instead.
public sealed record CalleeInfo(DebugTarget Target, PsqlRoutine? Routine, string? NotInstrumented, bool Selectable, bool IsPrivate = false)
{
    // The name is not a stored procedure (a table or view in FROM, say): nothing is said about the call.
    public const string NotAProcedure = "not a stored procedure";

    public static string KeyOf(PsqlRoutineKind kind, string? package, string name) => kind switch
    {
        PsqlRoutineKind.Function => string.IsNullOrEmpty(package) ? $"FN:{name}" : $"FN:{package}.{name}",
        _ => string.IsNullOrEmpty(package) ? name : $"{package}.{name}",
    };
}

// One trigger in a multi-trigger emulated firing chain (plan section 7.7).
public sealed record TriggerChainStep(string Name, bool IsBefore, long Position, DebugTarget Target, PsqlRoutine? Routine, string? NotInstrumented);

// Everything the generator needs and cannot ask for itself: the entry routine, the procedures/functions it calls,
// the resolved type of every declaration, and an optional trigger chain when firing all active triggers on a table.
public sealed record InstrumentationPlan(
    DebugTarget Entry, PsqlRoutine Routine, IReadOnlyDictionary<string, CalleeInfo> Callees, IReadOnlyDictionary<string, ResolvedType> Types,
    IReadOnlyList<TriggerChainStep>? TriggerChain = null);
