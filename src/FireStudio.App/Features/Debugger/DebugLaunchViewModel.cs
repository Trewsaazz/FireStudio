using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Features.Debugger.Triggers;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Debugger;

// One parameter in the launch dialog. UseDefault runs the routine with the default the parameter declares.
public sealed partial class DebugInputRow(string name, string dataType, string? defaultValue) : ObservableObject
{
    public string Name { get; } = name;

    public string DataType { get; } = dataType;

    public string? DefaultValue { get; } = defaultValue;

    public bool HasDefault => DefaultValue is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditValue))]
    public partial bool IsNull { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditValue))]
    public partial bool UseDefault { get; set; }

    [ObservableProperty]
    public partial string Value { get; set; } = string.Empty;

    public bool CanEditValue => !IsNull && !UseDefault;

    // The input for the block: the default expression, NULL, or the text typed.
    public DebugInput ToInput() => UseDefault ? new DebugInput(null, UseDefault: true) : new DebugInput(IsNull ? null : Value);
}

// What the scanner found in the routine that a rollback does not undo, as a sentence for the dialog.
public sealed record DebugFinding(SideEffectKind Kind, int Line, string Message);

// What the user chose last time for a routine, so the dialog opens with the same values (kept until the app closes).
public sealed record RememberedInput(string Name, string Value, bool IsNull, bool UseDefault);

public sealed record DebugLaunchChoices(
    IReadOnlyList<RememberedInput> Inputs,
    bool ReadOnlyTransaction, int LockWaitSeconds, bool ContainAutonomous, bool BreakOnHandled, bool BreakAtEntry,
    string? TriggerEvent = null, bool FireAllTriggers = false);

// The dialog that starts a debug run (plan section 5, step 4): parameter values, what the run cannot roll back, and
// the options. Start is allowed once the body has been read.
public sealed partial class DebugLaunchViewModel : ObservableObject
{
    private readonly PsqlSource? _source;
    private readonly IReadOnlyList<SideEffect> _effects = [];
    private readonly IReadOnlyList<DebugFinding> _extraFindings;
    private readonly List<DebugInputRow> _rows = [];

    public DebugLaunchViewModel(
        DebugTarget target, bool differsFromDatabase, bool isProduction, DebugLaunchChoices? previous = null,
        IReadOnlyList<DebugFinding>? extraFindings = null)
    {
        Target = target;
        IsProduction = isProduction;
        _extraFindings = extraFindings ?? [];
        Banner = differsFromDatabase ? Strings.Debug_UnappliedBanner : null;

        var ddlDefaults = target.IsDdlTrigger ? DebugTarget.ParseDdlDefaults(target.DdlEvents) : null;
        foreach (var parameter in target.Inputs)
        {
            var row = new DebugInputRow(parameter.Name, parameter.DataType, parameter.Default);
            if (previous?.Inputs.FirstOrDefault(i => i.Name == parameter.Name) is { } remembered)
            {
                row.Value = remembered.Value;
                row.IsNull = remembered.IsNull;
                row.UseDefault = remembered.UseDefault && row.HasDefault;
            }
            else if (ddlDefaults is not null && parameter.Name.StartsWith("DDL.", StringComparison.Ordinal)
                && ddlDefaults.TryGetValue(parameter.Name[4..], out var ddlVal))
            {
                row.Value = ddlVal;
                row.IsNull = false;
            }
            else if (row.HasDefault)
            {
                row.UseDefault = true;
            }
            else if (target.Kind == PsqlRoutineKind.Trigger)
            {
                // A column left alone is NULL, as the column of a row the statement does not list.
                row.IsNull = true;
            }
            _rows.Add(row);
        }

        // A trigger runs for one event; its rows are the OLD and NEW values that event has.
        Events = target.TriggerEvents ?? [];
        SelectedEvent = previous?.TriggerEvent is { } chosen && Events.Contains(chosen) ? chosen : target.TriggerEvent;
        RebuildInputs();

        try
        {
            var routine = PsqlParser.ParseBody(target.Body, target.Kind);
            _source = routine.Source;
            _effects = SideEffectScanner.Scan(routine);
        }
        catch (PsqlSyntaxException ex)
        {
            ProblemLine = ex.Line;
            ProblemOffset = ex.Offset;
            Problem = ex.Message;
        }

        // Production connections run in a read-only transaction unless the user says otherwise (D3).
        ReadOnlyTransaction = previous?.ReadOnlyTransaction ?? isProduction;
        LockWaitSeconds = previous?.LockWaitSeconds ?? 0;
        ContainAutonomous = previous?.ContainAutonomous ?? true;
        BreakOnHandled = previous?.BreakOnHandled ?? false;
        BreakAtEntry = previous?.BreakAtEntry ?? false;
        FireAllTriggers = previous?.FireAllTriggers ?? false;
        RebuildFindings();
    }

