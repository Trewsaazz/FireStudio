using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.ObjectEditor;

public sealed record TriggerKindChoice(TriggerKind Value, string Label);

public sealed record TriggerTimingChoice(TriggerTiming Value, string Label);

// Creates a trigger (DML on a table/view, Database event, or DDL trigger) or changes its timing,
// events, active state, position, SQL SECURITY, PSQL body and description. External and system
// triggers keep their body read-only.
public sealed partial class TriggerEditorViewModel : ObjectEditorViewModel, IDebuggableDocument
{
    private const string StarterBody = "begin\n    /* Trigger body */\nend";

    private TriggerDefinition? _loaded;
    private int _lastBodyStartOffset;

    public TriggerEditorViewModel(ActiveConnection connection, string databaseName, string? name)
        : base(connection, databaseName, DatabaseObjectType.Trigger, name)
    {
    }

    public override bool FillsViewport => true;

    public static IReadOnlyList<TriggerKindChoice> KindChoices { get; } =
    [
        new(TriggerKind.Dml, Strings.Trigger_KindDml),
        new(TriggerKind.Database, Strings.Trigger_KindDatabase),
        new(TriggerKind.Ddl, Strings.Trigger_KindDdl),
    ];

    public static IReadOnlyList<TriggerTimingChoice> TimingChoices { get; } =
    [
        new(TriggerTiming.Before, Strings.Trigger_TimingBefore),
        new(TriggerTiming.After, Strings.Trigger_TimingAfter),
    ];

    public static IReadOnlyList<string> DatabaseEventChoices { get; } =
    [
        "CONNECT",
        "DISCONNECT",
        "TRANSACTION START",
        "TRANSACTION COMMIT",
        "TRANSACTION ROLLBACK",
    ];

    public static IReadOnlyList<SqlSecurityChoice> SqlSecurityChoices => ProcedureEditorViewModel.SqlSecurityChoices;

    public ObservableCollection<string> Relations { get; } = [];

