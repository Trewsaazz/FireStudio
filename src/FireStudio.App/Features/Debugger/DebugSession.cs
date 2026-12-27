using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Trace;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Debugger;

public enum DebugState
{
    // Created, not started.
    Idle,

    // Reading up to the first statement.
    Starting,

    // The block is running: the client is reading rows.
    Running,

    // The block stands still right after the last row read; commands are accepted.
    Paused,

    // The block ran to its end. Control statements still run until the session is disposed.
    Ended,

    // A Firebird error ended the block; the trace shows where.
    EndedWithError,

    // Stop was asked for and the run is being rolled back.
    Stopping,

    // Stopped by the user; everything was rolled back.
    Stopped,
}

public enum PauseCause
{
    Start,
    Step,
    Breakpoint,
    RunToCursor,
    Handler,
    Result,
    Requested,

    // The trace holds as many events as the budget allows: stop, or raise the budget (plan section 7.6).
    TraceBudget,
}

public enum StepKind
{
    Into,
    Over,
    Out,
}

// A message produced during a run (logpoint output, breakpoint condition error, truncation notice).
public sealed record DebugMessage(int Statement, string Text, bool IsError = false);

// A row of the Context variables view (USER_SESSION / USER_TRANSACTION, excluding FS$*).
public sealed record ContextVariableRow(string Namespace, string Name, string Value);

// What a session breaks on besides breakpoints and steps. MaxEvents / MaxBytes are the trace budget (plan section 7.6);
// ReadSlice is how many rows one read asks for before the session looks at the run again.
public sealed record DebugSessionOptions(
    bool BreakOnHandled = false, bool BreakOnResult = false, int MaxEvents = 2_000_000, long MaxBytes = 512L * 1024 * 1024, int ReadSlice = 4096);

// One debugging run of an instrumented block (plan sections 7.5 and 7.6): it reads the trace row by row, stops where the
// rule of the command says, and keeps everything it read in a DebugTrace. It never commits: Dispose and Stop roll back.
// Commands run one at a time; RequestPause, StopAsync and SetBreakpoints can be called while one runs. The commands do
// not return to the caller's thread, so Changed is raised on a worker thread, and Trace is not thread-safe: read it
// while the state is Paused, Ended or EndedWithError.
public sealed class DebugSession(InstrumentedBlock block, IDebugRun run, DebugSessionOptions? options = null) : IDisposable
{
    private readonly DebugSessionOptions _options = options ?? new DebugSessionOptions();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _lock = new();
    private volatile IReadOnlyDictionary<int, Breakpoint> _breakpoints = new Dictionary<int, Breakpoint>();
    private readonly Dictionary<int, int> _hitCounts = [];
    private readonly List<DebugMessage> _messages = [];
    private CancellationTokenSource? _pause;
    private bool _stopRequested;
    private bool _disposed;

    public InstrumentedBlock Block { get; } = block;

    public DebugTrace Trace { get; } = new(block);

    public int RunAhead => run.RunAhead;

    // Logpoint outputs and breakpoint warnings recorded during the run; the panel drains them on refresh.
    public IReadOnlyList<DebugMessage> Messages => _messages;

    public DebugState State { get; private set; } = DebugState.Idle;

    public PauseCause? PauseReason { get; private set; }

    // The error that ended the block, with the rows it read before it in Trace.
    public CoreException? Error { get; private set; }

    public bool IsActive => State is DebugState.Starting or DebugState.Running or DebugState.Paused;

    // Raised after every change of State, from the thread that ran the command.
    public event EventHandler? Changed;

    // Statement ids (StatementTable) the block pauses at. Takes effect at the next row the engine hands out.
    public void SetBreakpoints(IEnumerable<int> statementIds) =>
        _breakpoints = statementIds.Distinct().ToDictionary(id => id, _ => new Breakpoint(0));

