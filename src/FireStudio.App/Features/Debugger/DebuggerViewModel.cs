using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Features.Debugger.Trace;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.TableData;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Debugger;

// How the debugger finds the editors it marks: the one the user is in, the open editor of a routine, and (when a run
// steps into a callee) the editor of a routine, opened if it is not open yet. The shell implements it.
public interface IDebugDocumentHost
{
    IDebuggableDocument? ActiveDocument { get; }

    IDebuggableDocument? Find(ActiveConnection connection, string routineKey);

    Task<IDebuggableDocument?> ShowAsync(ActiveConnection connection, PsqlRoutineKind kind, string? package, string routineName);
}

public sealed record VariableRow(string Name, string Type, string Value, bool Changed, VariableRole Role);

public sealed record StackRow(int Depth, string Routine, int Line, bool IsCurrent);

public sealed partial class BreakpointListRow : ObservableObject
{
    private readonly Action<BreakpointListRow, bool> _onToggle;

    public BreakpointListRow(ActiveConnection connection, string routineKey, string routineName, Breakpoint breakpoint, Action<BreakpointListRow, bool> onToggle)
    {
        Connection = connection;
        RoutineKey = routineKey;
        RoutineName = routineName;
        Breakpoint = breakpoint;
        _enabled = breakpoint.Enabled;
        _onToggle = onToggle;
    }

    public ActiveConnection Connection { get; }

    public string RoutineKey { get; }

    public string RoutineName { get; }

    public Breakpoint Breakpoint { get; }

    public int Line => Breakpoint.Line;

    public string Details => Breakpoint.Summary();

    private bool _enabled;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value)
                return;
            _enabled = value;
            OnPropertyChanged();
            _onToggle(this, value);
        }
    }
}

// An expression the user watches: its value at the step the run is paused at, or why it has none.
public sealed partial class WatchRow(string expression) : ObservableObject
{
    public string Expression { get; } = expression;

    [ObservableProperty]
    public partial string Value { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsError { get; set; }
}

// The Debug panel (plan section 10.5): starts a session on the routine the user is editing, drives it with the
// commands of section 6, and shows what the run is doing: call stack, variables of the chosen frame, and a log. It also
// marks the editors (current statement, callers, read-only) and keeps the breakpoint store in step with them.
//
// The session raises Changed on a worker thread and its trace is not thread-safe, so the panel never listens to
// Changed: every command awaits the session and reads the trace in its own continuation, on the UI thread, once the run
// has paused or ended.
public sealed partial class DebuggerViewModel : ToolViewModel, IDisposable
{
    private readonly DebuggerService _service;
    private readonly IDialogService _dialogs;
    private readonly BreakpointStore _breakpoints;
    private readonly SettingsStore _settings;
    private readonly TimeProvider _clock;
    private readonly Dictionary<string, DebugLaunchChoices> _remembered = [];
    private readonly HashSet<IDebuggableDocument> _attached = [];
    private readonly HashSet<IDebuggableDocument> _marked = [];
    // The values shown at the last pause and at the one before: a variable that differs is marked as changed.
    private Dictionary<(int Depth, int Variable), string> _currentValues = [];
    private Dictionary<(int Depth, int Variable), string> _previousValues = [];

    private DebugSession? _session;
    private IDebuggableDocument? _entryDocument;
    private ActiveConnection? _connection;
    private DebugTarget? _target;
    private IReadOnlyList<DebugInput> _inputs = [];
    private DebugLaunchOptions? _options;
    private bool _breakAtEntry;
    private int _loggedEvents;
    private int _loggedMessages;
    private int _shownDepth = -1;
    private bool _starting;
    private int _timelineStep;
    private int _timelineMax;
    private bool _syncingTimeline;
    private TraceSnapshot? _viewedSnapshot;
    private List<ValueOverride> _overrides = [];
    private string? _lastGeneratedSql;
    private bool _truncationLogged;
    private DateTimeOffset? _sessionStartedAt;
    private DateTimeOffset? _pausedSince;
    private ITimer? _timer;
    private SynchronizationContext? _syncContext;

    public DebuggerViewModel(DebuggerService service, IDialogService dialogs, BreakpointStore breakpoints, SettingsStore settings, TimeProvider? clock = null)
        : base("debug", Strings.Debug_Title, ToolLocation.Bottom)
    {
        _service = service;
        _dialogs = dialogs;
        _breakpoints = breakpoints;
        _settings = settings;
        _clock = clock ?? TimeProvider.System;
        // Out of the way until a run starts.
        IsVisible = false;
    }

    // Where the editors are. The shell sets itself here (it needs this panel, so it cannot be a constructor argument).
    public IDebugDocumentHost Host { get; set; } = new NoDocuments();

    private sealed class NoDocuments : IDebugDocumentHost
    {
        public IDebuggableDocument? ActiveDocument => null;

        public IDebuggableDocument? Find(ActiveConnection connection, string routineKey) => null;

        public Task<IDebuggableDocument?> ShowAsync(ActiveConnection connection, PsqlRoutineKind kind, string? package, string routineName) =>
            Task.FromResult<IDebuggableDocument?>(null);
    }

    public ObservableCollection<VariableRow> Variables { get; } = [];

    public ObservableCollection<StackRow> CallStack { get; } = [];

    public ObservableCollection<string> Log { get; } = [];

    // The rows the routine's SUSPEND statements gave, one line each.
    public ObservableCollection<string> Results { get; } = [];

    // The expressions watched; they stay across runs and are evaluated at every pause, in the frame selected in the stack.
    public ObservableCollection<WatchRow> Watches { get; } = [];

    // All breakpoints currently shown in the Breakpoints tab.
    public ObservableCollection<BreakpointListRow> Breakpoints { get; } = [];

    // The user's USER_SESSION and USER_TRANSACTION context variables, refreshed on request.
    public ObservableCollection<ContextVariableRow> ContextVariables { get; } = [];

    [ObservableProperty]
    public partial string NewWatch { get; set; } = string.Empty;

