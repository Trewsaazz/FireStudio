using FireStudio.App.Features.Debugger.Instrumentation;

namespace FireStudio.App.Features.Debugger.Trace;

// A frame of the call stack: the routine it runs and the statement it is at (0 before its first).
public sealed record FrameState(FrameTemplate Template, int Statement, bool IsRecorded = false);

// The state of the run at one event or step: stack, variable values, result rows so far, and outputs.
public sealed record TraceSnapshot(
    IReadOnlyList<FrameState> Stack,
    IReadOnlyDictionary<(int Depth, int Variable), DebugValue> Values,
    IReadOnlyList<IReadOnlyList<DebugValue>> Results,
    IReadOnlyList<DebugValue>? FinalOutputs,
    int EventIndex,
    int StepIndex)
{
    public int CurrentStatement => Stack.Count > 0 ? Stack[^1].Statement : 0;

    public DebugValue ValueOf(int depth, int variable) => Values.TryGetValue((depth, variable), out var value) ? value : DebugValue.Null;
}

// What the run has done so far, as the trace rows told it: every event in order, the current value of every variable
// of every live frame, and the outputs at each result row. Checkpoints every 4096 events make StateAt / StateAtStep fast.
// Once switched to ring-buffer mode, only the most recent events are kept while the live state remains exact.
public sealed class DebugTrace(InstrumentedBlock block)
{
    public const int CheckpointInterval = 4096;

    private sealed record Checkpoint(
        int EventIndex,
        FrameState[] Stack,
        Dictionary<(int Depth, int Variable), DebugValue> Values,
        Dictionary<int, FrameTemplate> FrameAt,
        int ResultCount,
        IReadOnlyList<DebugValue>? FinalOutputs);

    private readonly List<TraceEvent> _events = [];
    private readonly List<Checkpoint> _checkpoints = [];
    private readonly List<int> _stepEventIndices = [];
    private readonly Dictionary<(int Depth, int Variable), DebugValue> _values = [];
    private readonly List<IReadOnlyList<DebugValue>> _results = [];
    private readonly Dictionary<int, FrameTemplate> _frameAt = new() { [0] = block.Frames[0] };
    private readonly List<FrameState> _stack = [new FrameState(block.Frames[0], 0)];
    private readonly System.Text.StringBuilder _drainBuffer = new();
    private int _ringKeep;
    private int _droppedEvents;

    public IReadOnlyList<TraceEvent> Events => _events;

    // Number of navigable pause points recorded so far (in the retained window when in ring-buffer mode).
    public int StepCount => _stepEventIndices.Count;

    // Estimated memory held by events in bytes.
    public long EstimatedBytes { get; private set; }

    public bool IsRingBuffer { get; private set; }

    public int DroppedSteps { get; private set; }

    // Set when a T2 recorded-frame buffer overflows and emits a TRUNCATED marker.
    public bool RecordingTruncated { get; set; }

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

    public TraceSnapshot CurrentSnapshot() => new(
        [.. _stack],
        new Dictionary<(int Depth, int Variable), DebugValue>(_values),
        [.. _results],
        FinalOutputs,
        _events.Count - 1,
        _stepEventIndices.Count - 1);

    // Switches to ring-buffer mode: discards earlier history/checkpoints while keeping the live state exact.
    public void SwitchToRingBuffer(int keepEvents = CheckpointInterval)
    {
        _ringKeep = Math.Max(1, keepEvents);
        IsRingBuffer = true;
        _checkpoints.Clear();
        TrimRing();
    }

    // Reconstructs the state at the given 0-based step index.
    public TraceSnapshot StateAtStep(int stepIndex)
    {
        if (_stepEventIndices.Count == 0)
            return CurrentSnapshot();
        var clamped = Math.Clamp(stepIndex, 0, _stepEventIndices.Count - 1);
        if (IsRingBuffer)
            return clamped == _stepEventIndices.Count - 1 ? CurrentSnapshot() : CurrentSnapshot() with { StepIndex = clamped };
        return StateAt(_stepEventIndices[clamped]) with { StepIndex = clamped };
    }

