using FireStudio.App.Features.Debugger.Instrumentation;

namespace FireStudio.App.Features.Debugger.Trace;

// A frame of the call stack: the routine it runs and the statement it is at (0 before its first).
public sealed record FrameState(FrameTemplate Template, int Statement);

// What the run has done so far, as the trace rows told it: every event in order, the current value of every variable
// of every live frame, and the outputs at each result row. The client keeps all of it (rows are small), which is what
// lets the session step back and show values of the past.
public sealed class DebugTrace(InstrumentedBlock block)
{
    private readonly List<TraceEvent> _events = [];
    private readonly Dictionary<(int Depth, int Variable), DebugValue> _values = [];
    private readonly List<IReadOnlyList<DebugValue>> _results = [];
    private readonly Dictionary<int, FrameTemplate> _frameAt = new() { [0] = block.Frames[0] };
    private readonly List<FrameState> _stack = [new FrameState(block.Frames[0], 0)];

    public IReadOnlyList<TraceEvent> Events => _events;

    // The call stack now, the entry routine first. A callee that an exception left is dropped when the next row
    // comes from a lower depth.
    public IReadOnlyList<FrameState> Stack => _stack;

    // Where the run is: the statement of the innermost frame (0 before the first statement).
    public int CurrentStatement => _stack[^1].Statement;

    // The outputs of the entry routine at each RESULT row (SUSPEND), in order.
    public IReadOnlyList<IReadOnlyList<DebugValue>> Results => _results;

    // The entry routine's outputs when it ended (its last LEAVE or EXIT); null while it has not.
    public IReadOnlyList<DebugValue>? FinalOutputs { get; private set; }

    public static DebugTrace Decode(InstrumentedBlock block, IEnumerable<object?[]> rows)
    {
        var trace = new DebugTrace(block);
        foreach (var row in rows)
            trace.Append(TraceEvent.FromRow(row));
        return trace;
    }

    // The value a variable of a frame has now; NULL for one that was never given a value.
    public DebugValue ValueOf(int depth, int variable) => _values.TryGetValue((depth, variable), out var value) ? value : DebugValue.Null;

    public void Append(TraceEvent e)
    {
        _events.Add(e);
        if (e.Kind is TraceKind.Step or TraceKind.Handler or TraceKind.CallUninstrumented or TraceKind.Leave or TraceKind.Exit or TraceKind.Result)
            MoveTo(e.Depth, e.Statement);
        switch (e.Kind)
        {
            case TraceKind.Enter:
                // A frame starts with nothing assigned: drop what an earlier frame at this depth left. The row names
                // the frame template (the entry routine or a cloned callee) the depth now runs.
                foreach (var key in _values.Keys.Where(k => k.Depth == e.Depth).ToList())
                    _values.Remove(key);
                _frameAt[e.Depth] = block.Frames[e.Statement];
                if (e.Depth > 0)
                {
                    TrimTo(e.Depth);
                    _stack.Add(new FrameState(block.Frames[e.Statement], 0));
                }
                break;
            case TraceKind.Var:
                _values[(e.Depth, e.Variable)] = Decode(e, _frameAt[e.Depth].Variables[e.Variable].Type.Kind);
                break;
            case TraceKind.Result when e.Depth == 0:
                _results.Add(Outputs());
                break;
            case TraceKind.Leave or TraceKind.Exit when e.Depth == 0:
                FinalOutputs = Outputs();
                break;
        }
    }

    private void TrimTo(int depth)
    {
        if (_stack.Count > depth)
            _stack.RemoveRange(depth, _stack.Count - depth);
    }

    // A row of this depth says the frames above it are gone (returned, or left by an exception).
    private void MoveTo(int depth, int statement)
    {
        TrimTo(depth + 1);
        if (_stack.Count == depth + 1)
            _stack[depth] = _stack[depth] with { Statement = statement };
    }

    private List<DebugValue> Outputs() => [.. block.Frames[0].Outputs.Select(v => ValueOf(0, v.Index))];

    private static DebugValue Decode(TraceEvent e, CaptureKind kind) => kind switch
    {
        CaptureKind.Scalar => e.Text is null ? DebugValue.Null : new DebugValue(false, e.Text, null, null, null),
        CaptureKind.Double => e.Number is null ? DebugValue.Null : new DebugValue(false, null, e.Number, null, null),
        CaptureKind.String or CaptureKind.BlobText => e.Text is null ? DebugValue.Null : new DebugValue(false, e.Text, null, null, e.Length),
        CaptureKind.Bytes or CaptureKind.BlobBytes => e.Bytes is null ? DebugValue.Null : new DebugValue(false, null, null, e.Bytes, e.Length),
        _ => DebugValue.Null,
    };
}