    [ObservableProperty]
    public partial StackRow? SelectedFrame { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = Strings.Debug_StatusIdle;

    [ObservableProperty]
    public partial string ElapsedText { get; private set; } = string.Empty;

    public bool HasGeneratedSql => !string.IsNullOrEmpty(_lastGeneratedSql);

    [RelayCommand(CanExecute = nameof(HasGeneratedSql))]
    private void ShowGeneratedSql()
    {
        if (!string.IsNullOrEmpty(_lastGeneratedSql))
            _dialogs.ShowGeneratedSql(Strings.Debug_GeneratedSqlTitle, _lastGeneratedSql);
    }

    // A command is waiting for the run (it can be paused or stopped meanwhile).
    [ObservableProperty]
    public partial bool IsRunning { get; private set; }

    public DebugSession? Session => _session;

    public bool IsSessionActive => _session is { IsActive: true } || _starting;

    public bool IsPaused => !IsRunning && _session is { State: DebugState.Paused };

    // Time-travel timeline state: 1-based step index into the trace (TimelineMax is the live step).
    public int TimelineStep
    {
        get => _timelineStep;
        set
        {
            if (!_syncingTimeline && !CanBrowseHistory)
                return;
            var clamped = _timelineMax > 0 ? Math.Clamp(value, 1, _timelineMax) : 0;
            if (_timelineStep == clamped)
                return;
            _timelineStep = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TimelineText));
            OnPropertyChanged(nameof(IsViewingPast));
            StepBackCommand.NotifyCanExecuteChanged();
            RerunToHereCommand.NotifyCanExecuteChanged();
            if (!_syncingTimeline && _session is not null)
                _ = ShowViewedStepAsync();
        }
    }