    // Breakpoints with optional conditions, hit counts and log messages, keyed by statement id.
    public void SetBreakpoints(IReadOnlyDictionary<int, Breakpoint> breakpoints) =>
        _breakpoints = breakpoints.Where(kv => kv.Value.Enabled).ToDictionary(kv => kv.Key, kv => kv.Value);

    // Reads the user's USER_SESSION and USER_TRANSACTION context variables, hiding the debugger's own prefixed ones.
    public async Task<IReadOnlyList<ContextVariableRow>> ReadContextVariablesAsync(CancellationToken cancellationToken = default)
    {
        var result = await run.ReadContextVariablesAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<ContextVariableRow>();
        foreach (var row in result.Rows)
        {
            if (row.Length < 3)
                continue;
            var ns = row[0]?.ToString() ?? string.Empty;
            var name = row[1]?.ToString() ?? string.Empty;
            if (name.StartsWith(Block.Prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            var value = ExpressionEvaluator.ValueText(row[2]) ?? "NULL";
            rows.Add(new ContextVariableRow(ns, name, value));
        }
        return rows;
    }

    // Reads up to the first statement of the entry routine (or first trigger in a chain) and pauses there.
    public Task StartAsync(CancellationToken cancellationToken = default) =>
        Advance(DebugState.Starting, (kind, _, _) => IsLocation(kind), PauseCause.Start, cancellationToken);

    public Task ContinueAsync(CancellationToken cancellationToken = default) =>
        Advance(DebugState.Running, (_, _, _) => false, PauseCause.Breakpoint, cancellationToken);

    public Task StepAsync(StepKind kind, CancellationToken cancellationToken = default)
    {
        var depth = Trace.Stack.Count - 1;
        return Advance(DebugState.Running, (row, d, _) => IsLocation(row) && kind switch
        {
            StepKind.Into => true,
            StepKind.Over => d <= depth,
            _ => d < depth,
        }, PauseCause.Step, cancellationToken);
    }

    // Runs to the statement (any frame), stopping earlier at breakpoints.
    public Task RunToStatementAsync(int statementId, CancellationToken cancellationToken = default) =>
        Advance(DebugState.Running, (kind, _, statement) => kind == TraceKind.Step && statement == statementId, PauseCause.RunToCursor, cancellationToken);

    // Runs without stopping at user breakpoints until the trace has at least `targetLiveStepCount` live navigable steps.
    public Task RunToStepIndexAsync(int targetLiveStepCount, CancellationToken cancellationToken = default)
    {
        var seen = Trace.LiveStepsUpTo(Trace.StepCount - 1);
        return Advance(DebugState.Running, (kind, depth, _) =>
        {
            var isStep = kind is TraceKind.Step or TraceKind.Handler || (kind is TraceKind.Leave or TraceKind.Exit && depth == 0);
            if (!isStep)
                return false;
            seen++;
            return seen >= targetLiveStepCount;
        }, PauseCause.RunToCursor, cancellationToken, ignoreBreakpoints: true);
    }

    // Switches the trace to ring-buffer mode so the run can continue without unbounded history.
    public void SwitchToRingBuffer(int keepEvents = DebugTrace.CheckpointInterval) =>
        Trace.SwitchToRingBuffer(keepEvents);

    // Pauses a running block after the row being read; does nothing when it is not running.
    public void RequestPause()
    {
        lock (_lock)
            _pause?.Cancel();
    }

    // Stops the block, even in the middle of a long statement, and rolls everything back.
    public async Task StopAsync()
    {
        lock (_lock)
        {
            if (_disposed || State is DebugState.Stopped)
                return;
            _stopRequested = true;
            _pause?.Cancel();
        }

        run.Stop();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            Close(DebugState.Stopped);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
                return;
            _stopRequested = true;
            _pause?.Cancel();
        }

        run.Stop();
        _gate.Wait();
        try
        {
            Close(State is DebugState.Ended or DebugState.EndedWithError ? State : DebugState.Stopped);
        }
        finally
        {
            _gate.Release();
        }
    }

    // Statements run in the paused block's transaction (watches, hover); see IDebugRun.ControlAsync.
    public Task<QueryResultData> ControlAsync(string sql, CancellationToken cancellationToken = default) => run.ControlAsync(sql, cancellationToken);

    private static bool IsLocation(TraceKind kind) => kind is TraceKind.Step or TraceKind.Leave;

    private void Close(DebugState final)
    {
        lock (_lock)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        run.Dispose();
        State = final;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async Task Advance(DebugState during, Func<TraceKind, int, int, bool> stopRule, PauseCause reason, CancellationToken cancellationToken,
        bool ignoreBreakpoints = false)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_disposed || _stopRequested)
                throw new InvalidOperationException("The debug session was stopped.");
            if (State is not (DebugState.Idle or DebugState.Paused))
                throw new InvalidOperationException($"The debug session cannot do that while it is {State}.");

            var breakpoints = _breakpoints;
            bool IsBreakpointHit(object?[] row)
            {
                if (ignoreBreakpoints)
                    return false;
                var (kind, _, statement) = TraceEvent.Peek(row);
                return kind == TraceKind.Step && breakpoints.TryGetValue(statement, out var bp) && bp.Enabled;
            }
            bool Stops(object?[] row)
            {
                var (kind, depth, statement) = TraceEvent.Peek(row);
                return stopRule(kind, depth, statement)
                    || IsBreakpointHit(row)
                    || (kind == TraceKind.Handler && _options.BreakOnHandled)
                    || (kind == TraceKind.Result && _options.BreakOnResult && depth == 0);
            }

            CancellationTokenSource pause;
            lock (_lock)
                _pause = pause = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            State = during;
            PauseReason = null;
            Changed?.Invoke(this, EventArgs.Empty);

            try
            {
                while (true)
                {
                    var read = await run.ReadAsync(Stops, _options.ReadSlice, pause.Token).ConfigureAwait(false);
                    foreach (var row in read.Rows)
                    {
                        var entry = TraceEvent.FromRow(row);
                        Trace.Append(entry);
                        // Count each pass once, even when stepping or running to the cursor.
                        if (entry.Kind == TraceKind.Step && breakpoints.ContainsKey(entry.Statement))
                            _hitCounts[entry.Statement] = _hitCounts.GetValueOrDefault(entry.Statement) + 1;
                    }

                    if (_stopRequested)
                    {
                        // The statement that Stop cancelled ends with an error of its own: not a failure of the routine.
                        State = DebugState.Stopping;
                        break;
                    }

                    if (read.Error is not null)
                    {
                        if (Block.HasT2Frames)
                            await DrainContextBuffersAsync(cancellationToken).ConfigureAwait(false);
                        Error = read.Error;
                        State = DebugState.EndedWithError;
                        break;
                    }

                    if (read.Ended)
                    {
                        State = DebugState.Ended;
                        break;
                    }

                    if (read.Rows.Count > 0 && Stops(read.Rows[^1]))
                    {
                        var last = read.Rows[^1];
                        var (kind, depth, statement) = TraceEvent.Peek(last);
                        var nonBreakpointStop = stopRule(kind, depth, statement)
                            || (kind == TraceKind.Handler && _options.BreakOnHandled)
                            || (kind == TraceKind.Result && _options.BreakOnResult && depth == 0);

                        if (!nonBreakpointStop && kind == TraceKind.Step && breakpoints.TryGetValue(statement, out var bp))
                        {
                            if (bp.HasHitCount && _hitCounts[statement] != bp.HitCount)
                                continue;

                            if (bp.HasCondition)
                            {
                                bool matched;
                                try
                                {
                                    matched = await ExpressionEvaluator.EvaluateConditionAsync(this, depth, bp.Condition!, pause.Token).ConfigureAwait(false);
                                }
                                catch (EvaluationException ex)
                                {
                                    var line = Block.Table.ById(statement)?.Line ?? bp.Line;
                                    _messages.Add(new DebugMessage(statement, $"Breakpoint condition failed at line {line}: {ex.Message}", IsError: true));
                                    State = DebugState.Paused;
                                    PauseReason = PauseCause.Breakpoint;
                                    break;
                                }
                                if (!matched)
                                    continue;
                            }

                            if (bp.IsLogpoint)
                            {
                                var message = await ExpressionEvaluator.EvaluateLogMessageAsync(this, depth, bp.LogMessage!, pause.Token).ConfigureAwait(false);
                                _messages.Add(new DebugMessage(statement, message));
                                continue;
                            }
                        }

                        State = DebugState.Paused;
                        PauseReason = ReasonOf(last, reason, breakpoints);
                        break;
                    }

                    if (pause.IsCancellationRequested)
                    {
                        State = DebugState.Paused;
                        PauseReason = PauseCause.Requested;
                        break;
                    }

                    if (!Trace.IsRingBuffer && (Trace.Events.Count >= _options.MaxEvents || Trace.EstimatedBytes >= _options.MaxBytes))
                    {
                        State = DebugState.Paused;
                        PauseReason = PauseCause.TraceBudget;
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (pause.IsCancellationRequested)
            {
                // Pause and Stop also interrupt queries for breakpoint conditions and logpoints.
                State = _stopRequested ? DebugState.Stopping : DebugState.Paused;
                PauseReason = State == DebugState.Paused ? PauseCause.Requested : null;
                if (cancellationToken.IsCancellationRequested)
                {
                    Changed?.Invoke(this, EventArgs.Empty);
                    throw;
                }
            }
            finally
            {
                lock (_lock)
                {
                    _pause = null;
                    pause.Dispose();
                }
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _gate.Release();
        }
    }

    // Best-effort drain of T2 context buffers after an unhandled error inside an expression function (plan 7.1, S13).
    private async Task DrainContextBuffersAsync(CancellationToken cancellationToken)
    {
        var p = Block.Prefix;
        try
        {
            var meta = await run.ControlAsync(
                $"select rdb$get_context('USER_TRANSACTION', '{p}BN'), rdb$get_context('USER_TRANSACTION', '{p}BT') from rdb$database",
                cancellationToken).ConfigureAwait(false);
            if (meta.Rows.Count == 0)
                return;
            var count = int.TryParse(meta.Rows[0][0]?.ToString(), out var n) ? n : 0;
            var truncated = meta.Rows[0][1]?.ToString() == "1";
            for (var i = 0; i < count; i++)
            {
                var chunk = await run.ControlAsync(
                    $"select rdb$get_context('USER_TRANSACTION', '{p}B{i}') from rdb$database",
                    cancellationToken).ConfigureAwait(false);
                if (chunk.Rows.Count > 0 && chunk.Rows[0][0] is string text && text.Length > 0)
                    Trace.Append(new TraceEvent(TraceKind.DrainChunk, 0, 0, 0, text, null, null, null));
            }
            if (truncated)
                Trace.Append(new TraceEvent(TraceKind.DrainChunk, 0, -1, 0, "T", null, null, null));
            await run.ControlAsync(
                $"select rdb$set_context('USER_TRANSACTION', '{p}BN', null), rdb$set_context('USER_TRANSACTION', '{p}BT', null), rdb$set_context('USER_TRANSACTION', '{p}BD', null) from rdb$database",
                cancellationToken).ConfigureAwait(false);
        }
        catch (CoreException)
        {
            // If the transaction cannot run control queries, keep the error state as-is.
        }
    }

    private PauseCause ReasonOf(object?[] row, PauseCause commandReason, IReadOnlyDictionary<int, Breakpoint> breakpoints)
    {
        var (kind, _, statement) = TraceEvent.Peek(row);
        return kind switch
        {
            TraceKind.Handler => PauseCause.Handler,
            TraceKind.Result => PauseCause.Result,
            TraceKind.Step when breakpoints.ContainsKey(statement) && commandReason != PauseCause.Start => PauseCause.Breakpoint,
            _ => commandReason,
        };
    }
}