    [ObservableProperty]
    public partial string NewName { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDmlKind), nameof(IsDatabaseKind), nameof(IsDdlKind), nameof(HasTiming))]
    public partial TriggerKind Kind { get; set; } = TriggerKind.Dml;

    [ObservableProperty]
    public partial string? Table { get; set; }

    [ObservableProperty]
    public partial TriggerTiming Timing { get; set; } = TriggerTiming.Before;

    [ObservableProperty]
    public partial bool OnInsert { get; set; } = true;

    [ObservableProperty]
    public partial bool OnUpdate { get; set; }

    [ObservableProperty]
    public partial bool OnDelete { get; set; }

    [ObservableProperty]
    public partial string DatabaseEvent { get; set; } = "CONNECT";

    [ObservableProperty]
    public partial string DdlEvents { get; set; } = "ANY DDL STATEMENT";

    [ObservableProperty]
    public partial bool Active { get; set; } = true;

    [ObservableProperty]
    public partial string PositionText { get; set; } = "0";

    [ObservableProperty]
    public partial string Body { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Description { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SqlSecurity { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditDefinition), nameof(HasReadOnlyNotice))]
    public partial bool IsExternal { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditDefinition), nameof(CanEditActive), nameof(HasReadOnlyNotice))]
    public partial bool IsSystem { get; private set; }

    [ObservableProperty]
    public partial string ReadOnlyNotice { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial double EditorFontSize { get; set; } = 13;

    [ObservableProperty]
    public partial bool SuggestCompletions { get; set; } = true;

    public object? BodyEditorState { get; set; }

    public bool IsDmlKind => Kind == TriggerKind.Dml;

    public bool IsDatabaseKind => Kind == TriggerKind.Database;

    public bool IsDdlKind => Kind == TriggerKind.Ddl;

    public bool HasTiming => Kind is TriggerKind.Dml or TriggerKind.Ddl;

    // Read-only too while a debug run shows its marks in the body.
    public bool CanEditDefinition => !IsExternal && !IsSystem && Presentation is null;

    public bool CanEditActive => !IsSystem;

    public bool HasReadOnlyNotice => !string.IsNullOrEmpty(ReadOnlyNotice);

    public bool SupportsSqlSecurity => Connection.Session.Details.OdsMajor >= 13;

    public event EventHandler<int>? ErrorPositionFound;

    // ---- Debugger (IDebuggableDocument): DML and database triggers, by emulated firing ----

    protected override void OnDebugPresentationChanged() => OnPropertyChanged(nameof(CanEditDefinition));

    public string? RoutineName => Name;

    public string? RoutineKey => Name is null ? null : BreakpointStore.KeyOf("TRIGGER", Name);

    public string DebugBody => Body;

    public bool DiffersFromDatabase => HasChanges;

    public string? WhyNotDebuggable =>
        IsNew ? Strings.Debug_WhyNewTrigger
        : IsExternal ? Strings.Debug_WhyExternalTrigger
        : string.IsNullOrWhiteSpace(Body) ? Strings.Debug_WhyNoBodyTrigger
        : IsDmlKind && string.IsNullOrEmpty(Table) ? Strings.Debug_WhyNoTable
        : IsDmlKind && !(OnInsert || OnUpdate || OnDelete) ? Strings.Debug_WhyNoEvent
        : IsDmlKind && Columns is null ? Strings.Debug_WhyColumns
        : null;

    // The columns of the table (or view) the trigger is on, from the schema outline; null until it is loaded.
    private IReadOnlyList<string>? Columns => Connection.Schema.Current?.Relations
        .FirstOrDefault(r => string.Equals(r.Name, Table, StringComparison.Ordinal))?.Columns.Select(c => c.Name).ToList();

    public async Task PrepareDebugAsync()
    {
        try
        {
            await Connection.Schema.GetAsync();
        }
        catch (CoreException)
        {
            // The target then says the columns could not be read.
        }
    }

    // The form as it stands: events and timing as ticked, the body as the editor holds it.
    public DebugTarget? DebugTarget
    {
        get
        {
            if (WhyNotDebuggable is not null || Name is null)
                return null;
            if (IsDdlKind)
                return DebugTarget.FromDdlTrigger(Name, DdlEvents, Body);

            var events = new List<string>();
            if (IsDmlKind)
            {
                if (OnInsert)
                    events.Add("INSERT");
                if (OnUpdate)
                    events.Add("UPDATE");
                if (OnDelete)
                    events.Add("DELETE");
            }

            long.TryParse(PositionText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var position);
            return DebugTarget.FromTrigger(Name, IsDmlKind ? Table : null, Timing == TriggerTiming.Before, events, IsDmlKind ? Columns! : [], Body, position: position);
        }
    }

    public void ShowProblem(int offset) => ErrorPositionFound?.Invoke(this, offset);

    partial void OnNewNameChanged(string value) => FormChanged();

    partial void OnKindChanged(TriggerKind value) => FormChanged();

    partial void OnTableChanged(string? value) => FormChanged();

    partial void OnTimingChanged(TriggerTiming value) => FormChanged();

    partial void OnOnInsertChanged(bool value) => FormChanged();

    partial void OnOnUpdateChanged(bool value) => FormChanged();

    partial void OnOnDeleteChanged(bool value) => FormChanged();

    partial void OnDatabaseEventChanged(string value) => FormChanged();

    partial void OnDdlEventsChanged(string value) => FormChanged();

    partial void OnActiveChanged(bool value) => FormChanged();

    partial void OnPositionTextChanged(string value) => FormChanged();

    partial void OnBodyChanged(string value) => FormChanged();

    partial void OnDescriptionChanged(string value) => FormChanged();

    partial void OnSqlSecurityChanged(string value) => FormChanged();

    protected override string NewObjectName => Ddl.StoredName(NewName);

    public override void ApplySettings(AppSettings settings)
    {
        EditorFontSize = settings.EditorFontSize;
        SuggestCompletions = settings.SuggestCompletions;
    }

    protected override async Task LoadAsync(IDatabaseSession session, string name)
    {
        _loaded = await session.DescribeTriggerAsync(name);
        Relations.Clear();
        if (!string.IsNullOrEmpty(_loaded.Table))
            Relations.Add(_loaded.Table);

        Kind = _loaded.Kind;
        Table = string.IsNullOrEmpty(_loaded.Table) ? null : _loaded.Table;
        Timing = _loaded.Timing;
        OnInsert = _loaded.OnInsert;
        OnUpdate = _loaded.OnUpdate;
        OnDelete = _loaded.OnDelete;
        DatabaseEvent = string.IsNullOrEmpty(_loaded.DatabaseEvent) ? "CONNECT" : _loaded.DatabaseEvent;
        DdlEvents = string.IsNullOrEmpty(_loaded.DdlEvents) ? "ANY DDL STATEMENT" : _loaded.DdlEvents;
        Active = _loaded.Active;
        PositionText = _loaded.Position.ToString(CultureInfo.InvariantCulture);
        IsExternal = !string.IsNullOrEmpty(_loaded.EngineName);
        IsSystem = _loaded.IsSystem;
        ReadOnlyNotice = IsSystem
            ? Strings.Trigger_SystemNotice
            : IsExternal
                ? string.Format(CultureInfo.CurrentCulture, Strings.Trigger_ExternalNotice, _loaded.EngineName, _loaded.Entrypoint)
                : string.Empty;
        Body = _loaded.Source ?? string.Empty;
        Description = _loaded.Description ?? string.Empty;
        SqlSecurity = _loaded.SqlSecurity ?? string.Empty;
    }

    protected override void ResetForNew()
    {
        _loaded = null;
        NewName = string.Empty;
        Kind = TriggerKind.Dml;
        Table = null;
        Timing = TriggerTiming.Before;
        OnInsert = true;
        OnUpdate = false;
        OnDelete = false;
        DatabaseEvent = "CONNECT";
        DdlEvents = "ANY DDL STATEMENT";
        Active = true;
        PositionText = "0";
        IsExternal = false;
        IsSystem = false;
        ReadOnlyNotice = string.Empty;
        Body = StarterBody;
        Description = string.Empty;
        SqlSecurity = string.Empty;
    }

    protected override async Task PrepareNewAsync(IDatabaseSession session)
    {
        var tables = await session.ListObjectsAsync(DatabaseObjectType.Table);
        var views = await session.ListObjectsAsync(DatabaseObjectType.View);
        Relations.Clear();
        foreach (var relation in tables.Concat(views).Select(o => o.Name).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            Relations.Add(relation);
    }

    protected override IReadOnlyList<string> BuildStatements()
    {
        var statements = new List<string>();
        _lastBodyStartOffset = 0;

        if (IsSystem)
            return statements;

        if (IsExternal)
        {
            if (_loaded is not null && Name is { } externalName)
            {
                if (Active != _loaded.Active)
                    statements.Add($"alter trigger {Ddl.Quote(externalName)} {(Active ? "active" : "inactive")}");
                if (Description != (_loaded.Description ?? string.Empty))
                    statements.Add(Ddl.Comment("trigger", externalName, Description));
            }
            return statements;
        }

        if (!int.TryParse(PositionText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var position) || position < 0)
            return statements;

        var trimmedBody = NormalizeBody(Body);
        if (IsNew)
        {
            if (string.IsNullOrWhiteSpace(NewName) || trimmedBody.Length == 0 || !HasValidEventClause())
                return statements;

            var name = NewObjectName;
            statements.Add(BuildTriggerStatement("create trigger", name, position, trimmedBody, out _lastBodyStartOffset));
            if (!string.IsNullOrWhiteSpace(Description))
                statements.Add(Ddl.Comment("trigger", name, Description));
            return statements;
        }

        if (_loaded is null || Name is not { } existing || trimmedBody.Length == 0 || !HasValidEventClause())
            return statements;

        var activeChanged = Active != _loaded.Active;
        var structureOrBodyChanged = Timing != _loaded.Timing
            || position != _loaded.Position
            || SqlSecurity != (_loaded.SqlSecurity ?? string.Empty)
            || trimmedBody != NormalizeBody(_loaded.Source ?? string.Empty)
            || (Kind == TriggerKind.Dml && (OnInsert != _loaded.OnInsert || OnUpdate != _loaded.OnUpdate || OnDelete != _loaded.OnDelete))
            || (Kind == TriggerKind.Database && DatabaseEvent != _loaded.DatabaseEvent)
            || (Kind == TriggerKind.Ddl && !string.Equals(DdlEvents.Trim(), (_loaded.DdlEvents ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase));

        if (structureOrBodyChanged)
            statements.Add(BuildTriggerStatement("create or alter trigger", existing, position, trimmedBody, out _lastBodyStartOffset));
        else if (activeChanged)
            statements.Add($"alter trigger {Ddl.Quote(existing)} {(Active ? "active" : "inactive")}");

        if (Description != (_loaded.Description ?? string.Empty))
            statements.Add(Ddl.Comment("trigger", existing, Description));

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

    private bool HasValidEventClause() => Kind switch
    {
        TriggerKind.Dml => !string.IsNullOrEmpty(Table) && (OnInsert || OnUpdate || OnDelete),
        TriggerKind.Database => !string.IsNullOrWhiteSpace(DatabaseEvent),
        TriggerKind.Ddl => !string.IsNullOrWhiteSpace(DdlEvents),
        _ => false,
    };

    private string BuildTriggerStatement(string verb, string name, int position, string body, out int bodyStartOffset)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(verb).Append(' ').Append(Ddl.Quote(name));

        var state = Active ? "active" : "inactive";
        var timing = Timing == TriggerTiming.Before ? "before" : "after";

        switch (Kind)
        {
            case TriggerKind.Dml:
                var actions = new List<string>(3);
                if (OnInsert) actions.Add("insert");
                if (OnUpdate) actions.Add("update");
                if (OnDelete) actions.Add("delete");
                sb.Append(" for ").Append(Ddl.Quote(Table!)).AppendLine();
                sb.Append(state).Append(' ').Append(timing).Append(' ').Append(string.Join(" or ", actions))
                  .Append(" position ").Append(position);
                break;

            case TriggerKind.Database:
                sb.AppendLine();
                sb.Append(state).Append(" on ").Append(DatabaseEvent.ToLowerInvariant())
                  .Append(" position ").Append(position);
                break;

            case TriggerKind.Ddl:
                sb.AppendLine();
                sb.Append(state).Append(' ').Append(timing).Append(' ').Append(DdlEvents.Trim())
                  .Append(" position ").Append(position);
                break;
        }

        if (!string.IsNullOrEmpty(SqlSecurity))
            sb.AppendLine().Append("sql security ").Append(SqlSecurity.ToLowerInvariant());

        sb.AppendLine().Append("as").AppendLine();
        bodyStartOffset = sb.Length;
        sb.Append(body);
        return sb.ToString();
    }

    private static string NormalizeBody(string body) =>
        body.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
}
