using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.ObjectEditor;

public sealed record SqlSecurityChoice(string Value, string Label);

// Creates a stored procedure or changes its parameters, SQL SECURITY, PSQL body and description
// (CREATE OR ALTER PROCEDURE). External (UDR) procedures keep their body read-only so Apply
// never overwrites EXTERNAL NAME.
public sealed partial class ProcedureEditorViewModel : ObjectEditorViewModel, IDebuggableDocument
{
    private const string StarterBody = "begin\n    /* Procedure body */\nend";

    private ProcedureDefinition? _loaded;
    private int _lastBodyStartOffset;

    public ProcedureEditorViewModel(ActiveConnection connection, string databaseName, string? name)
        : base(connection, databaseName, DatabaseObjectType.Procedure, name)
    {
    }

    public override bool FillsViewport => true;

    public static IReadOnlyList<SqlSecurityChoice> SqlSecurityChoices { get; } =
    [
        new(string.Empty, Strings.Procedure_SecurityDefault),
        new("DEFINER", Strings.Procedure_SecurityDefiner),
        new("INVOKER", Strings.Procedure_SecurityInvoker),
    ];

    public ObservableCollection<ProcedureParameterRow> Inputs { get; } = [];

    public ObservableCollection<ProcedureParameterRow> Outputs { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SignatureSummary))]
    public partial string NewName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Body { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Description { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SqlSecurity { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditBody))]
    public partial bool IsExternal { get; private set; }

    [ObservableProperty]
    public partial string ExternalSummary { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial double EditorFontSize { get; set; } = 13;

    [ObservableProperty]
    public partial bool SuggestCompletions { get; set; } = true;

    // Keeps AvalonEdit's TextDocument (and undo history) alive across tab rebuilds.
    public object? BodyEditorState { get; set; }

    // The body is read-only for an external procedure, and while a debug session shows it.
    public bool CanEditBody => !IsExternal && Presentation is null;

    // ---- Debugger (IDebuggableDocument) ----

    protected override void OnDebugPresentationChanged() => OnPropertyChanged(nameof(CanEditBody));

    public string? RoutineName => Name;

    public string? RoutineKey => Name is null ? null : BreakpointStore.KeyOf("PROCEDURE", Name);

    public string DebugBody => Body;

    public bool DiffersFromDatabase => HasChanges;

    public string? WhyNotDebuggable =>
        IsNew ? Strings.Debug_WhyNew
        : IsExternal ? Strings.Debug_WhyExternal
        : string.IsNullOrWhiteSpace(Body) ? Strings.Debug_WhyNoBody
        : HasIncompleteRow(Inputs) || HasIncompleteRow(Outputs) ? Strings.Debug_WhyIncompleteParameters
        : null;

    // The form as it stands, not what is stored: the body is the editor's text untouched, so statement spans and
    // breakpoint lines match what the user sees.
    public DebugTarget? DebugTarget => WhyNotDebuggable is not null || Name is null
        ? null
        : new DebugTarget(
            PsqlRoutineKind.Procedure,
            Name,
            [.. ActiveRows(Inputs).Select(r => new DebugParameter(r.StoredName, r.DataType.Trim(), r.NotNull, string.IsNullOrWhiteSpace(r.DefaultValue) ? null : r.DefaultValue.Trim()))],
            [.. ActiveRows(Outputs).Select(r => new DebugParameter(r.StoredName, r.DataType.Trim(), r.NotNull, null))],
            Body);

    public void ShowProblem(int offset) => ErrorPositionFound?.Invoke(this, offset);

    public bool SupportsSqlSecurity => Connection.Session.Details.OdsMajor >= 13;

    public string ParametersTabHeader
    {
        get
        {
            var inputs = ActiveRows(Inputs).Count;
            var outputs = ActiveRows(Outputs).Count;
            return inputs == 0 && outputs == 0
                ? Strings.Procedure_TabParameters
                : string.Format(CultureInfo.CurrentCulture, Strings.Procedure_TabParametersCount, inputs, outputs);
        }
    }

    public string SignatureSummary
    {
        get
        {
            var inputs = ActiveRows(Inputs);
            var outputs = ActiveRows(Outputs);
            if (inputs.Count == 0 && outputs.Count == 0)
                return Strings.Procedure_NoParameters;

            static string FormatList(IReadOnlyList<ProcedureParameterRow> rows) =>
                "(" + string.Join(", ", rows.Select(r => $"{r.StoredName} {r.DataType.Trim()}")) + ")";

            if (outputs.Count == 0)
                return FormatList(inputs);
            if (inputs.Count == 0)
                return "→ " + FormatList(outputs);
            return $"{FormatList(inputs)} → {FormatList(outputs)}";
        }
    }

    public event EventHandler<int>? ErrorPositionFound;

    partial void OnNewNameChanged(string value) => FormChanged();

    partial void OnBodyChanged(string value) => FormChanged();

    partial void OnDescriptionChanged(string value) => FormChanged();

    partial void OnSqlSecurityChanged(string value) => FormChanged();

    protected override string NewObjectName => Ddl.StoredName(NewName);

    public override void ApplySettings(AppSettings settings)
    {
        EditorFontSize = settings.EditorFontSize;
        SuggestCompletions = settings.SuggestCompletions;
    }

    [RelayCommand]
    private void AddInput()
    {
        Inputs.Add(new ProcedureParameterRow(this, isOutput: false));
        NotifyParametersChanged();
    }

    [RelayCommand]
    private void AddOutput()
    {
        Outputs.Add(new ProcedureParameterRow(this, isOutput: true));
        NotifyParametersChanged();
    }

    [RelayCommand]
    private void RemoveParameter(ProcedureParameterRow? row)
    {
        if (row is null)
            return;
        if (row.IsOutput ? Outputs.Remove(row) : Inputs.Remove(row))
            NotifyParametersChanged();
    }

    [RelayCommand]
    private void MoveParameterUp(ProcedureParameterRow? row) => MoveParameter(row, -1);

    [RelayCommand]
    private void MoveParameterDown(ProcedureParameterRow? row) => MoveParameter(row, 1);

    private void MoveParameter(ProcedureParameterRow? row, int delta)
    {
        if (row is null)
            return;
        var list = row.IsOutput ? Outputs : Inputs;
        var index = list.IndexOf(row);
        var next = index + delta;
        if (index < 0 || next < 0 || next >= list.Count)
            return;
        list.Move(index, next);
        NotifyParametersChanged();
    }

    internal void NotifyParametersChanged()
    {
        OnPropertyChanged(nameof(ParametersTabHeader));
        OnPropertyChanged(nameof(SignatureSummary));
        FormChanged();
    }

    protected override async Task LoadAsync(IDatabaseSession session, string name)
    {
        _loaded = await session.DescribeProcedureAsync(name);
        Inputs.Clear();
        foreach (var p in _loaded.Inputs)
            Inputs.Add(new ProcedureParameterRow(this, isOutput: false, p));

        Outputs.Clear();
        foreach (var p in _loaded.Outputs)
            Outputs.Add(new ProcedureParameterRow(this, isOutput: true, p));

        IsExternal = !string.IsNullOrEmpty(_loaded.EngineName);
        ExternalSummary = IsExternal
            ? string.Format(CultureInfo.CurrentCulture, Strings.Procedure_ExternalNotice, _loaded.EngineName, _loaded.Entrypoint)
            : string.Empty;
        Body = _loaded.Source ?? string.Empty;
        Description = _loaded.Description ?? string.Empty;
        SqlSecurity = _loaded.SqlSecurity ?? string.Empty;
        OnPropertyChanged(nameof(ParametersTabHeader));
        OnPropertyChanged(nameof(SignatureSummary));
    }

    protected override void ResetForNew()
    {
        _loaded = null;
        NewName = string.Empty;
        Inputs.Clear();
        Outputs.Clear();
        IsExternal = false;
        ExternalSummary = string.Empty;
        Body = StarterBody;
        Description = string.Empty;
        SqlSecurity = string.Empty;
        OnPropertyChanged(nameof(ParametersTabHeader));
        OnPropertyChanged(nameof(SignatureSummary));
    }

    protected override IReadOnlyList<string> BuildStatements()
    {
        var statements = new List<string>();
        _lastBodyStartOffset = 0;

        if (IsExternal)
        {
            if (_loaded is not null && Name is { } externalName && Description != (_loaded.Description ?? string.Empty))
                statements.Add(Ddl.Comment("procedure", externalName, Description));
            return statements;
        }

        var trimmedBody = NormalizeBody(Body);
        if (IsNew)
        {
            if (string.IsNullOrWhiteSpace(NewName) || trimmedBody.Length == 0 || HasIncompleteRow(Inputs) || HasIncompleteRow(Outputs))
                return statements;

            var name = NewObjectName;
            statements.Add(BuildProcedureStatement("create procedure", name, trimmedBody, out _lastBodyStartOffset));
            if (!string.IsNullOrWhiteSpace(Description))
                statements.Add(Ddl.Comment("procedure", name, Description));
            return statements;
        }

        if (_loaded is null || Name is not { } existing || trimmedBody.Length == 0 || HasIncompleteRow(Inputs) || HasIncompleteRow(Outputs))
            return statements;

        var bodyChanged = trimmedBody != NormalizeBody(_loaded.Source ?? string.Empty);
        var securityChanged = SqlSecurity != (_loaded.SqlSecurity ?? string.Empty);
        var inputsChanged = !ParametersMatch(Inputs, _loaded.Inputs);
        var outputsChanged = !ParametersMatch(Outputs, _loaded.Outputs);

        if (bodyChanged || securityChanged || inputsChanged || outputsChanged)
            statements.Add(BuildProcedureStatement("create or alter procedure", existing, trimmedBody, out _lastBodyStartOffset));
        if (Description != (_loaded.Description ?? string.Empty))
            statements.Add(Ddl.Comment("procedure", existing, Description));
        return statements;
    }

    protected override void OnApplyFailed(CoreException ex, IReadOnlyList<string> statements)
    {
        if (statements.Count == 0 || _lastBodyStartOffset <= 0)
            return;
        if (SqlScript.ErrorPosition(ex.Message) is not var (line, column))
            return;

        var headerLines = statements[0].AsSpan(0, _lastBodyStartOffset).Count('\n');
        var bodyLine = line - headerLines;
        if (bodyLine < 1)
            return;
        var leadingLines = 0;
        var raw = Body;
        for (var i = 0; i < raw.Length && char.IsWhiteSpace(raw[i]); i++)
        {
            if (raw[i] == '\n')
                leadingLines++;
        }
        var bodyOffset = SqlScript.OffsetOf(raw, leadingLines + bodyLine, column);
        ErrorPositionFound?.Invoke(this, Math.Clamp(bodyOffset, 0, raw.Length));
    }

    private string BuildProcedureStatement(string verb, string name, string body, out int bodyStartOffset)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(verb).Append(' ').Append(Ddl.Quote(name));

        var inputs = ActiveRows(Inputs);
        if (inputs.Count > 0)
        {
            sb.Append(" (").AppendLine();
            for (var i = 0; i < inputs.Count; i++)
            {
                sb.Append("    ").Append(inputs[i].ToSql(includeDefault: true));
                if (i + 1 < inputs.Count)
                    sb.Append(',');
                sb.AppendLine();
            }
            sb.Append(')');
        }

        var outputs = ActiveRows(Outputs);
        if (outputs.Count > 0)
        {
            sb.AppendLine().Append("returns (").AppendLine();
            for (var i = 0; i < outputs.Count; i++)
            {
                sb.Append("    ").Append(outputs[i].ToSql(includeDefault: false));
                if (i + 1 < outputs.Count)
                    sb.Append(',');
                sb.AppendLine();
            }
            sb.Append(')');
        }

        if (!string.IsNullOrEmpty(SqlSecurity))
            sb.AppendLine().Append("sql security ").Append(SqlSecurity.ToLowerInvariant());

        sb.AppendLine().Append("as").AppendLine();
        bodyStartOffset = sb.Length;
        sb.Append(body);
        return sb.ToString();
    }

    private static List<ProcedureParameterRow> ActiveRows(ObservableCollection<ProcedureParameterRow> rows) =>
        rows.Where(r => !r.IsBlank && !string.IsNullOrWhiteSpace(r.DataType)).ToList();

    private static bool HasIncompleteRow(ObservableCollection<ProcedureParameterRow> rows) =>
        rows.Any(r => !r.IsBlank && (string.IsNullOrWhiteSpace(r.Name) || string.IsNullOrWhiteSpace(r.DataType)));

    private static bool ParametersMatch(ObservableCollection<ProcedureParameterRow> rows, IReadOnlyList<ProcedureParameter> loaded)
    {
        var active = ActiveRows(rows);
        if (active.Count != loaded.Count)
            return false;
        for (var i = 0; i < active.Count; i++)
        {
            var row = active[i];
            var orig = loaded[i];
            if (row.StoredName != orig.Name
                || !string.Equals(row.DataType.Trim(), orig.DataType.Trim(), StringComparison.OrdinalIgnoreCase)
                || row.NotNull != orig.NotNull
                || (!row.IsOutput && row.DefaultValue.Trim() != (orig.DefaultValue ?? string.Empty).Trim()))
                return false;
        }
        return true;
    }

    private static string NormalizeBody(string body) =>
        body.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
}