    // Reconstructs the state after applying events[0..eventIndex] inclusive.
    public TraceSnapshot StateAt(int eventIndex)
    {
        if (_events.Count == 0)
            return CurrentSnapshot();
        var target = Math.Clamp(eventIndex, 0, _events.Count - 1);
        if (IsRingBuffer)
            return CurrentSnapshot();

        var stack = new List<FrameState> { new(block.Frames[0], 0) };
        var values = new Dictionary<(int Depth, int Variable), DebugValue>();
        var frameAt = new Dictionary<int, FrameTemplate> { [0] = block.Frames[0] };
        var resultCount = 0;
        IReadOnlyList<DebugValue>? finalOutputs = null;
        var start = 0;

        for (var i = _checkpoints.Count - 1; i >= 0; i--)
        {
            if (_checkpoints[i].EventIndex <= target)
            {
                var cp = _checkpoints[i];
                stack = [.. cp.Stack];
                values = new Dictionary<(int Depth, int Variable), DebugValue>(cp.Values);
                frameAt = new Dictionary<int, FrameTemplate>(cp.FrameAt);
                resultCount = cp.ResultCount;
                finalOutputs = cp.FinalOutputs;
                start = cp.EventIndex + 1;
                break;
            }
        }

        for (var i = start; i <= target; i++)
        {
            var e = _events[i];
            ApplyEvent(block, e, stack, values, frameAt, ref resultCount, ref finalOutputs, out _);
        }

        return new TraceSnapshot(
            stack,
            values,
            resultCount >= _results.Count ? [.. _results] : _results.GetRange(0, resultCount),
            finalOutputs,
            target,
            StepIndexOfEvent(target));
    }

    // 1-based hit number of the step's (Depth, Statement) up to and including `stepIndex`.
    public int HitCountAtStep(int stepIndex)
    {
        if (_stepEventIndices.Count == 0 || stepIndex < 0 || stepIndex >= _stepEventIndices.Count || IsRingBuffer)
            return 1;
        var targetEvent = _stepEventIndices[stepIndex];
        var target = _events[targetEvent];
        var hits = 0;
        for (var i = 0; i <= stepIndex; i++)
        {
            var e = _events[_stepEventIndices[i]];
            if (e.Kind == target.Kind && e.Statement == target.Statement && e.Depth == target.Depth)
                hits++;
        }
        return Math.Max(1, hits);
    }

    // Count of non-recorded navigable steps in [0..stepIndex] inclusive.
    public int LiveStepsUpTo(int stepIndex)
    {
        if (_stepEventIndices.Count == 0 || stepIndex < 0)
            return 0;
        var limit = Math.Min(stepIndex, _stepEventIndices.Count - 1);
        var count = 0;
        for (var i = 0; i <= limit; i++)
        {
            if (!_events[_stepEventIndices[i]].IsRecorded)
                count++;
        }
        return count;
    }

    public void Append(TraceEvent e)
    {
        if (e.Kind == TraceKind.DrainChunk)
        {
            if (e.Statement == -1 && e.Text == "T")
            {
                RecordingTruncated = true;
                return;
            }
            if (!string.IsNullOrEmpty(e.Text))
            {
                _drainBuffer.Append(e.Text);
                FlushDrainLines();
            }
            return;
        }

        AppendCore(e);
    }

    private void FlushDrainLines()
    {
        while (true)
        {
            var text = _drainBuffer.ToString();
            var nl = text.IndexOf('\n');
            if (nl < 0)
                return;
            var line = text[..nl];
            _drainBuffer.Remove(0, nl + 1);
            if (line.Length > 0 && TryParseDrainLine(line) is { } parsed)
                AppendCore(parsed);
        }
    }

