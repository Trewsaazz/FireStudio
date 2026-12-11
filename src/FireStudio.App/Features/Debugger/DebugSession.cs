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

// What a session breaks on besides breakpoints and steps. MaxEvents is the trace budget (plan section 7.6);
// ReadSlice is how many rows one read asks for before the session looks at the run again.
public sealed record DebugSessionOptions(bool BreakOnHandled = false, bool BreakOnResult = false, int MaxEvents = 2_000_000, int ReadSlice = 4096);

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
    private volatile IReadOnlySet<int> _breakpoints = new HashSet<int>();
    private CancellationTokenSource? _pause;
    private bool _stopRequested;
    private bool _disposed;

    public InstrumentedBlock Block { get; } = block;

    public DebugTrace Trace { get; } = new(block);

    public DebugState State { get; private set; } = DebugState.Idle;

    public PauseCause? PauseReason { get; private set; }

    // The error that ended the block, with the rows it read before it in Trace.
    public CoreException? Error { get; private set; }

    public bool IsActive => State is DebugState.Starting or DebugState.Running or DebugState.Paused;

    // Raised after every change of State, from the thread that ran the command.
    public event EventHandler? Changed;

    // Statement ids (StatementTable) the block pauses at. Takes effect at the next row the engine hands out.
    public void SetBreakpoints(IEnumerable<int> statementIds) => _breakpoints = new HashSet<int>(statementIds);

    // Reads up to the first statement of the entry routine and pauses there.
    public Task StartAsync(CancellationToken cancellationToken = default) =>
        Advance(DebugState.Starting, (kind, depth, _) => IsLocation(kind) && depth == 0, PauseCause.Start, cancellationToken);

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

    private async Task Advance(DebugState during, Func<TraceKind, int, int, bool> stopRule, PauseCause reason, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_disposed || _stopRequested)
                throw new InvalidOperationException("The debug session was stopped.");
            if (State is not (DebugState.Idle or DebugState.Paused))
                throw new InvalidOperationException($"The debug session cannot do that while it is {State}.");

            var breakpoints = _breakpoints;
            bool Stops(object?[] row)
            {
                var (kind, depth, statement) = TraceEvent.Peek(row);
                return stopRule(kind, depth, statement)
                    || (kind == TraceKind.Step && breakpoints.Contains(statement))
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
                        Trace.Append(TraceEvent.FromRow(row));

                    if (_stopRequested)
                    {
                        // The statement that Stop cancelled ends with an error of its own: not a failure of the routine.
                        State = DebugState.Stopping;
                        break;
                    }

                    if (read.Error is not null)
                    {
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
                        State = DebugState.Paused;
                        PauseReason = ReasonOf(read.Rows[^1], reason, breakpoints);
                        break;
                    }

                    if (pause.IsCancellationRequested)
                    {
                        State = DebugState.Paused;
                        PauseReason = PauseCause.Requested;
                        break;
                    }

                    if (Trace.Events.Count >= _options.MaxEvents)
                    {
                        State = DebugState.Paused;
                        PauseReason = PauseCause.TraceBudget;
                        break;
                    }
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

    private PauseCause ReasonOf(object?[] row, PauseCause commandReason, IReadOnlySet<int> breakpoints)
    {
        var (kind, _, statement) = TraceEvent.Peek(row);
        return kind switch
        {
            TraceKind.Handler => PauseCause.Handler,
            TraceKind.Result => PauseCause.Result,
            TraceKind.Step when breakpoints.Contains(statement) && commandReason != PauseCause.Start => PauseCause.Breakpoint,
            _ => commandReason,
        };
    }
}