    public DebugTarget Target { get; }

    public bool IsProduction { get; }

    // "Debugging the text in the editor (not applied)" when the form differs from the database (plan decision D2).
    public string? Banner { get; }

    // The rows shown: all the routine's inputs, or for a trigger the OLD and NEW values of the chosen event.
    public ObservableCollection<DebugInputRow> Inputs { get; } = [];

    // The events a trigger fires on (a combo when there is more than one), and the one this run emulates.
    public IReadOnlyList<string> Events { get; }

    public bool HasEventChoice => Events.Count > 1;

    public bool IsTrigger => Target.Kind == PsqlRoutineKind.Trigger;

    public bool IsDmlTrigger => IsTrigger && !Target.IsDdlTrigger && !string.IsNullOrEmpty(Target.Table);

    [ObservableProperty]
    public partial bool FireAllTriggers { get; set; }

    [ObservableProperty]
    public partial string? SelectedEvent { get; set; }

    partial void OnSelectedEventChanged(string? value)
    {
        RebuildInputs();
        OnPropertyChanged(nameof(CanLoadRow));
    }

    private bool IsShown(DebugInputRow row) => !IsTrigger || Target.IsDdlTrigger || (row.Name.StartsWith("OLD.", StringComparison.Ordinal)
        ? SelectedEvent is "UPDATE" or "DELETE"
        : SelectedEvent is "INSERT" or "UPDATE");

    private void RebuildInputs()
    {
        Inputs.Clear();
        foreach (var row in _rows.Where(IsShown))
            Inputs.Add(row);
        OnPropertyChanged(nameof(ParametersHeader));
    }

    // ---- Load a row (UPDATE and DELETE triggers): OLD, and NEW for an update, from the first row that matches ----

    // Reads the first row of the trigger's table that matches the WHERE text as column name -> text (null for NULL);
    // null when none matches. Set by the debugger; nothing is written.
    public Func<string, Task<IReadOnlyDictionary<string, string?>?>>? RowLoader { get; set; }

    public bool CanLoadRow => RowLoader is not null && SelectedEvent is "UPDATE" or "DELETE";

    [ObservableProperty]
    public partial string RowFilter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? RowMessage { get; private set; }

    [RelayCommand]
    private async Task LoadRowAsync()
    {
        if (RowLoader is null || string.IsNullOrWhiteSpace(RowFilter))
            return;
        try
        {
            var row = await RowLoader(RowFilter.Trim());
            if (row is null)
            {
                RowMessage = Strings.Debug_LoadRowNone;
                return;
            }

            foreach (var input in _rows)
            {
                var column = input.Name[(input.Name.IndexOf('.') + 1)..];
                var isOld = input.Name.StartsWith("OLD.", StringComparison.Ordinal);
                if (!row.TryGetValue(column, out var value) || !IsShown(input) || (!isOld && SelectedEvent != "UPDATE"))
                    continue;
                input.IsNull = value is null;
                input.Value = value ?? string.Empty;
            }
            RowMessage = null;
        }
        catch (CoreException ex)
        {
            RowMessage = ex.Message;
        }
    }

    // ---- From a DML statement (INSERT / UPDATE / DELETE) ----

    public Func<string, Task<DmlPlanResult>>? DmlPlanner { get; set; }

    public bool CanParseDml => DmlPlanner is not null && IsDmlTrigger;