    private static string[] SplitUnescaped(string line, char sep)
    {
        var parts = new List<string>();
        var start = 0;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] != sep)
                continue;
            var backslashes = 0;
            for (var j = i - 1; j >= 0 && line[j] == '\\'; j--)
                backslashes++;
            if (backslashes % 2 == 0)
            {
                parts.Add(line[start..i]);
                start = i + 1;
            }
        }
        parts.Add(line[start..]);
        return [.. parts];
    }

    private static TraceEvent? TryParseDrainLine(string line)
    {
        var parts = SplitUnescaped(line, '|');
        if (parts.Length < 2 || parts[0].Length != 1 || !int.TryParse(parts[1], out var depth))
            return null;

        switch (parts[0][0])
        {
            case 'E' when parts.Length >= 3 && int.TryParse(parts[2], out var frameId):
                return new TraceEvent(TraceKind.Enter, depth, frameId, 0, null, null, null, null, IsRecorded: true);
            case 'S' when parts.Length >= 3 && int.TryParse(parts[2], out var stmtId):
                return new TraceEvent(TraceKind.Step, depth, stmtId, 0, null, null, null, null, IsRecorded: true);
            case 'L' when parts.Length >= 3 && int.TryParse(parts[2], out var leaveId):
                return new TraceEvent(TraceKind.Leave, depth, leaveId, 0, null, null, null, null, IsRecorded: true);
            case 'X' when parts.Length >= 3 && int.TryParse(parts[2], out var exitId):
                return new TraceEvent(TraceKind.Exit, depth, exitId, 0, null, null, null, null, IsRecorded: true);
            case 'H' when parts.Length >= 4 && int.TryParse(parts[2], out var handlerId) && long.TryParse(parts[3], out var gdscode):
                return new TraceEvent(TraceKind.Handler, depth, handlerId, 0, parts.Length >= 5 ? Unescape(parts[4]) : null, null, null, gdscode, IsRecorded: true);
            case 'U' when parts.Length >= 4 && int.TryParse(parts[2], out var uStmtId):
                return new TraceEvent(TraceKind.CallUninstrumented, depth, uStmtId, 0, Unescape(parts[3]), null, null, null, IsRecorded: true);
            case 'V' when parts.Length >= 6 && int.TryParse(parts[2], out var varIdx):
            {
                var isNull = parts[3] == "1";
                if (isNull)
                    return new TraceEvent(TraceKind.Var, depth, 0, varIdx, null, null, null, null, IsRecorded: true);
                long? length = long.TryParse(parts[4], out var parsedLen) ? parsedLen : null;
                var raw = parts.Length > 6 ? string.Join("|", parts[5..]) : parts[5];
                if (raw.StartsWith("0x", StringComparison.Ordinal))
                {
                    try
                    {
                        var bytes = Convert.FromHexString(raw[2..]);
                        return new TraceEvent(TraceKind.Var, depth, 0, varIdx, null, bytes, null, length, IsRecorded: true);
                    }
                    catch (FormatException)
                    {
                        return new TraceEvent(TraceKind.Var, depth, 0, varIdx, Unescape(raw), null, null, length, IsRecorded: true);
                    }
                }
                if (raw.StartsWith(':') && long.TryParse(raw[1..], out var byteLen))
                    return new TraceEvent(TraceKind.Var, depth, 0, varIdx, $"<{byteLen} bytes>", null, null, byteLen, IsRecorded: true);
                if (raw.StartsWith('#') && double.TryParse(raw[1..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var num))
                    return new TraceEvent(TraceKind.Var, depth, 0, varIdx, null, null, num, length, IsRecorded: true);
                return new TraceEvent(TraceKind.Var, depth, 0, varIdx, Unescape(raw), null, null, length, IsRecorded: true);
            }
            case 'T':
                return new TraceEvent(TraceKind.DrainChunk, depth, -1, 0, "T", null, null, null, IsRecorded: true);
            default:
                return null;
        }
    }

    private static string Unescape(string value)
    {
        if (!value.Contains('\\'))
            return value;
        var sb = new System.Text.StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
            {
                i++;
                sb.Append(value[i] switch
                {
                    'n' => '\n',
                    'r' => '\r',
                    '|' => '|',
                    '\\' => '\\',
                    var c => c,
                });
            }
            else
            {
                sb.Append(value[i]);
            }
        }
        return sb.ToString();
    }

    private void AppendCore(TraceEvent e)
    {
        if (e.Kind == TraceKind.DrainChunk && e.Statement == -1 && e.Text == "T")
        {
            RecordingTruncated = true;
            return;
        }

        var eventIndex = _events.Count;
        _events.Add(e);
        EstimatedBytes += EstimateSize(e);

        var resultCount = _results.Count;
        var finalOutputs = FinalOutputs;
        ApplyEvent(block, e, _stack, _values, _frameAt, ref resultCount, ref finalOutputs, out var emittedResult);
        if (emittedResult is not null)
            _results.Add(emittedResult);
        FinalOutputs = finalOutputs;

        if (IsNavigableStep(e))
            _stepEventIndices.Add(eventIndex);

        if (IsRingBuffer)
        {
            if (_events.Count > _ringKeep * 2)
                TrimRing();
            return;
        }

        if ((eventIndex + 1) % CheckpointInterval == 0)
        {
            _checkpoints.Add(new Checkpoint(
                eventIndex,
                [.. _stack],
                new Dictionary<(int Depth, int Variable), DebugValue>(_values),
                new Dictionary<int, FrameTemplate>(_frameAt),
                _results.Count,
                FinalOutputs));
        }
    }

    private void TrimRing()
    {
        if (_events.Count <= _ringKeep)
            return;
        var remove = _events.Count - _ringKeep;
        _events.RemoveRange(0, remove);
        _droppedEvents += remove;
        var droppedSteps = 0;
        while (droppedSteps < _stepEventIndices.Count && _stepEventIndices[droppedSteps] < remove)
            droppedSteps++;
        if (droppedSteps > 0)
        {
            _stepEventIndices.RemoveRange(0, droppedSteps);
            DroppedSteps += droppedSteps;
        }
        for (var i = 0; i < _stepEventIndices.Count; i++)
            _stepEventIndices[i] -= remove;
    }

    private int StepIndexOfEvent(int eventIndex)
    {
        var idx = _stepEventIndices.BinarySearch(eventIndex);
        if (idx >= 0)
            return idx;
        return Math.Max(0, ~idx - 1);
    }

    private static bool IsNavigableStep(TraceEvent e) =>
        e.Kind is TraceKind.Step or TraceKind.Handler
        || (e.Kind is TraceKind.Leave or TraceKind.Exit && e.Depth == 0);

    private static long EstimateSize(TraceEvent e) =>
        64L + (e.Text is null ? 0 : e.Text.Length * 2L) + (e.Bytes is null ? 0 : e.Bytes.Length);

    private static void ApplyEvent(
        InstrumentedBlock block,
        TraceEvent e,
        List<FrameState> stack,
        Dictionary<(int Depth, int Variable), DebugValue> values,
        Dictionary<int, FrameTemplate> frameAt,
        ref int resultCount,
        ref IReadOnlyList<DebugValue>? finalOutputs,
        out List<DebugValue>? emittedResult)
    {
        emittedResult = null;
        if (e.Kind is TraceKind.Step or TraceKind.Handler or TraceKind.CallUninstrumented or TraceKind.Leave or TraceKind.Exit or TraceKind.Result)
            MoveTo(stack, e.Depth, e.Statement);
        switch (e.Kind)
        {
            case TraceKind.Enter:
                // A frame starts with nothing assigned: drop what an earlier frame at this depth left. The row names
                // the frame template (the entry routine or a cloned callee) the depth now runs.
                foreach (var key in values.Keys.Where(k => k.Depth == e.Depth).ToList())
                    values.Remove(key);
                frameAt[e.Depth] = block.Frames[e.Statement];
                if (e.Depth > 0)
                {
                    TrimTo(stack, e.Depth);
                    stack.Add(new FrameState(block.Frames[e.Statement], 0, e.IsRecorded));
                }
                break;
            case TraceKind.Var:
                values[(e.Depth, e.Variable)] = Decode(e, frameAt[e.Depth].Variables[e.Variable].Type.Kind);
                break;
            case TraceKind.Result when e.Depth == 0:
                emittedResult = Outputs(block, values);
                resultCount++;
                break;
            case TraceKind.Leave or TraceKind.Exit when e.Depth == 0:
                finalOutputs = Outputs(block, values);
                break;
        }
    }

    private static void TrimTo(List<FrameState> stack, int depth)
    {
        if (stack.Count > depth)
            stack.RemoveRange(depth, stack.Count - depth);
    }

    // A row of this depth says the frames above it are gone (returned, or left by an exception).
    private static void MoveTo(List<FrameState> stack, int depth, int statement)
    {
        TrimTo(stack, depth + 1);
        if (stack.Count == depth + 1)
            stack[depth] = stack[depth] with { Statement = statement };
    }

    private static List<DebugValue> Outputs(InstrumentedBlock block, Dictionary<(int Depth, int Variable), DebugValue> values) =>
        [.. block.Frames[0].Outputs.Select(v => values.TryGetValue((0, v.Index), out var value) ? value : DebugValue.Null)];

    private static DebugValue Decode(TraceEvent e, CaptureKind kind) => kind switch
    {
        CaptureKind.Scalar => e.Text is null ? DebugValue.Null : new DebugValue(false, e.Text, null, null, null),
        CaptureKind.Double => e.Number is null ? DebugValue.Null : new DebugValue(false, null, e.Number, null, null),
        CaptureKind.String or CaptureKind.BlobText => e.Text is null ? DebugValue.Null : new DebugValue(false, e.Text, null, null, e.Length),
        CaptureKind.Bytes or CaptureKind.BlobBytes => e.Bytes is not null
            ? new DebugValue(false, null, null, e.Bytes, e.Length)
            : e.Text is not null
                ? new DebugValue(false, e.Text, null, null, e.Length)
                : DebugValue.Null,
        _ => DebugValue.Null,
    };
}
