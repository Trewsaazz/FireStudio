using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Features.Metadata;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Debugger;

public sealed record PackageRoutineChoice(PsqlRoutineKind Kind, string Name, bool IsPrivate, bool Selectable)
{
    public string Label => IsPrivate ? $"{Name} ({Kind.ToString().ToLowerInvariant()}, private)" : $"{Name} ({Kind.ToString().ToLowerInvariant()})";

    public override string ToString() => Label;
}

// Read-only document for standalone stored functions and packages (with a routine picker), so the debugger can set
// breakpoints, launch runs, and step into them.
public sealed partial class PsqlSourceDocumentViewModel : DocumentViewModel, IDatabaseDocument, IDebuggableDocument
{
    private readonly Dictionary<(PsqlRoutineKind Kind, string Name), (DebugTarget Target, string Body, string Signature, string? WhyNot)> _routineCache = [];
    private PackageDefinition? _package;
    private IReadOnlyDictionary<(PsqlRoutineKind Kind, string Name), string> _packageBodies = new Dictionary<(PsqlRoutineKind, string), string>();
    private FunctionDefinition? _function;
    private IReadOnlyList<Breakpoint> _breakpoints = [];
    private bool _syncingBreakpoints;
    private string? _cursorStatus;
    private bool _loading;

    public PsqlSourceDocumentViewModel(ActiveConnection connection, string databaseName, DatabaseObjectType objectType, string name)
        : base(ContentIdFor(connection, objectType, name), $"{name} ({databaseName})")
    {
        Connection = connection;
        DatabaseName = databaseName;
        ObjectType = objectType;
        ObjectName = name;
    }

    public static string ContentIdFor(ActiveConnection connection, DatabaseObjectType objectType, string name) =>
        $"source:{connection.Id}:{objectType}:{name}";

    public ActiveConnection Connection { get; }

    public string DatabaseName { get; }

    public DatabaseObjectType ObjectType { get; }

    public string ObjectName { get; }

    public bool IsPackage => ObjectType == DatabaseObjectType.Package;

    public bool HasChanges => false;

    public override DocumentIcon Icon => IsPackage ? DocumentIcon.Package : DocumentIcon.Function;

    public override string? StatusCursorText => _cursorStatus;

    public string Caption => string.Format(
        CultureInfo.CurrentCulture,
        Strings.Editor_Caption,
        IsPackage ? Strings.ObjectKind_Package : Strings.ObjectKind_Function,
        DatabaseName);

    public ObservableCollection<PackageRoutineChoice> Routines { get; } = [];

    [ObservableProperty]
    public partial PackageRoutineChoice? SelectedRoutine { get; set; }

