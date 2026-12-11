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

    Task<IDebuggableDocument?> ShowAsync(ActiveConnection connection, string routineName);
}

public sealed record VariableRow(string Name, string Type, string Value, bool Changed, VariableRole Role);

public sealed record StackRow(int Depth, string Routine, int Line, bool IsCurrent);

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
    private int _shownDepth = -1;
    private bool _starting;

    public DebuggerViewModel(DebuggerService service, IDialogService dialogs, BreakpointStore breakpoints, SettingsStore settings)
        : base("debug", Strings.Debug_Title, ToolLocation.Bottom)
    {
        _service = service;
        _dialogs = dialogs;
        _breakpoints = breakpoints;
        _settings = settings;
        // Out of the way until a run starts.
        IsVisible = false;
    }

    // Where the editors are. The shell sets itself here (it needs this panel, so it cannot be a constructor argument).
    public IDebugDocumentHost Host { get; set; } = new NoDocuments();

    private sealed class NoDocuments : IDebugDocumentHost
    {
        public IDebuggableDocument? ActiveDocument => null;

        public IDebuggableDocument? Find(ActiveConnection connection, string routineKey) => null;

        public Task<IDebuggableDocument?> ShowAsync(ActiveConnection connection, string routineName) => Task.FromResult<IDebuggableDocument?>(null);
    }

    public ObservableCollection<VariableRow> Variables { get; } = [];

    public ObservableCollection<StackRow> CallStack { get; } = [];

    public ObservableCollection<string> Log { get; } = [];

    // The rows the routine's SUSPEND statements gave, one line each.
    public ObservableCollection<string> Results { get; } = [];

    // The expressions watched; they stay across runs and are evaluated at every pause, in the frame selected in the stack.
    public ObservableCollection<WatchRow> Watches { get; } = [];

    [ObservableProperty]
    public partial string NewWatch { get; set; } = string.Empty;

    [ObservableProperty]
    public partial StackRow? SelectedFrame { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = Strings.Debug_StatusIdle;

    // A command is waiting for the run (it can be paused or stopped meanwhile).
    [ObservableProperty]
    public partial bool IsRunning { get; private set; }

    public DebugSession? Session => _session;

    public bool IsSessionActive => _session is { IsActive: true } || _starting;

    public bool IsPaused => !IsRunning && _session is { State: DebugState.Paused };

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

    // Every watch at the step of the selected frame; an expression that fails shows the reason in its row.
    private Task EvaluateWatchesAsync() => _watching = EvaluateAfter(_watching);

    private async Task EvaluateAfter(Task previous)
    {
        await previous;
        var session = _session;
        var depth = SelectedFrame?.Depth ?? -1;
        var canEvaluate = session is { State: DebugState.Paused } && depth >= 0 && depth < session.Trace.Stack.Count;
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
                row.Value = await ExpressionEvaluator.EvaluateAsync(session!, depth, row.Expression);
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

    // Brings an editor under the debugger: its breakpoint lines come from the store and its changes go back to it.
    public void Attach(IDebuggableDocument document)
    {
        if (!_attached.Add(document))
            return;
        if (document.RoutineKey is { } key)
            document.BreakpointLines = _breakpoints.Get(document.Connection, key);
        document.PropertyChanged += OnDocumentChanged;
    }

    public void Detach(IDebuggableDocument document)
    {
        if (!_attached.Remove(document))
            return;
        document.PropertyChanged -= OnDocumentChanged;
        _marked.Remove(document);
    }

    private void OnDocumentChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not IDebuggableDocument document)
            return;
        if (e.PropertyName == nameof(IDebuggableDocument.BreakpointLines))
        {
            if (document.RoutineKey is { } key)
                _breakpoints.Set(document.Connection, key, document.BreakpointLines);
            ApplyBreakpoints();
        }
        else if (e.PropertyName == "Name" && document.RoutineKey is { } created)
        {
            // A new routine got its name: the dots set before are kept under it.
            _breakpoints.Set(document.Connection, created, document.BreakpointLines);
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

    // Tells the running session where its breakpoints are: the editor's lines for the entry routine, the stored lines
    // for every callee. A line with no statement moves down to the next one, as the dot does.
    private void ApplyBreakpoints()
    {
        if (_session is not { IsActive: true } session || _connection is not { } connection)
            return;

        var ids = new List<int>();
        foreach (var frame in session.Block.Frames)
        {
            var lines = frame.Id == 0 && _entryDocument is { } entry
                ? entry.BreakpointLines
                : _breakpoints.Get(connection, BreakpointStore.KeyOf("PROCEDURE", frame.Name));
            foreach (var line in lines)
            {
                if (session.Block.Table.ForBreakpointAtLine(frame.Routine.Source, line) is { Routine.Length: 0 } found)
                    ids.Add(found.Id);
            }
        }
        session.SetBreakpoints(ids);
    }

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

    // Ctrl+F10: runs to the statement at the caret of the editor in front (a breakpoint stops it earlier).
    [RelayCommand(CanExecute = nameof(CanContinue))]
    private Task RunToCursor()
    {
        if (_session is not { } session || _connection is null || Host.ActiveDocument is not { RoutineKey: { } key } document)
            return Task.CompletedTask;

        foreach (var frame in session.Block.Frames)
        {
            if (BreakpointStore.KeyOf("PROCEDURE", frame.Name) != key)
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
        var (target, inputs, options, breakAtEntry) = (_target, _inputs, _options, _breakAtEntry);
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
        var launch = new DebugLaunchViewModel(
            target, document.DiffersFromDatabase, connection.IsProduction,
            _remembered.GetValueOrDefault(key) ?? new DebugLaunchChoices(
                [], connection.IsProduction, defaults.DebugLockWaitSeconds, defaults.DebugContainAutonomous, defaults.DebugBreakOnHandled, BreakAtEntry: false));
        if (breakAtEntry)
            launch.BreakAtEntry = true;
        if (target.Kind == PsqlRoutineKind.Trigger && target.Table is { } table)
            launch.RowLoader = filter => LoadRowAsync(connection, table, filter);
        if (!_dialogs.ShowDebugLaunch(launch))
            return;
        if (!launch.CanStart)
        {
            document.ShowProblem(launch.ProblemOffset);
            Warn(string.Format(CultureInfo.CurrentCulture, Strings.Debug_CannotRead, launch.Problem));
            return;
        }

        _remembered[key] = launch.ToChoices();
        var options = launch.ToOptions(new DebugSessionOptions(MaxEvents: defaults.DebugMaxEvents), defaults.DebugMaxValueLength);
        await RunAsync(document, launch.ToTarget(), launch.ToInputs(), options, launch.BreakAtEntry);
    }

    // The first row of the trigger's table that matches the WHERE text, as column -> text (NULL as null). A read on the
    // connection's own session; nothing is written.
    private static async Task<IReadOnlyDictionary<string, string?>?> LoadRowAsync(ActiveConnection connection, string table, string filter)
    {
        var result = await connection.Session.ExecuteAsync($"select first 1 * from \"{table.Replace("\"", "\"\"")}\" where ({filter})");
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
        }

        Warn(message);
        StatusText = Strings.Debug_StatusFailedToStart;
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

    private async Task RefreshAsync()
    {
        if (_session is not { } session)
        {
            NotifyCommands();
            return;
        }

        var trace = session.Trace;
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
            WriteEnd(session);
        NotifyCommands();
    }

    private string LineText(DebugSession session)
    {
        var frame = session.Trace.Stack[^1];
        var line = session.Block.Table.ById(frame.Statement)?.Line ?? 0;
        return string.Format(CultureInfo.CurrentCulture, Strings.Debug_AtLine, frame.Template.Name, line);
    }

    private void ShowStack(DebugTrace trace)
    {
        var table = _session!.Block.Table;
        CallStack.Clear();
        for (var depth = trace.Stack.Count - 1; depth >= 0; depth--)
        {
            var frame = trace.Stack[depth];
            CallStack.Add(new StackRow(depth, frame.Template.Name, table.ById(frame.Statement)?.Line ?? 0, depth == trace.Stack.Count - 1));
        }
        SelectedFrame = CallStack.FirstOrDefault();
        ShowVariables();
    }

    // The variables of the frame chosen in the call stack, with the ones that changed since the last pause marked.
    private void ShowVariables()
    {
        Variables.Clear();
        if (_session is not { } session || SelectedFrame is not { } selected || selected.Depth >= session.Trace.Stack.Count)
            return;

        var trace = session.Trace;
        foreach (var variable in trace.Stack[selected.Depth].Template.Variables)
        {
            var key = (selected.Depth, variable.Index);
            var shown = _currentValues.TryGetValue(key, out var now) ? now : trace.ValueOf(selected.Depth, variable.Index).Display();
            var changed = _previousValues.TryGetValue(key, out var before) && before != shown;
            Variables.Add(new VariableRow(variable.Name, variable.Type.Display, shown, changed, variable.Role));
        }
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
                    Write(string.Format(CultureInfo.CurrentCulture, Strings.Debug_NotSteppedInto, e.Text, line));
                    break;
            }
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
    private async Task MarkEditorsAsync(DebugSession session, bool depthChanged)
    {
        if (_connection is not { } connection || _entryDocument is not { } entry)
            return;

        var trace = session.Trace;
        var table = session.Block.Table;
        var top = trace.Stack.Count - 1;
        var perDocument = new Dictionary<IDebuggableDocument, (TextSpan? Current, List<TextSpan> Callers)>();
        IDebuggableDocument? topDocument = null;

        for (var depth = 0; depth <= top; depth++)
        {
            var frame = trace.Stack[depth];
            // The frame the run is in comes to the front when it changed (an editor that is not open yet opens).
            var shown = depth == top && depthChanged ? await Host.ShowAsync(connection, frame.Template.Name) : null;
            var document = depth == 0
                ? entry
                : shown ?? Host.Find(connection, BreakpointStore.KeyOf("PROCEDURE", frame.Template.Name));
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

        if (topDocument is not null && table.ById(trace.CurrentStatement) is { } current)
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
            if (BreakpointStore.KeyOf("PROCEDURE", template.Name) != document.RoutineKey)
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
        _loggedEvents = 0;
        _shownDepth = -1;
        _endWritten = false;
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
        OnPropertyChanged(nameof(CanStartHere));
        StartOrContinueCommand.NotifyCanExecuteChanged();
        ContinueCommand.NotifyCanExecuteChanged();
        StepIntoCommand.NotifyCanExecuteChanged();
        StepOverCommand.NotifyCanExecuteChanged();
        StepOutCommand.NotifyCanExecuteChanged();
        RunToCursorCommand.NotifyCanExecuteChanged();
        PauseCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        RestartCommand.NotifyCanExecuteChanged();
    }

    // ---- Closing things down ----

    // Whether closing this editor may go on: when the session runs through it, asks to stop the run first. False keeps
    // the editor open.
    public async Task<bool> ConfirmCloseAsync(IDebuggableDocument document)
    {
        if (!IsSessionActive || !ReferenceEquals(document, _entryDocument))
            return true;
        if (!_dialogs.Confirm(Strings.Debug_StopTitle, Strings.Debug_StopMessage))
            return false;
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
        if (!IsDebugging(connection))
            return true;
        if (!_dialogs.Confirm(Strings.Debug_StopTitle, Strings.Debug_StopOnDisconnectMessage))
            return false;
        await StopAsync();
        return true;
    }

    // Whether this connection has a debug run: its disconnect stops it.
    public bool IsDebugging(ActiveConnection connection) => IsSessionActive && ReferenceEquals(_connection, connection);

    public void Dispose()
    {
        ClearMarks();
        _service.Dispose();
        _session = null;
    }
}