    public int TimelineMax
    {
        get => _timelineMax;
        private set
        {
            if (_timelineMax == value)
                return;
            _timelineMax = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasTimeline));
            OnPropertyChanged(nameof(TimelineText));
            OnPropertyChanged(nameof(IsViewingPast));
            StepBackCommand.NotifyCanExecuteChanged();
            RerunToHereCommand.NotifyCanExecuteChanged();
        }
    }

    public bool HasTimeline => _timelineMax > 1;

    public bool CanBrowseHistory => !IsRunning && !IsRingBuffer;

    public bool IsViewingPast => _timelineMax > 0 && _timelineStep < _timelineMax;

    public bool IsRingBuffer => _session?.Trace.IsRingBuffer == true;

    public string TimelineText => _timelineMax > 0
        ? string.Format(CultureInfo.CurrentCulture, Strings.Debug_TimelineLabel, _timelineStep, _timelineMax)
            + (IsRingBuffer ? " " + Strings.Debug_RingBufferNote : string.Empty)
        : string.Empty;

    [ObservableProperty]
    public partial VariableRow? SelectedVariable { get; set; }

    // Whether the Start commands have a routine to run: the editor the user is in, if it can be debugged.
    // A routine editor that cannot be debugged still takes the key: the log says why.
    public bool CanStartHere => !IsSessionActive && Host.ActiveDocument is not null;

    partial void OnSelectedFrameChanged(StackRow? value)
    {
        ShowVariables();
        if (!_refreshing)
            _ = EvaluateWatchesAsync();
    }

    // The evaluation under way, if any: the control statements of one run go one at a time.
    public Task WatchesEvaluated => _watching;

    [RelayCommand]
    private async Task AddWatch()
    {
        var expression = NewWatch.Trim();
        if (expression.Length == 0)
            return;
        NewWatch = string.Empty;
        if (Watches.Any(w => w.Expression == expression))
            return;
        Watches.Add(new WatchRow(expression));
        await EvaluateWatchesAsync();
    }

    [RelayCommand]
    private void RemoveWatch(WatchRow? row)
    {
        if (row is not null)
            Watches.Remove(row);
    }

    [RelayCommand]
    private async Task RefreshContextAsync()
    {
        if (_session is not { } session || session.State is not (DebugState.Paused or DebugState.Ended or DebugState.EndedWithError))
        {
            ContextVariables.Clear();
            return;
        }

        try
        {
            var rows = await session.ReadContextVariablesAsync();
            ContextVariables.Clear();
            foreach (var row in rows)
                ContextVariables.Add(row);
        }
        catch (Exception ex) when (ex is CoreException or InvalidOperationException or ObjectDisposedException)
        {
            Warn(ex.Message);
        }
    }

    [RelayCommand]
    private void EditBreakpointRow(BreakpointListRow? row)
    {
        if (row is null)
            return;
        if (_dialogs.EditBreakpoint(row.Breakpoint, row.Line) is not { } updated)
            return;
        UpdateStoredBreakpoint(row.Connection, row.RoutineKey, updated);
    }

    [RelayCommand]
    private void RemoveBreakpointRow(BreakpointListRow? row)
    {
        if (row is null)
            return;
        var next = _breakpoints.GetBreakpoints(row.Connection, row.RoutineKey).Where(b => b.Line != row.Line).ToList();
        _breakpoints.SetBreakpoints(row.Connection, row.RoutineKey, next);
        if (Host.Find(row.Connection, row.RoutineKey) is { } doc)
            doc.Breakpoints = next;
        ApplyBreakpoints();
        RefreshBreakpointList();
    }

    private void OnToggleBreakpointRow(BreakpointListRow row, bool enabled)
    {
        UpdateStoredBreakpoint(row.Connection, row.RoutineKey, row.Breakpoint with { Enabled = enabled });
    }

    private void UpdateStoredBreakpoint(ActiveConnection connection, string routineKey, Breakpoint updated)
    {
        var next = _breakpoints.GetBreakpoints(connection, routineKey)
            .Where(b => b.Line != updated.Line).Append(updated).OrderBy(b => b.Line).ToList();
        _breakpoints.SetBreakpoints(connection, routineKey, next);
        if (Host.Find(connection, routineKey) is { } doc)
            doc.Breakpoints = next;
        ApplyBreakpoints();
        RefreshBreakpointList();
    }

    private void RefreshBreakpointList()
    {
        Breakpoints.Clear();
        foreach (var doc in _attached)
        {
            if (doc.RoutineKey is not { } key)
                continue;
            var name = doc.RoutineName ?? key;
            foreach (var bp in doc.Breakpoints)
                Breakpoints.Add(new BreakpointListRow(doc.Connection, key, name, bp, OnToggleBreakpointRow));
        }
    }

    // Every watch at the step of the selected frame; an expression that fails shows the reason in its row.
    private Task EvaluateWatchesAsync() => _watching = EvaluateAfter(_watching);

    private async Task EvaluateAfter(Task previous)
    {
        await previous;
        var session = _session;
        var depth = SelectedFrame?.Depth ?? -1;
        var snapshot = _viewedSnapshot;
        var stack = snapshot?.Stack ?? session?.Trace.Stack;
        var canEvaluate = session is { State: DebugState.Paused } && stack is not null && depth >= 0 && depth < stack.Count;
        foreach (var row in Watches.ToList())
        {
            row.IsError = false;
            if (!canEvaluate)
            {
                row.Value = string.Empty;
                continue;
            }

            try
            {
                var frame = stack![depth].Template;
                Func<VariableInfo, DebugValue> valueOf = snapshot is not null
                    ? v => snapshot.ValueOf(depth, v.Index)
                    : v => session!.Trace.ValueOf(depth, v.Index);
                var (value, touchesDatabase) = await ExpressionEvaluator.EvaluateAsync(session!, frame, valueOf, row.Expression);
                if (touchesDatabase && IsViewingPast)
                    value += Strings.Debug_DataAsOfNow;
                else if (touchesDatabase && !IsViewingPast && session!.RunAhead > 0)
                    value += string.Format(CultureInfo.CurrentCulture, Strings.Debug_ServerRanAhead, session.RunAhead);
                row.Value = value;
            }
            catch (Exception ex) when (ex is EvaluationException or InvalidOperationException or ObjectDisposedException)
            {
                row.IsError = true;
                row.Value = ex.Message;
            }
        }
    }

    // Called by the shell when the active document changes, so the Start commands enable and disable.
    public void NotifyActiveDocumentChanged() => NotifyCommands();

    // ---- Breakpoints ----

    // Brings an editor under the debugger: its breakpoints come from the store and its changes go back to it.
    public void Attach(IDebuggableDocument document)
    {
        if (!_attached.Add(document))
            return;
        if (document.RoutineKey is { } key)
            document.Breakpoints = _breakpoints.GetBreakpoints(document.Connection, key);
        document.PropertyChanged += OnDocumentChanged;
        document.BreakpointEditRequested += OnBreakpointEditRequested;
        RefreshBreakpointList();
    }

    public void Detach(IDebuggableDocument document)
    {
        if (!_attached.Remove(document))
            return;
        document.PropertyChanged -= OnDocumentChanged;
        document.BreakpointEditRequested -= OnBreakpointEditRequested;
        _marked.Remove(document);
        RefreshBreakpointList();
    }

    private void OnBreakpointEditRequested(object? sender, (int Line, string Mode) request)
    {
        if (sender is not IDebuggableDocument document)
            return;
        var (landed, reason) = BreakpointResolver.Resolve(document.DebugBody, request.Line, document.DebugTarget?.Kind ?? PsqlRoutineKind.Procedure);
        if (landed is not { } targetLine)
        {
            if (reason is not null)
                Warn(reason);
            return;
        }

        var existing = document.Breakpoints.FirstOrDefault(b => b.Line == targetLine) ?? new Breakpoint(targetLine);
        if (request.Mode == "toggle-enabled")
        {
            document.SetBreakpoint(existing with { Enabled = !existing.Enabled });
            return;
        }

        var seed = request.Mode switch
        {
            "condition" => existing with { Condition = existing.Condition ?? string.Empty },
            "logpoint" => existing with { LogMessage = existing.LogMessage ?? string.Empty },
            _ => existing,
        };
        if (_dialogs.EditBreakpoint(seed, targetLine) is { } updated)
            document.SetBreakpoint(updated);
    }

    private void OnDocumentChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not IDebuggableDocument document)
            return;
        if (e.PropertyName is nameof(IDebuggableDocument.Breakpoints) or nameof(IDebuggableDocument.BreakpointLines))
        {
            if (document.RoutineKey is { } key)
                _breakpoints.SetBreakpoints(document.Connection, key, document.Breakpoints);
            ApplyBreakpoints();
            RefreshBreakpointList();
        }
        else if (e.PropertyName == nameof(IDebuggableDocument.RoutineKey) && document.RoutineKey is { } switchedKey)
        {
            document.Breakpoints = _breakpoints.GetBreakpoints(document.Connection, switchedKey);
            RefreshBreakpointList();
        }
        else if (e.PropertyName == "Name" && document.RoutineKey is { } created)
        {
            // A new routine got its name: the dots set before are kept under it.
            _breakpoints.SetBreakpoints(document.Connection, created, document.Breakpoints);
            RefreshBreakpointList();
        }
    }

    [RelayCommand]
    private void ToggleBreakpoint()
    {
        if (Host.ActiveDocument is not { } document)
            return;
        if (document.ToggleBreakpoint(document.CaretLine) is { } reason)
            Warn(reason);
    }

    // Tells the running session where its breakpoints are: the editor's breakpoints for the entry routine, the stored
    // breakpoints for every callee. A line with no statement moves down to the next one, as the dot does.
    private void ApplyBreakpoints()
    {
        if (_session is not { IsActive: true } session || _connection is not { } connection)
            return;

        var map = new Dictionary<int, Breakpoint>();
        foreach (var frame in session.Block.Frames)
        {
            var items = _entryDocument is { } entry && entry.RoutineKey == frame.Target.StoreKey
                ? entry.Breakpoints
                : _breakpoints.GetBreakpoints(connection, frame.Target.StoreKey);
            foreach (var bp in items)
            {
                if (!bp.Enabled)
                    continue;
                if (session.Block.Table.ForBreakpointAtLine(frame.Routine.Source, bp.Line) is { Routine.Length: 0 } found)
                    map[found.Id] = bp;
            }
        }
        session.SetBreakpoints(map);
    }

    private static string FrameStoreKey(FrameTemplate frame) => frame.Target.Kind switch
    {
        PsqlRoutineKind.Trigger => BreakpointStore.KeyOf("TRIGGER", frame.Target.Name),
        PsqlRoutineKind.Function => BreakpointStore.KeyOf("FUNCTION", frame.Target.Name, frame.Target.Package),
        _ => BreakpointStore.KeyOf("PROCEDURE", frame.Target.Name, frame.Target.Package),
    };

    // ---- Commands ----

    private bool CanStart() => CanStartHere;

    private bool CanContinue() => IsPaused;

    private bool CanStep() => IsPaused || CanStartHere;

    // F5: starts the run in the editor, or continues a paused one.
    [RelayCommand(CanExecute = nameof(CanStartOrContinue))]
    private Task StartOrContinue() => IsPaused ? ContinueAsync() : StartAsync(breakAtEntry: false);

    private bool CanStartOrContinue() => IsPaused || CanStartHere;

    [RelayCommand(CanExecute = nameof(CanContinue))]
    private Task Continue() => ContinueAsync();

    private Task ContinueAsync() => Command(s => s.ContinueAsync());

    // F11, F10, Shift+F11: step; with no run yet, F11 and F10 start one that pauses on the first statement.
    [RelayCommand(CanExecute = nameof(CanStep))]
    private Task StepInto() => IsPaused ? Command(s => s.StepAsync(StepKind.Into)) : StartAsync(breakAtEntry: true);

    [RelayCommand(CanExecute = nameof(CanStep))]
    private Task StepOver() => IsPaused ? Command(s => s.StepAsync(StepKind.Over)) : StartAsync(breakAtEntry: true);

    [RelayCommand(CanExecute = nameof(CanContinue))]
    private Task StepOut() => Command(s => s.StepAsync(StepKind.Out));

    // Ctrl+Shift+F11: moves the timeline one step back into the recorded trace.
    [RelayCommand(CanExecute = nameof(CanStepBack))]
    private void StepBack()
    {
        if (CanStepBack())
            TimelineStep--;
    }

    private bool CanStepBack() => CanBrowseHistory && _timelineStep > 1;

    // Restarts the run with the same inputs and overrides, stopping at the currently viewed step with live DB data.
    [RelayCommand(CanExecute = nameof(CanRerunToHere))]
    private Task RerunToHereAsync() => RerunToStepAsync(_timelineStep - 1, _overrides);

    private bool CanRerunToHere() => IsViewingPast && !IsRunning && _target is not null && _options is not null && _entryDocument is not null;

    // Right-click on a variable: re-runs with an overridden value at the current statement hit (plan section 7.9).
    [RelayCommand(CanExecute = nameof(CanBrowseHistory))]
    private async Task SetValueAsync(VariableRow? variable)
    {
        var row = variable ?? SelectedVariable;
        if (row is null || _session is not { } session || _target is null || _options is null || _entryDocument is null
            || SelectedFrame is not { } frame)
            return;

        var stepIndex = Math.Max(0, _timelineStep - 1);
        var snapshot = _viewedSnapshot ?? session.Trace.CurrentSnapshot();
        if (frame.Depth >= snapshot.Stack.Count)
            return;
        var frameState = snapshot.Stack[frame.Depth];
        var statementId = frameState.Statement;
        var info = frameState.Template.Variables.FirstOrDefault(v => v.Name == row.Name);
        if (info is null || statementId <= 0)
            return;

        var hitNumber = session.Trace.HitCountAtStep(stepIndex);
        var line = session.Block.Table.ById(statementId)?.Line ?? 0;
        if (_dialogs.PromptSetValue(row.Name, row.Type, row.Value, hitNumber, line) is not var (newText, isNull))
            return;

        string literal;
        try
        {
            literal = ExpressionEvaluator.BuildTypedLiteral(info.Type, newText, isNull);
        }
        catch (EvaluationException ex)
        {
            Warn(ex.Message);
            return;
        }

        var nextOverrides = _overrides
            .Where(o => !(o.StatementId == statementId && o.HitNumber == hitNumber && o.VariableName == info.Name))
            .Append(new ValueOverride(statementId, hitNumber, info.Name, literal))
            .ToList();
        await RerunToStepAsync(stepIndex, nextOverrides);
    }

    private async Task RerunToStepAsync(int targetStepIndex, List<ValueOverride> overrides)
    {
        if (_session is not { } previousSession || _target is not { } target || _options is null || _entryDocument is not { } document)
            return;

        var originalTrace = previousSession.Trace;
        var options = _options with { Overrides = overrides.Count > 0 ? overrides : null };
        var inputs = _inputs;
        await previousSession.StopAsync();

        _starting = true;
        _overrides = overrides;
        _viewedSnapshot = null;
        ClearRun();
        Write(string.Format(CultureInfo.CurrentCulture, Strings.Debug_Starting, target.Name));
        NotifyCommands();

        DebugSession? session = null;
        Exception? failure = null;
        try
        {
            session = await _service.StartAsync(document.Connection.Session, target, inputs, options);
        }
        catch (Exception ex) when (ex is PsqlSyntaxException or InstrumentationException or DebugStartException or CoreException or InvalidOperationException)
        {
            failure = ex;
        }
        finally
        {
            _starting = false;
            NotifyCommands();
        }

        if (session is null)
        {
            ReportStartFailure(document, failure!);
            return;
        }

        (_session, _entryDocument, _connection, _target, _inputs, _options) = (session, document, document.Connection, target, inputs, options);
        _lastGeneratedSql = session.Block.Sql;
        StartTimer();
        Mark(document);
        ApplyBreakpoints();
        if (targetStepIndex > 0)
            await Command(s => s.RunToStepIndexAsync(originalTrace.LiveStepsUpTo(targetStepIndex)));
        else
            await RefreshAsync();

        if (TraceComparison.FindFirstDivergence(originalTrace, session.Trace, targetStepIndex) is { } divergedStep)
            Warn(string.Format(CultureInfo.CurrentCulture, Strings.Debug_RerunDiverged, divergedStep));
    }

    // Ctrl+F10: runs to the statement at the caret of the editor in front (a breakpoint stops it earlier).
    [RelayCommand(CanExecute = nameof(CanContinue))]
    private Task RunToCursor()
    {
        if (_session is not { } session || _connection is null || Host.ActiveDocument is not { RoutineKey: { } key } document)
            return Task.CompletedTask;

        foreach (var frame in session.Block.Frames)
        {
            if (frame.Target.StoreKey != key)
                continue;
            if (session.Block.Table.ForBreakpointAtLine(frame.Routine.Source, document.CaretLine) is { Routine.Length: 0 } target)
                return Command(s => s.RunToStatementAsync(target.Id));
        }

        Warn(Strings.Debug_NoStatementBelow);
        return Task.CompletedTask;
    }

    [RelayCommand(CanExecute = nameof(CanPause))]
    private void Pause() => _session?.RequestPause();

    private bool CanPause() => IsRunning && _session is { State: DebugState.Running };

    [RelayCommand(CanExecute = nameof(CanStop))]
    private async Task Stop()
    {
        if (_session is not { } session)
            return;
        await session.StopAsync();
        await RefreshAsync();
    }

    private bool CanStop() => IsSessionActive;

    // Ctrl+Shift+F5: stops, then starts again with the same values and options.
    [RelayCommand(CanExecute = nameof(CanRestart))]
    private async Task Restart()
    {
        if (_target is null || _options is null || _connection is null || _entryDocument is not { } document)
            return;
        var (target, inputs, options, breakAtEntry) = (_target, _inputs, _options with { Overrides = null }, _breakAtEntry);
        _overrides = [];
        if (_session is not null)
        {
            await _session.StopAsync();
            await RefreshAsync();
        }
        await RunAsync(document, target, inputs, options, breakAtEntry);
    }

    private bool CanRestart() => _target is not null && !IsRunning;

    // ---- Starting ----

    private async Task StartAsync(bool breakAtEntry)
    {
        if (IsSessionActive || Host.ActiveDocument is not { } document)
            return;
        await document.PrepareDebugAsync();
        if (document.DebugTarget is not { } target)
        {
            Warn(document.WhyNotDebuggable ?? Strings.Debug_WhyNoBody);
            return;
        }

        var connection = document.Connection;
        if (connection.IsProduction && !_dialogs.Confirm(Strings.Debug_ProductionTitle, Strings.Debug_ProductionMessage))
            return;

        var key = document.RoutineKey ?? target.Name;
        var defaults = _settings.Current;
        var extraFindings = await CollectSchemaFindingsAsync(connection, target);
        var launch = new DebugLaunchViewModel(
            target, document.DiffersFromDatabase, connection.IsProduction,
            _remembered.GetValueOrDefault(key) ?? new DebugLaunchChoices(
                [], connection.IsProduction, defaults.DebugLockWaitSeconds, defaults.DebugContainAutonomous, defaults.DebugBreakOnHandled, BreakAtEntry: false),
            extraFindings);
        if (breakAtEntry)
            launch.BreakAtEntry = true;
        if (target.Kind == PsqlRoutineKind.Trigger && !target.IsDdlTrigger && target.Table is { } table)
        {
            launch.RowLoader = filter => LoadRowAsync(connection, table, filter);
            launch.DmlPlanner = sql => Triggers.TriggerFiringPlanner.PlanDmlAsync(connection.Session, sql);
        }
        if (!_dialogs.ShowDebugLaunch(launch))
            return;
        if (!launch.CanStart)
        {
            document.ShowProblem(launch.ProblemOffset);
            Warn(string.Format(CultureInfo.CurrentCulture, Strings.Debug_CannotRead, launch.Problem));
            return;
        }

        _remembered[key] = launch.ToChoices();
        var options = launch.ToOptions(new DebugSessionOptions(MaxEvents: defaults.DebugMaxEvents), defaults.DebugMaxValueLength, defaults.DebugT2BufferCap);
        await RunAsync(document, launch.ToTarget(), launch.ToInputs(), options, launch.BreakAtEntry);
    }

    // Best-effort schema-aware findings (plan section 9.3): active DB triggers, DML triggers on written tables, and
    // external/legacy UDF routines referenced by the routine.
    private static async Task<IReadOnlyList<DebugFinding>> CollectSchemaFindingsAsync(ActiveConnection connection, DebugTarget target)
    {
        var findings = new List<DebugFinding>();
        try
        {
            var triggers = await connection.Session.ListObjectsAsync(DatabaseObjectType.Trigger);
            var activeTriggers = triggers.Where(t => !t.Flags.Contains("inactive")).ToList();

            PsqlRoutine? parsed = null;
            try
            {
                parsed = PsqlParser.ParseBody(target.Body, target.Kind);
            }
            catch (PsqlSyntaxException)
            {
            }

            var insertTargets = new HashSet<string>(StringComparer.Ordinal);
            var writtenTables = parsed is null ? [] : SideEffectScanner.FindWrittenTables(parsed, insertTargets);
            foreach (var obj in activeTriggers)
            {
                if (string.IsNullOrEmpty(obj.Parent))
                {
                    var def = await connection.Session.DescribeTriggerAsync(obj.Name);
                    if (def.Kind == TriggerKind.Database && def.DatabaseEvent is "CONNECT" or "TRANSACTION START" or "TRANSACTION ROLLBACK")
                        findings.Add(new DebugFinding(SideEffectKind.DatabaseTrigger, 0,
                            string.Format(CultureInfo.CurrentCulture, Strings.Debug_FindingDbTrigger, def.Name, def.DatabaseEvent)));
                }
                else if (writtenTables.Contains(obj.Parent, StringComparer.Ordinal))
                {
                    findings.Add(new DebugFinding(SideEffectKind.TableTrigger, 0,
                        string.Format(CultureInfo.CurrentCulture, Strings.Debug_FindingTableTrigger, obj.Name, obj.Parent)));
                }
            }

            if (parsed is not null)
            {
                foreach (var name in insertTargets)
                {
                    try
                    {
                        var table = await connection.Session.DescribeTableAsync(name);
                        if (table.Columns.Any(c => c.Identity))
                            findings.Add(new DebugFinding(SideEffectKind.IdentityInsert, 0,
                                string.Format(CultureInfo.CurrentCulture, Strings.Debug_FindingIdentity, name)));
                    }
                    catch (CoreException)
                    {
                        // A view or inaccessible relation must not suppress the remaining checks.
                    }
                }

                var funcs = await connection.Session.ListObjectsAsync(DatabaseObjectType.Function);
                var legacy = funcs.Where(f => f.Flags.Contains("legacy UDF")).Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
                foreach (var call in PsqlExpressions.FindCalls(parsed.Source, parsed.Span))
                {
                    if (call.Qualifier is null && legacy.Contains(call.Name))
                    {
                        var line = parsed.Source.Lines.LineOf(call.Span.Start);
                        if (!findings.Any(f => f.Kind == SideEffectKind.ExternalRoutine && f.Message.Contains(call.Name, StringComparison.Ordinal)))
                            findings.Add(new DebugFinding(SideEffectKind.ExternalRoutine, line,
                                string.Format(CultureInfo.CurrentCulture, Strings.Debug_FindingExternalRoutine, call.Name, line)));
                    }
                }
            }
        }
        catch (CoreException)
        {
            // Minimal fakes or restricted metadata connections still launch cleanly.
        }
        return findings;
    }

    // The first row of the trigger's table that matches the WHERE text, as column -> text (NULL as null). A read on the
    // connection's own session; nothing is written.
    private static async Task<IReadOnlyDictionary<string, string?>?> LoadRowAsync(ActiveConnection connection, string table, string filter)
    {
        var result = await connection.Session.ExecuteAsync($"select first 1 * from {TableQuery.Quote(table)} where ({filter})");
        if (result.Rows.Count == 0)
            return null;
        var row = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (var i = 0; i < result.Columns.Count; i++)
            row[result.Columns[i].Name] = RowText(result.Rows[0][i]);
        return row;
    }

    private static string? RowText(object? value) => value switch
    {
        null or byte[] => null,
        bool b => b ? "true" : "false",
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss.ffff", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm:ss.ffff", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    private async Task RunAsync(IDebuggableDocument document, DebugTarget target, IReadOnlyList<DebugInput> inputs, DebugLaunchOptions options, bool breakAtEntry)
    {
        _starting = true;
        ClearRun();
        Write(string.Format(CultureInfo.CurrentCulture, Strings.Debug_Starting, target.Name));
        StatusText = string.Format(CultureInfo.CurrentCulture, Strings.Debug_StatusStarting, target.Name);
        NotifyCommands();

        DebugSession? session = null;
        Exception? failure = null;
        try
        {
            session = await _service.StartAsync(document.Connection.Session, target, inputs, options);
        }
        catch (Exception ex) when (ex is PsqlSyntaxException or InstrumentationException or DebugStartException or CoreException or InvalidOperationException)
        {
            failure = ex;
        }
        finally
        {
            _starting = false;
            NotifyCommands();
        }

        if (session is null)
        {
            ReportStartFailure(document, failure!);
            return;
        }

        (_session, _entryDocument, _connection, _target, _inputs, _options, _breakAtEntry) = (session, document, document.Connection, target, inputs, options, breakAtEntry);
        _lastGeneratedSql = session.Block.Sql;
        StartTimer();
        Mark(document);
        ApplyBreakpoints();
        if (!breakAtEntry)
            await Command(s => s.ContinueAsync());
        else
            await RefreshAsync();
        Show();
    }

    private void ReportStartFailure(IDebuggableDocument document, Exception ex)
    {
        _session = null;
        var message = ex switch
        {
            PsqlSyntaxException syntax => string.Format(CultureInfo.CurrentCulture, Strings.Debug_CannotRead, syntax.Message),
            _ => ex.Message,
        };
        switch (ex)
        {
            case PsqlSyntaxException syntax:
                document.ShowProblem(syntax.Offset);
                break;
            case DebugStartException { ErrorSource: { } source } start when source.Text == document.DebugBody:
                document.ShowProblem(start.Offset);
                break;
            case DebugStartException { GeneratedSql: { } generated }:
                _lastGeneratedSql = generated;
                break;
        }

        Warn(message);
        if (ex is DebugStartException { InnerException: CoreException startCore } && DebugErrorExplainer.Explain(startCore) is { } startHint)
            Write(startHint);
        else if (ex is CoreException core && DebugErrorExplainer.Explain(core) is { } hint)
            Write(hint);
        StatusText = Strings.Debug_StatusFailedToStart;
        NotifyCommands();
    }

    // Runs one command of the session and shows where it stopped.
    private async Task Command(Func<DebugSession, Task> run)
    {
        if (_session is not { } session)
            return;
        IsRunning = true;
        StatusText = Strings.Debug_StatusRunning;
        NotifyCommands();
        try
        {
            await run(session);
        }
        catch (InvalidOperationException)
        {
            // The session was stopped while the command waited for its turn: the refresh below says so.
        }
        finally
        {
            IsRunning = false;
        }
        await RefreshAsync();
    }

    // ---- Showing the run ----

    private void ShowLiveStep(DebugTrace trace)
    {
        _viewedSnapshot = null;
        _syncingTimeline = true;
        try
        {
            TimelineMax = trace.StepCount;
            TimelineStep = trace.StepCount;
            OnPropertyChanged(nameof(IsRingBuffer));
            OnPropertyChanged(nameof(TimelineText));
        }
        finally
        {
            _syncingTimeline = false;
        }
    }

    private async Task RefreshAsync()
    {
        if (_session is not { } session)
        {
            NotifyCommands();
            return;
        }

        var trace = session.Trace;
        ShowLiveStep(trace);
        TakeSnapshot(session);
        LogNewEvents(session);
        _refreshing = true;
        try
        {
            ShowStack(trace);
        }
        finally
        {
            _refreshing = false;
        }
        ShowResults(trace);
        await EvaluateWatchesAsync();

        var depth = trace.Stack.Count - 1;
        if (session.IsActive)
            await MarkEditorsAsync(session, depth != _shownDepth);
        else
            ClearMarks();
        _shownDepth = depth;

        StatusText = session.State switch
        {
            DebugState.Paused => string.Format(CultureInfo.CurrentCulture, Strings.Debug_StatusPaused, LineText(session)),
            DebugState.Ended => Strings.Debug_StatusEnded,
            DebugState.EndedWithError => Strings.Debug_StatusEndedWithError,
            DebugState.Stopped or DebugState.Stopping => Strings.Debug_StatusStopped,
            _ => Strings.Debug_StatusRunning,
        };

        if (session.State is DebugState.Ended or DebugState.EndedWithError or DebugState.Stopped)
        {
            StopTimer();
            WriteEnd(session);
        }
        else if (session.State == DebugState.Paused)
        {
            _pausedSince = _clock.GetUtcNow();
            if (session.PauseReason == PauseCause.TraceBudget && !session.Trace.IsRingBuffer)
            {
                var mb = Math.Max(1, session.Trace.EstimatedBytes / (1024 * 1024));
                var choice = _dialogs.Choose(
                    Strings.Debug_BudgetTitle,
                    string.Format(CultureInfo.CurrentCulture, Strings.Debug_BudgetPrompt, session.Trace.Events.Count, mb),
                    new DialogChoice(Strings.Debug_BudgetContinueNoHistory, DialogChoiceKind.Primary),
                    new DialogChoice(Strings.Debug_BudgetStop));
                if (choice == 0)
                {
                    session.SwitchToRingBuffer();
                    ShowLiveStep(trace);
                    Write(Strings.Debug_BudgetRingBufferNotice);
                    await Command(s => s.ContinueAsync());
                    return;
                }
                if (choice == 1)
                {
                    await StopAsync();
                    return;
                }
            }
        }
        else
        {
            _pausedSince = null;
        }
        NotifyCommands();
    }

    private string LineText(DebugSession session)
    {
        var frame = session.Trace.Stack[^1];
        var line = session.Block.Table.ById(frame.Statement)?.Line ?? 0;
        return string.Format(CultureInfo.CurrentCulture, Strings.Debug_AtLine, frame.Template.Target.QualifiedName, line);
    }

    private void ShowStack(DebugTrace trace)
    {
        ShowStack(_viewedSnapshot?.Stack ?? trace.Stack);
    }

    private void ShowStack(IReadOnlyList<FrameState> stack)
    {
        var table = _session!.Block.Table;
        CallStack.Clear();
        for (var depth = stack.Count - 1; depth >= 0; depth--)
        {
            var frame = stack[depth];
            var label = frame.Template.Target.QualifiedName + (frame.IsRecorded ? " " + Strings.Debug_RecordedTag : string.Empty);
            CallStack.Add(new StackRow(depth, label, table.ById(frame.Statement)?.Line ?? 0, depth == stack.Count - 1));
        }
        SelectedFrame = CallStack.FirstOrDefault();
        ShowVariables();
    }

    // The variables of the frame chosen in the call stack, with the ones that changed since the last pause marked.
    private void ShowVariables()
    {
        Variables.Clear();
        if (_session is not { } session || SelectedFrame is not { } selected)
            return;

        var snapshot = _viewedSnapshot;
        var stack = snapshot?.Stack ?? session.Trace.Stack;
        if (selected.Depth >= stack.Count)
            return;

        foreach (var variable in stack[selected.Depth].Template.Variables)
        {
            var key = (selected.Depth, variable.Index);
            var shown = snapshot is not null
                ? snapshot.ValueOf(selected.Depth, variable.Index).Display()
                : _currentValues.TryGetValue(key, out var now) ? now : session.Trace.ValueOf(selected.Depth, variable.Index).Display();
            var changed = snapshot is null && _previousValues.TryGetValue(key, out var before) && before != shown;
            Variables.Add(new VariableRow(variable.Name, variable.Type.Display, shown, changed, variable.Role));
        }
    }

    private async Task ShowViewedStepAsync()
    {
        if (_session is not { } session)
            return;
        _viewedSnapshot = IsViewingPast ? session.Trace.StateAtStep(_timelineStep - 1) : null;
        var stack = _viewedSnapshot?.Stack ?? session.Trace.Stack;
        _refreshing = true;
        try
        {
            ShowStack(stack);
        }
        finally
        {
            _refreshing = false;
        }
        await EvaluateWatchesAsync();
        if (session.IsActive)
            await MarkEditorsAsync(session, depthChanged: false, stackOverride: stack);
    }

    // The values of every live frame now; the ones of the pause before become the reference for "changed".
    private void TakeSnapshot(DebugSession session)
    {
        _previousValues = _currentValues;
        _currentValues = [];
        for (var depth = 0; depth < session.Trace.Stack.Count; depth++)
        {
            foreach (var variable in session.Trace.Stack[depth].Template.Variables)
                _currentValues[(depth, variable.Index)] = session.Trace.ValueOf(depth, variable.Index).Display();
        }
    }

    private void ShowResults(DebugTrace trace)
    {
        var outputs = trace.Stack[0].Template.Outputs.ToList();
        for (var i = Results.Count; i < trace.Results.Count; i++)
        {
            Results.Add(string.Join(", ", outputs.Zip(trace.Results[i], (o, v) => $"{o.Name} = {v.Display()}")));
        }

        // A routine that returns its outputs once (not a selectable procedure) shows them when it ends: for a trigger,
        // the NEW values it leaves.
        if (trace.Results.Count == 0 && Results.Count == 0 && trace.FinalOutputs is { Count: > 0 } final)
            Results.Add(string.Join(", ", outputs.Zip(final, (o, v) => $"{o.Name} = {v.Display()}")));
    }

    private void LogNewEvents(DebugSession session)
    {
        var events = session.Trace.Events;
        var table = session.Block.Table;
        for (; _loggedEvents < events.Count; _loggedEvents++)
        {
            var e = events[_loggedEvents];
            var line = table.ById(e.Statement)?.Line ?? 0;
            switch (e.Kind)
            {
                case TraceKind.Handler:
                    Write(string.Format(CultureInfo.CurrentCulture, Strings.Debug_Handled, e.Length, e.Text, line));
                    break;
                case TraceKind.CallUninstrumented when !string.IsNullOrEmpty(e.Text):
                    Write(e.Statement == 0
                        ? e.Text
                        : string.Format(CultureInfo.CurrentCulture, Strings.Debug_NotSteppedInto, e.Text, line));
                    break;
            }
        }

        var messages = session.Messages;
        for (; _loggedMessages < messages.Count; _loggedMessages++)
            Write(messages[_loggedMessages].Text);

        if (session.Trace.RecordingTruncated && !_truncationLogged)
        {
            _truncationLogged = true;
            Write(Strings.Debug_RecordingTruncated);
        }
    }

    private void WriteEnd(DebugSession session)
    {
        if (_endWritten)
            return;
        _endWritten = true;
        switch (session.State)
        {
            case DebugState.Ended:
                Write(Strings.Debug_LogEnded);
                break;
            case DebugState.EndedWithError:
                var line = session.Block.Table.ById(session.Trace.CurrentStatement)?.Line ?? 0;
                Write(string.Format(CultureInfo.CurrentCulture, Strings.Debug_LogError, session.Error?.Message, line));
                if (DebugErrorExplainer.Explain(session.Error) is { } explanation)
                    Write(explanation);
                break;
            default:
                Write(Strings.Debug_LogStopped);
                break;
        }
    }

    private bool _endWritten;
    private bool _refreshing;
    private Task _watching = Task.CompletedTask;

    // ---- Marking the editors ----

    // Gives every editor a frame is in its marks: the current statement in the top frame's, the waiting statements of
    // the callers in theirs. A callee's editor opens (and comes to the front) when the run steps into it.
    private async Task MarkEditorsAsync(DebugSession session, bool depthChanged, IReadOnlyList<FrameState>? stackOverride = null)
    {
        if (_connection is not { } connection || _entryDocument is not { } entry)
            return;

        var stack = stackOverride ?? session.Trace.Stack;
        var table = session.Block.Table;
        var top = stack.Count - 1;
        var perDocument = new Dictionary<IDebuggableDocument, (TextSpan? Current, List<TextSpan> Callers)>();
        IDebuggableDocument? topDocument = null;

        // Open/switch the top callee frame's document BEFORE collecting spans so a Package viewer switching routines
        // never mixes the caller's spans with the callee's text. When returning to frame 0 from a callee, bring it forward.
        IDebuggableDocument? shownTop = null;
        if (depthChanged && (top > 0 || _shownDepth > 0))
        {
            var topTarget = stack[top].Template.Target;
            shownTop = await Host.ShowAsync(connection, topTarget.Kind, topTarget.Package, topTarget.Name);
        }

        for (var depth = 0; depth <= top; depth++)
        {
            var frame = stack[depth];
            var target = frame.Template.Target;
            var document = depth == top && shownTop is not null
                ? shownTop
                : depth == 0 && entry.RoutineKey == target.StoreKey
                    ? entry
                    : Host.Find(connection, target.StoreKey);
            if (document is null)
                continue;

            // An editor whose text is not what the run cloned has other line numbers: show nothing there.
            if (document.DebugBody != frame.Template.Routine.Source.Text)
            {
                if (depth == top && depthChanged)
                    Write(string.Format(CultureInfo.CurrentCulture, Strings.Debug_EditorDiffers, frame.Template.Name));
                continue;
            }

            if (!perDocument.TryGetValue(document, out var marks))
                perDocument[document] = marks = (null, []);
            var span = table.ById(frame.Statement)?.Span;
            if (depth == top)
            {
                marks.Current = span;
                topDocument = document;
            }
            else if (span is { } waiting)
            {
                marks.Callers.Add(waiting);
            }
            perDocument[document] = marks;
        }

        foreach (var document in _marked.Where(d => !perDocument.ContainsKey(d)).ToList())
            Unmark(document);
        foreach (var (document, marks) in perDocument)
        {
            Mark(document);
            document.Presentation = new DebugPresentation(marks.Current, marks.Callers);
        }

        if (topDocument is not null && top >= 0 && table.ById(stack[top].Statement) is { } current)
            topDocument.Reveal(current.Span.Start);
    }

    private void Mark(IDebuggableDocument document)
    {
        if (!_marked.Add(document))
            return;
        document.ValueLookup = name => LookUp(document, name);
        document.Presentation ??= new DebugPresentation(null, []);
    }

    private void Unmark(IDebuggableDocument document)
    {
        _marked.Remove(document);
        document.Presentation = null;
        document.ValueLookup = null;
    }

    private void ClearMarks()
    {
        foreach (var document in _marked.ToList())
            Unmark(document);
    }

    // The value of a variable by name in the innermost frame that runs this editor's routine (the editor's hover).
    private string? LookUp(IDebuggableDocument document, string name)
    {
        if (_session is not { State: DebugState.Paused } session)
            return null;
        var trace = session.Trace;
        for (var depth = trace.Stack.Count - 1; depth >= 0; depth--)
        {
            var template = trace.Stack[depth].Template;
            if (template.Target.StoreKey != document.RoutineKey)
                continue;
            var variable = template.Variables.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
            return variable is null ? null : trace.ValueOf(depth, variable.Index).Display();
        }
        return null;
    }

    private void ClearRun()
    {
        foreach (var watch in Watches)
            watch.Value = string.Empty;
        ClearMarks();
        Variables.Clear();
        CallStack.Clear();
        Results.Clear();
        Log.Clear();
        _previousValues = [];
        _currentValues = [];
        ContextVariables.Clear();
        _viewedSnapshot = null;
        _syncingTimeline = true;
        try
        {
            TimelineMax = 0;
            TimelineStep = 0;
        }
        finally
        {
            _syncingTimeline = false;
        }
        _loggedEvents = 0;
        _loggedMessages = 0;
        _truncationLogged = false;
        _shownDepth = -1;
        _endWritten = false;
        StopTimer();
        _session = null;
    }

    private void Write(string line) => Log.Add($"[{DateTime.Now:HH:mm:ss}] {line}");

    // A reason the user needs (why a run cannot start, where a breakpoint went): written, and the panel is brought up
    // without taking the focus from the editor, so F5 on a routine that cannot be debugged does not look like nothing.
    private void Warn(string line)
    {
        IsVisible = true;
        Write(line);
    }

    private void NotifyCommands()
    {
        OnPropertyChanged(nameof(IsSessionActive));
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(CanBrowseHistory));
        SetValueCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanStartHere));
        StartOrContinueCommand.NotifyCanExecuteChanged();
        ContinueCommand.NotifyCanExecuteChanged();
        StepIntoCommand.NotifyCanExecuteChanged();
        StepOverCommand.NotifyCanExecuteChanged();
        StepOutCommand.NotifyCanExecuteChanged();
        StepBackCommand.NotifyCanExecuteChanged();
        RerunToHereCommand.NotifyCanExecuteChanged();
        RunToCursorCommand.NotifyCanExecuteChanged();
        PauseCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        RestartCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasGeneratedSql));
        ShowGeneratedSqlCommand.NotifyCanExecuteChanged();
    }

    private void StartTimer()
    {
        StopTimer();
        _sessionStartedAt = _clock.GetUtcNow();
        _pausedSince = null;
        ElapsedText = "00:00";
        _syncContext = SynchronizationContext.Current;
        _timer = _clock.CreateTimer(_ => OnTimerTick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    private void StopTimer()
    {
        _timer?.Dispose();
        _timer = null;
        _sessionStartedAt = null;
        _pausedSince = null;
        ElapsedText = string.Empty;
    }

    private void OnTimerTick()
    {
        void Tick()
        {
            if (_sessionStartedAt is not { } started || _session is not { IsActive: true } session)
                return;
            var elapsed = _clock.GetUtcNow() - started;
            ElapsedText = elapsed.TotalHours >= 1
                ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
                : $"{elapsed.Minutes:00}:{elapsed.Seconds:00}";

            var idleLimit = _settings.Current.DebugAutoStopIdleMinutes;
            if (idleLimit > 0 && session.State == DebugState.Paused && _pausedSince is { } pausedAt
                && (_clock.GetUtcNow() - pausedAt).TotalMinutes >= idleLimit)
            {
                _pausedSince = null;
                Write(string.Format(CultureInfo.CurrentCulture, Strings.Debug_AutoStoppedIdle, idleLimit));
                _ = StopAsync();
            }
        }

        if (_syncContext is { } ctx && SynchronizationContext.Current != ctx)
            ctx.Post(_ => Tick(), null);
        else
            Tick();
    }

    // ---- Closing things down ----

    // Whether closing this editor needs the active debug session stopped first.
    public bool NeedsStopToClose(IDebuggableDocument document) =>
        IsSessionActive && ReferenceEquals(document, _entryDocument);

    // Asks whether the active debug run may be stopped so this editor can close (does NOT stop it yet).
    public bool ConfirmStopForClose(IDebuggableDocument document) =>
        !NeedsStopToClose(document) || _dialogs.Confirm(Strings.Debug_StopTitle, Strings.Debug_StopMessage);

    // Asks whether the active debug run on this connection may be stopped so it can disconnect (does NOT stop it yet).
    public bool ConfirmStopForDisconnect(ActiveConnection connection) =>
        !IsDebugging(connection) || _dialogs.Confirm(Strings.Debug_StopTitle, Strings.Debug_StopOnDisconnectMessage);

    // Asks whether the active debug run may be stopped so FireStudio can exit (does NOT stop it yet).
    public bool ConfirmStopForExit() =>
        !IsSessionActive || _dialogs.Confirm(Strings.Debug_StopTitle, Strings.Debug_StopOnExitMessage);

    // Whether closing this editor may go on: when the session runs through it, asks to stop the run first. False keeps
    // the editor open.
    public async Task<bool> ConfirmCloseAsync(IDebuggableDocument document)
    {
        if (!ConfirmStopForClose(document))
            return false;
        if (NeedsStopToClose(document))
            await StopAsync();
        return true;
    }

    // Stops the run and rolls it back (the connection is going away, the app is closing, or the user asked).
    public async Task StopAsync()
    {
        if (_session is null)
            return;
        await _session.StopAsync();
        await RefreshAsync();
    }

    // Asked before a database is disconnected: when a debug run is open on it, stops it (after asking). False keeps the
    // database connected.
    public async Task<bool> ConfirmDisconnectAsync(ActiveConnection connection)
    {
        if (!ConfirmStopForDisconnect(connection))
            return false;
        if (IsDebugging(connection))
            await StopAsync();
        return true;
    }

    // Whether this connection has a debug run: its disconnect stops it.
    public bool IsDebugging(ActiveConnection connection) => IsSessionActive && ReferenceEquals(_connection, connection);

    public void Dispose()
    {
        StopTimer();
        ClearMarks();
        _service.Dispose();
        _session = null;
    }
}