    [ObservableProperty]
    public partial string Body { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SignatureSummary { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    [ObservableProperty]
    public partial double EditorFontSize { get; set; } = AppSettings.DefaultFontSize;

    [ObservableProperty]
    public partial DebugPresentation? Presentation { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<int> BreakpointLines { get; set; } = [];

    public int CaretLine { get; private set; } = 1;

    public Func<string, string?>? ValueLookup { get; set; }

    public event EventHandler<int>? RevealRequested;

    public event EventHandler<(int Line, string Mode)>? BreakpointEditRequested;

    public event EventHandler<int>? ErrorPositionFound;

    public string? RoutineName => IsPackage ? SelectedRoutine?.Name : ObjectName;

    public string? RoutineKey
    {
        get
        {
            if (IsPackage)
                return SelectedRoutine is { } r
                    ? BreakpointStore.KeyOf(r.Kind == PsqlRoutineKind.Function ? "FUNCTION" : "PROCEDURE", r.Name, ObjectName)
                    : null;
            return BreakpointStore.KeyOf("FUNCTION", ObjectName);
        }
    }

    public bool CanSetBreakpoints => _function?.Legacy != true;

    public string DebugBody => CanSetBreakpoints ? Body : string.Empty;

    public DebugTarget? DebugTarget { get; private set; }

    public string? WhyNotDebuggable { get; private set; }

    public bool DiffersFromDatabase => false;

    public IReadOnlyList<Breakpoint> Breakpoints
    {
        get => _breakpoints;
        set
        {
            var normalized = value.Where(b => b.Line >= 1).GroupBy(b => b.Line).Select(g => g.Last()).OrderBy(b => b.Line).ToArray();
            if (_breakpoints.SequenceEqual(normalized))
                return;
            _breakpoints = normalized;
            if (!_syncingBreakpoints)
            {
                _syncingBreakpoints = true;
                try
                {
                    BreakpointLines = [.. normalized.Select(b => b.Line)];
                }
                finally
                {
                    _syncingBreakpoints = false;
                }
            }
            OnPropertyChanged();
        }
    }

    partial void OnBreakpointLinesChanged(IReadOnlyList<int> value)
    {
        if (_syncingBreakpoints)
            return;
        _syncingBreakpoints = true;
        try
        {
            var existing = _breakpoints.ToDictionary(b => b.Line);
            _breakpoints = [.. value.Where(l => l >= 1).Distinct().Order()
                .Select(l => existing.TryGetValue(l, out var kept) ? kept : new Breakpoint(l))];
            OnPropertyChanged(nameof(Breakpoints));
        }
        finally
        {
            _syncingBreakpoints = false;
        }
    }

    partial void OnSelectedRoutineChanged(PackageRoutineChoice? value)
    {
        if (!_loading && value is not null)
            _ = SelectRoutineAsync(value.Kind, value.Name);
    }

    public void RequestBreakpointEdit(int line, string mode = "edit") => BreakpointEditRequested?.Invoke(this, (line, mode));

    public void Reveal(int offset) => RevealRequested?.Invoke(this, offset);

    public void ShowProblem(int offset) => ErrorPositionFound?.Invoke(this, offset);

    public void ApplySettings(AppSettings settings) => EditorFontSize = settings.EditorFontSize;

    internal void UpdateCursor(int line, int column, int selectionLength)
    {
        CaretLine = Math.Max(1, line);
        var next = FormatCursorStatus(Math.Max(1, line), Math.Max(1, column), Math.Max(0, selectionLength));
        if (_cursorStatus == next)
            return;
        _cursorStatus = next;
        OnPropertyChanged(nameof(StatusCursorText));
    }

    public async Task LoadAsync()
    {
        ErrorMessage = null;
        try
        {
            if (IsPackage)
            {
                _package = await Connection.Session.DescribePackageAsync(ObjectName);
                _packageBodies = RoutineSource.ExtractPackageBodies(_package);
                _loading = true;
                try
                {
                    Routines.Clear();
                    foreach (var r in _package.Routines)
                    {
                        var kind = r.Kind == OutlineRoutineKind.Function ? PsqlRoutineKind.Function : PsqlRoutineKind.Procedure;
                        Routines.Add(new PackageRoutineChoice(kind, r.Name, r.IsPrivate, r.Selectable));
                    }
                    SelectedRoutine = Routines.FirstOrDefault();
                }
                finally
                {
                    _loading = false;
                }
                if (SelectedRoutine is { } first)
                    await SelectRoutineAsync(first.Kind, first.Name);
                else
                {
                    Body = _package.HeaderSource;
                    SignatureSummary = _package.ValidBody ? ObjectName : $"{ObjectName} (no valid body)";
                    WhyNotDebuggable = "This package has no routines to debug.";
                }
            }
            else
            {
                _function = await Connection.Session.DescribeFunctionAsync(ObjectName);
                Body = _function.Source;
                SignatureSummary = FormatFunctionSignature(_function);
                OnPropertyChanged(nameof(CanSetBreakpoints));
                if (_function.Legacy)
                {
                    DebugTarget = null;
                    WhyNotDebuggable = Strings.Debug_LegacyNoBody;
                    // Legacy UDFs live in a native library. Display their real registration declaration
                    // using the same metadata extractor as the Explorer's Extract metadata command.
                    Body = "-- " + string.Format(CultureInfo.CurrentCulture, Strings.DatabaseDocs_LegacyFunction,
                        _function.Entrypoint, _function.ModuleName) + Environment.NewLine;
                    try
                    {
                        var metadata = await Connection.Session.ExtractMetadataAsync();
                        Body += Environment.NewLine + await Task.Run(() => MetadataScript.ForObject(metadata, DatabaseObjectType.Function, ObjectName));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CoreException)
                    {
                        ErrorMessage = ex.Message;
                    }
                }
                else if (!string.IsNullOrEmpty(_function.EngineName))
                {
                    DebugTarget = null;
                    WhyNotDebuggable = "An external function has no PSQL body to debug.";
                }
                else if (string.IsNullOrWhiteSpace(_function.Source))
                {
                    DebugTarget = null;
                    WhyNotDebuggable = Strings.Debug_WhyNoBody;
                }
                else
                {
                    DebugTarget = DebugTarget.FromFunction(_function);
                    WhyNotDebuggable = null;
                }
                OnPropertyChanged(nameof(RoutineName));
                OnPropertyChanged(nameof(RoutineKey));
            }
        }
        catch (CoreException ex)
        {
            ErrorMessage = ex.Message;
            DebugTarget = null;
            WhyNotDebuggable = ex.Message;
        }
    }

    public async Task SelectRoutineAsync(PsqlRoutineKind kind, string name)
    {
        if (!IsPackage)
            return;
        var choice = Routines.FirstOrDefault(r => r.Kind == kind && string.Equals(r.Name, name, StringComparison.Ordinal));
        if (choice is null)
            return;
        if (!ReferenceEquals(SelectedRoutine, choice))
        {
            _loading = true;
            try
            {
                SelectedRoutine = choice;
            }
            finally
            {
                _loading = false;
            }
        }

        if (!_routineCache.TryGetValue((kind, name), out var entry))
        {
            try
            {
                _packageBodies.TryGetValue((kind, name), out var body);
                body ??= string.Empty;
                if (kind == PsqlRoutineKind.Function)
                {
                    var fn = await Connection.Session.DescribeFunctionAsync(name, ObjectName);
                    string? why = fn.Legacy ? Strings.Debug_LegacyNoBody
                        : !string.IsNullOrEmpty(fn.EngineName) ? "An external function has no PSQL body to debug."
                        : string.IsNullOrWhiteSpace(body) ? Strings.Debug_WhyNoBody
                        : null;
                    entry = (DebugTarget.FromFunction(fn, body), body, FormatFunctionSignature(fn), why);
                }
                else
                {
                    var proc = await Connection.Session.DescribeProcedureAsync(name, ObjectName);
                    string? why = !string.IsNullOrEmpty(proc.EngineName) ? "An external procedure has no PSQL body to debug."
                        : string.IsNullOrWhiteSpace(body) ? Strings.Debug_WhyNoBody
                        : null;
                    entry = (DebugTarget.FromProcedure(proc, body), body, FormatProcedureSignature(proc), why);
                }
                _routineCache[(kind, name)] = entry;
            }
            catch (CoreException ex)
            {
                ErrorMessage = ex.Message;
                return;
            }
        }

        ErrorMessage = null;
        Body = entry.Body;
        SignatureSummary = entry.Signature;
        DebugTarget = entry.WhyNot is null ? entry.Target : null;
        WhyNotDebuggable = entry.WhyNot;
        OnPropertyChanged(nameof(RoutineName));
        OnPropertyChanged(nameof(RoutineKey));
    }

    private static string FormatFunctionSignature(FunctionDefinition fn)
    {
        var inputs = string.Join(", ", fn.Inputs.Select(p => string.IsNullOrEmpty(p.Name) ? p.DataType : $"{p.Name} {p.DataType}"));
        return $"{(string.IsNullOrEmpty(fn.Package) ? fn.Name : $"{fn.Package}.{fn.Name}")}({inputs}) -> {fn.ReturnType}";
    }

    private static string FormatProcedureSignature(ProcedureDefinition proc)
    {
        var inputs = string.Join(", ", proc.Inputs.Select(p => $"{p.Name} {p.DataType}"));
        var outputs = proc.Outputs.Count > 0
            ? " returns (" + string.Join(", ", proc.Outputs.Select(p => $"{p.Name} {p.DataType}")) + ")"
            : string.Empty;
        return $"{(string.IsNullOrEmpty(proc.Package) ? proc.Name : $"{proc.Package}.{proc.Name}")}({inputs}){outputs}";
    }
}