// One input or output parameter row in ProcedureForm.
public sealed partial class ProcedureParameterRow : ObservableObject
{
    private readonly Action _notifyChanged;

    public ProcedureParameterRow(ProcedureEditorViewModel owner, bool isOutput, ProcedureParameter? original = null)
        : this(owner.NotifyParametersChanged, isOutput, original)
    {
    }

    public ProcedureParameterRow(Action notifyChanged, bool isOutput, ProcedureParameter? original = null)
    {
        _notifyChanged = notifyChanged;
        IsOutput = isOutput;
        if (original is not null)
        {
            Name = Ddl.TypedName(original.Name);
            DataType = original.DataType;
            NotNull = original.NotNull;
            DefaultValue = original.DefaultValue ?? string.Empty;
        }
    }

    public bool IsOutput { get; }

    public bool CanHaveDefault => !IsOutput;

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DataType { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool NotNull { get; set; }

    [ObservableProperty]
    public partial string DefaultValue { get; set; } = string.Empty;

    public bool IsBlank => string.IsNullOrWhiteSpace(Name) && string.IsNullOrWhiteSpace(DataType) && !NotNull && string.IsNullOrWhiteSpace(DefaultValue);

    public string StoredName => Ddl.StoredName(Name);

    partial void OnNameChanged(string value) => _notifyChanged();

    partial void OnDataTypeChanged(string value) => _notifyChanged();

    partial void OnNotNullChanged(bool value) => _notifyChanged();

    partial void OnDefaultValueChanged(string value) => _notifyChanged();

    public string ToSql(bool includeDefault)
    {
        var sql = $"{Ddl.Quote(StoredName)} {DataType.Trim()}";
        if (NotNull)
            sql += " not null";
        if (includeDefault && !string.IsNullOrWhiteSpace(DefaultValue))
            sql += $" default {DefaultValue.Trim()}";
        return sql;
    }
}
