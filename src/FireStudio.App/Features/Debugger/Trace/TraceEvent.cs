namespace FireStudio.App.Features.Debugger.Trace;

// What a trace row says happened (the FS$K column of the instrumented block, plan section 7.2).
public enum TraceKind
{
    Enter = 1,
    Step = 2,
    Var = 3,
    Leave = 4,
    Result = 5,
    Handler = 6,
    CallUninstrumented = 7,
    DrainChunk = 8,
    Return = 9,
    Exit = 10,
    Cursor = 11,
}

// One row of the trace as the block gave it: only the columns the kind uses are meaningful. Depth is the frame depth
// (0 is the entry routine), Statement the statement id (a frame template id for Enter), Variable the variable index
// of a Var row, and Length the full length of a value cut short or the GDSCODE of a Handler row.
public readonly record struct TraceEvent(
    TraceKind Kind, int Depth, int Statement, int Variable, string? Text, byte[]? Bytes, double? Number, long? Length, bool IsRecorded = false)
{
    // Reads the eight columns of a trace row (kind, depth, statement, variable, text, bytes, number, length).
    public static TraceEvent FromRow(object?[] row) => new(
        (TraceKind)Convert.ToInt32(row[0]),
        Convert.ToInt32(row[1] ?? 0),
        Convert.ToInt32(row[2] ?? 0),
        Convert.ToInt32(row[3] ?? 0),
        row[4] as string,
        row[5] as byte[],
        row[6] is null ? null : Convert.ToDouble(row[6]),
        row[7] is null ? null : Convert.ToInt64(row[7]));

    // The kind, depth and statement of a raw row, without building the event: for the stop rule, which looks at every row.
    public static (TraceKind Kind, int Depth, int Statement) Peek(object?[] row) =>
        ((TraceKind)Convert.ToInt32(row[0]), Convert.ToInt32(row[1] ?? 0), Convert.ToInt32(row[2] ?? 0));
}