    [ObservableProperty]
    public partial string DmlStatement { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? DmlMessage { get; private set; }

    public ObservableCollection<PlannedTriggerRow> DmlRows { get; } = [];

    public bool HasMultipleDmlRows => DmlRows.Count > 1;

    [ObservableProperty]
    public partial PlannedTriggerRow? SelectedDmlRow { get; set; }

    partial void OnSelectedDmlRowChanged(PlannedTriggerRow? value)
    {
        if (value is not null)
            ApplyPlannedRow(value);
    }

    [RelayCommand]
    private async Task ParseDmlAsync()
    {
        if (DmlPlanner is null || string.IsNullOrWhiteSpace(DmlStatement))
            return;
        try
        {
            var result = await DmlPlanner(DmlStatement.Trim());
            DmlRows.Clear();
            foreach (var row in result.Rows)
                DmlRows.Add(row);
            OnPropertyChanged(nameof(HasMultipleDmlRows));
            SelectedDmlRow = DmlRows.FirstOrDefault();
            if (DmlRows.Count == 0)
                DmlMessage = Strings.Debug_LoadRowNone;
            else if (result.Notes.Count > 0)
                DmlMessage = string.Join(" ", result.Notes);
            else
                DmlMessage = null;
        }
        catch (Exception ex) when (ex is CoreException or FormatException)
        {
            DmlMessage = ex.Message;
        }
    }

    private void ApplyPlannedRow(PlannedTriggerRow row)
    {
        foreach (var input in _rows)
        {
            if (!IsShown(input))
                continue;
            var dot = input.Name.IndexOf('.');
            if (dot < 0)
                continue;
            var col = input.Name[(dot + 1)..];
            var source = input.Name.StartsWith("OLD.", StringComparison.Ordinal) ? row.OldValues : row.NewValues;
            if (!source.TryGetValue(col, out var value))
                continue;
            input.IsNull = value is null;
            input.Value = value ?? string.Empty;
        }
    }

    public ObservableCollection<DebugFinding> Findings { get; } = [];

    // Why the routine cannot be debugged (its text is not PSQL FireStudio reads); null when it can.
    public string? Problem { get; }

    public int ProblemLine { get; }

    public int ProblemOffset { get; }

    public bool CanStart => Problem is null;

    public string ParametersHeader => Inputs.Count == 0 ? Strings.Debug_NoParameters : Strings.Debug_Parameters;

    // The target to run: a trigger with the event chosen here.
    public DebugTarget ToTarget() => IsTrigger ? Target with { TriggerEvent = SelectedEvent } : Target;

    // "Before running, FireStudio found:" over the list, or the sentence that there was nothing to list.
    public string FindingsHeader => Findings.Count == 0 ? Strings.Debug_NoFindings : Strings.Debug_FindingsHeader;

    [ObservableProperty]
    public partial bool ReadOnlyTransaction { get; set; }

    // Seconds to wait for a lock held by another transaction; 0 fails at once.
    [ObservableProperty]
    public partial int LockWaitSeconds { get; set; }

    [ObservableProperty]
    public partial bool ContainAutonomous { get; set; }

    [ObservableProperty]
    public partial bool BreakOnHandled { get; set; }

    // Pause on the first statement instead of running to the first breakpoint.
    [ObservableProperty]
    public partial bool BreakAtEntry { get; set; }

    partial void OnContainAutonomousChanged(bool value) => RebuildFindings();

    // One value per input of the target, in its order; a row that is not shown (OLD of an insert) is NULL.
    public IReadOnlyList<DebugInput> ToInputs() => [.. _rows.Select(r => IsShown(r) ? r.ToInput() : new DebugInput(null))];

    public DebugLaunchChoices ToChoices() => new(
        [.. _rows.Select(r => new RememberedInput(r.Name, r.Value, r.IsNull, r.UseDefault))],
        ReadOnlyTransaction, LockWaitSeconds, ContainAutonomous, BreakOnHandled, BreakAtEntry, SelectedEvent, FireAllTriggers);

    // The options the service starts the run with (the session's own are set by the caller).
    public DebugLaunchOptions ToOptions(DebugSessionOptions session, int maxValueLength, int t2BufferCap = 900) => new(
        ReadOnly: ReadOnlyTransaction,
        LockWaitSeconds: LockWaitSeconds > 0 ? LockWaitSeconds : null,
        ContainAutonomous: ContainAutonomous,
        MaxValueLength: maxValueLength,
        Session: session with { BreakOnHandled = BreakOnHandled },
        T2BufferCap: t2BufferCap,
        FireAllTriggers: FireAllTriggers);

    private void RebuildFindings()
    {
        Findings.Clear();
        if (_source is not null)
        {
            foreach (var effect in _effects)
            {
                var line = _source.Lines.LineOf(effect.Span.Start);
                Findings.Add(new DebugFinding(effect.Kind, line, Describe(effect, line)));
            }
        }
        foreach (var extra in _extraFindings)
            Findings.Add(extra);
        OnPropertyChanged(nameof(FindingsHeader));
    }

    private string Describe(SideEffect effect, int line)
    {
        var format = effect.Kind switch
        {
            SideEffectKind.Generator => Strings.Debug_FindingGenerator,
            SideEffectKind.AutonomousTransaction => ContainAutonomous ? Strings.Debug_FindingAutonomousContained : Strings.Debug_FindingAutonomousCommits,
            SideEffectKind.ExecuteStatementExternal => Strings.Debug_FindingExternal,
            SideEffectKind.ExecuteStatementAutonomous => Strings.Debug_FindingStatementAutonomous,
            SideEffectKind.ExecuteStatementDdl => Strings.Debug_FindingDdl,
            SideEffectKind.ExecuteStatementDynamic => Strings.Debug_FindingDynamic,
            _ => Strings.Debug_FindingPostEvent,
        };
        return string.Format(CultureInfo.CurrentCulture, format, line, effect.Detail);
    }
}
