using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.ObjectEditor;

/// <summary>
/// Visual editor for PSQL functions (CREATE OR ALTER FUNCTION).
/// External (UDR or legacy UDF) functions keep their body read-only so Apply never overwrites EXTERNAL NAME.
/// </summary>
public sealed partial class FunctionEditorViewModel : ObjectEditorViewModel
{
    private const string StarterBody = "begin\n    return 0;\nend";

    private FunctionDefinition? _loaded;
    private int _lastBodyStartOffset;

    public FunctionEditorViewModel(ActiveConnection connection, string databaseName, string? name)
        : base(connection, databaseName, DatabaseObjectType.Function, name)
    {
    }

    public override bool FillsViewport => true;

    public static IReadOnlyList<SqlSecurityChoice> SqlSecurityChoices => ProcedureEditorViewModel.SqlSecurityChoices;

    public ObservableCollection<ProcedureParameterRow> Inputs { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SignatureSummary))]
    public partial string NewName { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SignatureSummary))]
    public partial string ReturnType { get; set; } = "integer";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SignatureSummary))]
    public partial bool ReturnNotNull { get; set; }

    [ObservableProperty]
    public partial bool Deterministic { get; set; }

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

    public object? BodyEditorState { get; set; }

    public bool CanEditBody => !IsExternal;

    public string ParametersTabHeader => Inputs.Count(r => !r.IsBlank) == 0
        ? Strings.Function_TabParameters
        : string.Format(CultureInfo.CurrentCulture, Strings.Function_TabParametersCount, Inputs.Count(r => !r.IsBlank));

    public string SignatureSummary
    {
        get
        {
            var inputs = ActiveRows(Inputs);
            var args = inputs.Count == 0
                ? "()"
                : "(" + string.Join(", ", inputs.Select(r => $"{r.StoredName} {r.DataType.Trim()}")) + ")";
            var ret = string.IsNullOrWhiteSpace(ReturnType) ? "?" : ReturnType.Trim();
            return $"{args} → {ret}{(ReturnNotNull ? " NOT NULL" : string.Empty)}";
        }
    }

    public event EventHandler<int>? ErrorPositionFound;

    partial void OnNewNameChanged(string value) => FormChanged();
    partial void OnReturnTypeChanged(string value) => FormChanged();
    partial void OnReturnNotNullChanged(bool value) => FormChanged();
    partial void OnDeterministicChanged(bool value) => FormChanged();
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
        Inputs.Add(new ProcedureParameterRow(NotifyParametersChanged, isOutput: false));
        NotifyParametersChanged();
    }

    [RelayCommand]
    private void RemoveParameter(ProcedureParameterRow? row)
    {
        if (row is not null && Inputs.Remove(row))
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
        var index = Inputs.IndexOf(row);
        var next = index + delta;
        if (index < 0 || next < 0 || next >= Inputs.Count)
            return;
        Inputs.Move(index, next);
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
        _loaded = await session.DescribeFunctionAsync(name);
        Inputs.Clear();
        foreach (var p in _loaded.Inputs)
            Inputs.Add(new ProcedureParameterRow(NotifyParametersChanged, isOutput: false, p));

        IsExternal = !string.IsNullOrEmpty(_loaded.EngineName) || _loaded.Legacy;
        ExternalSummary = IsExternal
            ? string.Format(CultureInfo.CurrentCulture, Strings.Function_ExternalNotice,
                string.IsNullOrEmpty(_loaded.EngineName) ? _loaded.ModuleName : _loaded.EngineName,
                _loaded.Entrypoint)
            : string.Empty;
        ReturnType = string.IsNullOrWhiteSpace(_loaded.ReturnType) ? "integer" : _loaded.ReturnType;
        ReturnNotNull = _loaded.ReturnNotNull;
        Deterministic = _loaded.Deterministic;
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
        ReturnType = "integer";
        ReturnNotNull = false;
        Deterministic = false;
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
                statements.Add(Ddl.Comment("function", externalName, Description));
            return statements;
        }

        var trimmedBody = NormalizeBody(Body);
        var returnType = ReturnType.Trim();
        if (IsNew)
        {
            if (string.IsNullOrWhiteSpace(NewName) || string.IsNullOrEmpty(returnType) || trimmedBody.Length == 0 || HasIncompleteRow(Inputs))
                return statements;

            var name = NewObjectName;
            statements.Add(BuildFunctionStatement("create function", name, returnType, trimmedBody, out _lastBodyStartOffset));
            if (!string.IsNullOrWhiteSpace(Description))
                statements.Add(Ddl.Comment("function", name, Description));
            return statements;
        }

        if (_loaded is null || Name is not { } existing || string.IsNullOrEmpty(returnType) || trimmedBody.Length == 0 || HasIncompleteRow(Inputs))
            return statements;

        var bodyChanged = trimmedBody != NormalizeBody(_loaded.Source ?? string.Empty);
        var returnChanged = !string.Equals(returnType, _loaded.ReturnType.Trim(), StringComparison.OrdinalIgnoreCase)
            || ReturnNotNull != _loaded.ReturnNotNull
            || Deterministic != _loaded.Deterministic;
        var securityChanged = SqlSecurity != (_loaded.SqlSecurity ?? string.Empty);
        var inputsChanged = !ParametersMatch(Inputs, _loaded.Inputs);

        if (bodyChanged || returnChanged || securityChanged || inputsChanged)
            statements.Add(BuildFunctionStatement("create or alter function", existing, returnType, trimmedBody, out _lastBodyStartOffset));
        if (Description != (_loaded.Description ?? string.Empty))
            statements.Add(Ddl.Comment("function", existing, Description));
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

    private string BuildFunctionStatement(string verb, string name, string returnType, string body, out int bodyStartOffset)
    {
        var sb = new StringBuilder();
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
        else
        {
            sb.Append(" ()");
        }

        sb.AppendLine().Append("returns ").Append(returnType);
        if (ReturnNotNull)
            sb.Append(" not null");
        if (Deterministic)
            sb.Append(" deterministic");
        if (!string.IsNullOrEmpty(SqlSecurity))
            sb.AppendLine().Append("sql security ").Append(SqlSecurity.ToLowerInvariant());

        sb.AppendLine().AppendLine("as");
        bodyStartOffset = sb.Length;
        sb.Append(body);
        return sb.ToString();
    }

    private static List<ProcedureParameterRow> ActiveRows(ObservableCollection<ProcedureParameterRow> rows) =>
        rows.Where(r => !r.IsBlank).ToList();

    private static bool HasIncompleteRow(ObservableCollection<ProcedureParameterRow> rows) =>
        rows.Any(r => !r.IsBlank && (string.IsNullOrWhiteSpace(r.Name) || string.IsNullOrWhiteSpace(r.DataType)));

    private static bool ParametersMatch(ObservableCollection<ProcedureParameterRow> current, IReadOnlyList<ProcedureParameter> original)
    {
        var active = ActiveRows(current);
        if (active.Count != original.Count)
            return false;
        for (var i = 0; i < active.Count; i++)
        {
            var row = active[i];
            var orig = original[i];
            if (!string.Equals(row.StoredName, orig.Name, StringComparison.Ordinal)
                || !string.Equals(row.DataType.Trim(), orig.DataType.Trim(), StringComparison.OrdinalIgnoreCase)
                || row.NotNull != orig.NotNull
                || !string.Equals(row.DefaultValue.Trim(), (orig.DefaultValue ?? string.Empty).Trim(), StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private static string NormalizeBody(string text) => text.Replace("\r\n", "\n").Trim();
}
