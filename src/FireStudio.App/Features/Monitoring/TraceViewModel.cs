using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.Maintenance;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Monitoring;

// One event of a trace session. Raw is the text Firebird printed, shown as it is, so an event the parser
// does not understand still reads fine.
public sealed record TraceEvent(string Time, string Kind, string Summary, long? Milliseconds, string Raw);

// A live Firebird trace of one database, started through the Services Manager and stopped by ending the
// utility. Events are kept in a bounded list; nothing from a trace is written to the application log.
public sealed partial class TraceViewModel : DocumentViewModel, IDatabaseDocument, IStoppableDocument
{
    internal const int MaxEvents = 2000;

    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d+)\s+\(\d+:[0-9A-Fa-f]+\)\s+(\S+)\s*$")]
    private static partial Regex EventHeader();

    [GeneratedRegex(@"Trace session ID (\d+) started")]
    private static partial Regex SessionStarted();

    [GeneratedRegex(@"^\s*(\d+) ms")]
    private static partial Regex Duration();

    private readonly object _gate = new();
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private readonly List<TraceEvent> _all = [];
    private readonly List<string> _pending = [];
    private readonly Timer _idle;
    private CancellationTokenSource? _run;
    private Task? _task;
    private string? _lastLine;
    // The event being read is shown as soon as the output goes quiet, then updated if more of it arrives.
    private int _publishedLineCount;
    private bool _shownInView;
    private int _captured;
    private bool _disposed;

    public TraceViewModel(ActiveConnection connection, string databaseName)
        : base(ContentIdFor(connection), string.Format(CultureInfo.CurrentCulture, Strings.Trace_Tab, databaseName))
    {
        Connection = connection;
        // An event ends when the next one starts, so the last of a burst is shown once the output goes quiet.
        _idle = new Timer(_ => Run(Flush));
    }

    public static string ContentIdFor(ActiveConnection connection) => $"database.trace:{connection.Id}";
    public ActiveConnection Connection { get; }
    public bool HasChanges => false;

    // The events matching the filter, oldest first.
    public ObservableCollection<TraceEvent> Events { get; } = [];

    // Events captured so far, readable from any thread.
    public int CapturedCount => Volatile.Read(ref _captured);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand))]
    public partial bool IsRunning { get; private set; }

    [ObservableProperty]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial string? Error { get; private set; }

    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial TraceEvent? SelectedEvent { get; set; }

    partial void OnFilterChanged(string value)
    {
        lock (_gate)
        {
            Events.Clear();
            foreach (var traceEvent in _all.Where(Matches))
                Events.Add(traceEvent);
            _shownInView = _publishedLineCount > 0 && Events.Count > 0 && ReferenceEquals(Events[^1], _all[^1]);
        }
    }

    private bool CanStart() => !IsRunning && !_disposed;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task StartAsync() => _task = RunSessionAsync();

    private async Task RunSessionAsync()
    {
        using var run = new CancellationTokenSource();
        _run = run;
        IsRunning = true;
        Error = null;
        Status = Strings.Trace_Starting;
        string? config = null;
        try
        {
            var path = Convert.ToString((await Connection.Session.ExecuteAsync(
                "select mon$database_name from mon$database", cancellationToken: run.Token)).Rows[0][0], CultureInfo.InvariantCulture)!;
            config = Path.Combine(Path.GetTempPath(), $"firestudio-trace-{Guid.NewGuid():N}.conf");
            await File.WriteAllTextAsync(config, ConfigFor(path), run.Token);
            var output = new Progress<string>(Accept);
            await new FirebirdMaintenance(Connection.Session.TransportSettings, AppContext.BaseDirectory).TraceAsync(config, output, run.Token);
            Status = Strings.Trace_Ended;
        }
        catch (OperationCanceledException)
        {
            Status = Strings.Trace_Stopped;
        }
        catch (Exception error) when (error is CoreException or IOException or UnauthorizedAccessException)
        {
            // The utility's last line says why (no permission to trace, trace plugin missing).
            Error = _lastLine is null ? error.Message : $"{error.Message} {_lastLine.Trim()}";
            Status = null;
        }
        finally
        {
            _run = null;
            IsRunning = false;
            Run(Flush);
            if (config is not null)
                try { File.Delete(config); } catch (IOException) { }
        }
    }

    // Statement start and finish (with the plan, from 0 ms up) and errors, for this database only.
    internal static string ConfigFor(string serverPath)
    {
        var name = serverPath.Split('/', '\\')[^1];
        // The pattern is SQL SIMILAR TO, a full match with \ as its escape: only its own special characters are escaped.
        var pattern = Regex.Replace(name, @"[\\%_|*+?{}()\[\]^\-]", match => "\\" + match.Value);
        return $$"""
            database = %[\\/]{{pattern}}
            {
                enabled = true
                time_threshold = 0
                max_sql_length = 8192
                print_plan = true
                log_statement_start = true
                log_statement_finish = true
                log_procedure_finish = true
                log_function_finish = true
                log_errors = true
            }
            """;
    }

    private bool CanStop() => IsRunning;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop() => _run?.Cancel();

    [RelayCommand]
    private void Clear()
    {
        lock (_gate)
        {
            _all.Clear();
            Events.Clear();
            _pending.Clear();
            _publishedLineCount = 0;
            _shownInView = false;
        }
        SelectedEvent = null;
    }

    // One line of the utility's output; a header line closes the event before it.
    internal void Accept(string line)
    {
        lock (_gate)
        {
            _lastLine = string.IsNullOrWhiteSpace(line) ? _lastLine : line;
            if (SessionStarted().Match(line) is { Success: true } started)
                Run(() => Status = string.Format(CultureInfo.CurrentCulture, Strings.Trace_Running, started.Groups[1].Value));
            else if (EventHeader().IsMatch(line))
            {
                Flush();
                _pending.Clear();
                _publishedLineCount = 0;
                _shownInView = false;
                _pending.Add(line);
            }
            else if (_pending.Count > 0)
                _pending.Add(line);
        }
        // Output can still arrive just after the tab closes.
        try { _idle.Change(300, Timeout.Infinite); }
        catch (ObjectDisposedException) { }
    }

    internal void Flush()
    {
        lock (_gate)
        {
            if (_pending.Count == _publishedLineCount)
                return;
            var traceEvent = Parse(_pending);
            var previous = _publishedLineCount > 0 ? _all[^1] : null;
            if (previous is null)
            {
                _all.Add(traceEvent);
                Interlocked.Increment(ref _captured);
                if (_all.Count > MaxEvents)
                    _all.RemoveAt(0);
            }
            else
                _all[^1] = traceEvent;
            _publishedLineCount = _pending.Count;
            // The plans show which indexes a statement used; the index tab reads them back.
            var plans = string.Join(Environment.NewLine, traceEvent.Raw.Split('\n').Where(text => text.StartsWith("PLAN ", StringComparison.Ordinal)));
            if (plans.Length > 0)
                IndexUsageEvidence.Record(Connection.Id, plans);
            if (RoutineIn(traceEvent) is { } routine && (previous is null || RoutineIn(previous) != routine))
                Connection.ObservedRoutines.TryAdd(routine, 0);
            if (_shownInView && previous is not null)
            {
                var selected = ReferenceEquals(SelectedEvent, previous);
                if (Matches(traceEvent))
                    Events[^1] = traceEvent;
                else
                {
                    Events.RemoveAt(Events.Count - 1);
                    _shownInView = false;
                }
                if (selected)
                    SelectedEvent = _shownInView ? traceEvent : null;
            }
            else if (Matches(traceEvent))
            {
                Events.Add(traceEvent);
                _shownInView = true;
                if (Events.Count > MaxEvents)
                    Events.RemoveAt(0);
            }
        }
    }

    private bool Matches(TraceEvent traceEvent) =>
        Filter.Length == 0 || traceEvent.Raw.Contains(Filter, StringComparison.OrdinalIgnoreCase);

    private static (DatabaseObjectType Type, string Name)? RoutineIn(TraceEvent traceEvent)
    {
        var (type, prefix) = traceEvent.Kind switch
        {
            "EXECUTE_PROCEDURE_FINISH" => (DatabaseObjectType.Procedure, "Procedure "),
            "EXECUTE_FUNCTION_FINISH" => (DatabaseObjectType.Function, "Function "),
            _ => (default, null),
        };
        if (prefix is null)
            return null;

        var heading = traceEvent.Raw.Split('\n').FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
        if (heading is null || !heading.EndsWith(':'))
            return null;

        var name = heading[prefix.Length..^1];
        // The trace prints package members with a dot. Names that could be qualified are ambiguous.
        return name.Length > 0 && !name.Contains('.') ? (type, name) : null;
    }

    internal static TraceEvent Parse(IReadOnlyList<string> lines)
    {
        var header = EventHeader().Match(lines[0]);
        var time = header.Groups[1].Value;
        var body = lines.Skip(1).Select(line => line.TrimEnd()).ToArray();
        // A statement's SQL follows its dashed line; any other event reads best from its first body line.
        var rule = Array.FindIndex(body, line => line.StartsWith("-----", StringComparison.Ordinal));
        var summary = (rule >= 0 && rule + 1 < body.Length ? body[rule + 1] : body.FirstOrDefault(line => line.Trim().Length > 0) ?? string.Empty).Trim();
        long? milliseconds = body.Select(line => Duration().Match(line)).FirstOrDefault(match => match.Success) is { } found
            ? long.Parse(found.Groups[1].Value, CultureInfo.InvariantCulture) : null;
        return new TraceEvent(time.Length >= 23 ? time[11..23] : time, header.Groups[2].Value, summary, milliseconds,
            new StringBuilder().AppendJoin('\n', lines.Select(line => line.TrimEnd())).ToString());
    }

    // Marshals to the UI thread when there is one; a session started from a test runs inline.
    private void Run(Action action)
    {
        if (_ui is null)
            action();
        else
            _ui.Post(_ => action(), null);
    }

    public async Task StopAsync()
    {
        Dispose();
        if (_task is { } running)
            await running;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _run?.Cancel();
        _idle.Dispose();
        StartCommand.NotifyCanExecuteChanged();
    }
}
