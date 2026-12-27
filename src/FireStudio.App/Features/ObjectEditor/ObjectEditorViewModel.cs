using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.ObjectEditor;

// A document that edits one database object, or creates a new one. Subclasses hold the form and
// turn it into DDL; this class loads the object, shows the DDL the form would run, applies it in
// one transaction and reverts the form.
public abstract partial class ObjectEditorViewModel : DocumentViewModel, IDatabaseDocument
{
    private string? _lastApplied;
    private string? _cursorStatus;

    protected ObjectEditorViewModel(ActiveConnection connection, string databaseName, DatabaseObjectType type, string? name)
        : base(ContentIdFor(connection, type, name), TitleFor(databaseName, type, name))
    {
        Connection = connection;
        DatabaseName = databaseName;
        Type = type;
        Name = name;
    }

    public ActiveConnection Connection { get; }

    public string DatabaseName { get; }

    public DatabaseObjectType Type { get; }

    public override DocumentIcon Icon => IconFor(Type);

    internal static DocumentIcon IconFor(DatabaseObjectType type) => type switch
    {
        DatabaseObjectType.Table => DocumentIcon.Table,
        DatabaseObjectType.View => DocumentIcon.View,
        DatabaseObjectType.Procedure => DocumentIcon.Procedure,
        DatabaseObjectType.Function => DocumentIcon.Function,
        DatabaseObjectType.Package => DocumentIcon.Package,
        DatabaseObjectType.Trigger => DocumentIcon.Trigger,
        DatabaseObjectType.Generator => DocumentIcon.Generator,
        DatabaseObjectType.Domain => DocumentIcon.Domain,
        DatabaseObjectType.Exception => DocumentIcon.Exception,
        DatabaseObjectType.Role => DocumentIcon.Role,
        DatabaseObjectType.Index => DocumentIcon.Index,
        _ => DocumentIcon.None,
    };

    public override bool HasUnsavedChanges => HasChanges;

    public override string? StatusCursorText => _cursorStatus;

    // 1-based line of the caret, for the editors that have a code body.
    public int CaretLine { get; private set; } = 1;

    // What the debugger shows in an editor with a code body (IDebuggableDocument, implemented by the procedure and
    // trigger editors): the statements of a paused run, the breakpoint lines, the hover lookup and scrolling.
    [ObservableProperty]
    public partial DebugPresentation? Presentation { get; set; }

    private IReadOnlyList<Breakpoint> _breakpoints = [];
    private bool _syncingBreakpoints;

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

    [ObservableProperty]
    public partial IReadOnlyList<int> BreakpointLines { get; set; } = [];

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

    public event EventHandler<(int Line, string Mode)>? BreakpointEditRequested;

    public void RequestBreakpointEdit(int line, string mode = "edit") => BreakpointEditRequested?.Invoke(this, (line, mode));

    public Func<string, string?>? ValueLookup { get; set; }

    public event EventHandler<int>? RevealRequested;

    public void Reveal(int offset) => RevealRequested?.Invoke(this, offset);

    public event EventHandler<(int Start, int Length)>? SpanRevealRequested;

    public void RevealSpan(int start, int length) => SpanRevealRequested?.Invoke(this, (start, length));

    // A debug run's marks arrived or left: the body is read-only while they show.
    protected virtual void OnDebugPresentationChanged()
    {
    }

    partial void OnPresentationChanged(DebugPresentation? value) => OnDebugPresentationChanged();

    internal void UpdateCursor(int line, int column, int selectionLength, int cursorCount = 1)
    {
        CaretLine = Math.Max(1, line);
        var next = FormatCursorStatus(Math.Max(1, line), Math.Max(1, column), Math.Max(0, selectionLength), cursorCount);
        if (_cursorStatus == next)
            return;
        _cursorStatus = next;
        OnPropertyChanged(nameof(StatusCursorText));
    }

    // The object's stored name; null until a new object has been created.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNew), nameof(HeaderName), nameof(SupportsVersionHistory))]
    [NotifyCanExecuteChangedFor(nameof(DropCommand), nameof(ViewHistoryCommand))]
    public partial string? Name { get; private set; }

    public bool IsNew => Name is null;

    public bool SupportsVersionHistory => !IsNew && ObjectVersionHistoryStore.IsTrackedObjectType(Type);

    // The header above the form: the object's name, or "New generator".
    public string HeaderName => Name ?? string.Format(CultureInfo.CurrentCulture, Strings.Editor_NewHeader, KindName(Type));

    // The line above the header: "Generator · employee.fdb".
    public string Caption => string.Format(CultureInfo.CurrentCulture, Strings.Editor_Caption,
        CultureInfo.CurrentCulture.TextInfo.ToTitleCase(KindName(Type)), DatabaseName);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand), nameof(RevertCommand), nameof(DropCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; protected set; }

    // What the last Apply did, shown until the form changes again.
    [ObservableProperty]
    public partial string? StatusText { get; private set; }

    // Whether Apply has something to run: the form differs from the object (or the object is new).
    public bool HasChanges => BuildStatements().Count > 0;

    // The DDL Apply would run, as a script for the preview; a note when there is nothing to run.
    public string Script => HasChanges ? Ddl.Script(BuildStatements()) : Strings.Editor_NoChanges;

    // Raised after Apply succeeded, so the explorer can show the new or changed object.
    public event EventHandler? Applied;

    public event EventHandler<string>? AppliedScript;

    public event EventHandler? HistoryRequested;

    // Whether the editor's form fills the viewport height (code-heavy editors) instead of
    // scrolling in a fixed-width form column.
    public virtual bool FillsViewport => false;

    // Applies editor preferences (font size, completion) to editors that embed a code editor.
    public virtual void ApplySettings(AppSettings settings) { }

    // Called when Apply fails with a database error, so code editors can jump to the error location.
    protected virtual void OnApplyFailed(CoreException ex, IReadOnlyList<string> statements) { }

    public static string ContentIdFor(ActiveConnection connection, DatabaseObjectType type, string? name) =>
        name is null
            ? $"editor:{connection.Id}:{type}:new:{Guid.NewGuid():N}"
            : $"editor:{connection.Id}:{type}:{name}";

    // The noun for an object type, as used in titles and menus ("generator", "table").
    public static string KindName(DatabaseObjectType type) => type switch
    {
        DatabaseObjectType.Table => Strings.ObjectKind_Table,
        DatabaseObjectType.View => Strings.ObjectKind_View,
        DatabaseObjectType.Index => Strings.ObjectKind_Index,
        DatabaseObjectType.Domain => Strings.ObjectKind_Domain,
        DatabaseObjectType.Exception => Strings.ObjectKind_Exception,
        DatabaseObjectType.Generator => Strings.ObjectKind_Generator,
        DatabaseObjectType.Procedure => Strings.ObjectKind_Procedure,
        DatabaseObjectType.Function => Strings.ObjectKind_Function,
        DatabaseObjectType.Package => Strings.ObjectKind_Package,
        DatabaseObjectType.Trigger => Strings.ObjectKind_Trigger,
        DatabaseObjectType.Role => Strings.ObjectKind_Role,
        _ => type.ToString().ToLowerInvariant(),
    };

    internal static string TitleFor(string databaseName, DatabaseObjectType type, string? name) =>
        name is null
            ? string.Format(CultureInfo.CurrentCulture, Strings.Editor_NewTitle, KindName(type), databaseName)
            : $"{name} ({databaseName})";

    // Reads the object into the form; a new object starts from its defaults.
    public async Task LoadAsync()
    {
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            if (Name is { } name)
            {
                await LoadAsync(Connection.Session, name);
            }
            else
            {
                ResetForNew();
                await PrepareNewAsync(Connection.Session);
            }
        }
        catch (CoreException ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
            FormChanged();
        }
    }

    // Raised when the user asks to drop the object; the shell confirms, drops and closes the editor.
    public event EventHandler? DropRequested;

    [RelayCommand(CanExecute = nameof(CanDrop))]
    private void Drop() => DropRequested?.Invoke(this, EventArgs.Empty);

    private bool CanDrop() => !IsNew && !IsBusy && !Connection.IsReadOnly;

    // Optional confirmation hook (e.g. for production databases), set by the shell when opening an editor.
    public Func<IReadOnlyList<string>, bool>? ConfirmApply { get; set; }

    // Shows an error that happened outside the editor, such as a refused drop.
    public void ShowError(string message) => ErrorMessage = message;

    // Fills the form from the database, recording what it holds so changes can be told apart.
    protected abstract Task LoadAsync(IDatabaseSession session, string name);

    // Puts a new object's form back to its starting values.
    protected abstract void ResetForNew();

    // Reads what a new object's form offers to choose from (an index's tables, ...).
    protected virtual Task PrepareNewAsync(IDatabaseSession session) => Task.CompletedTask;

    // The DDL that makes the database match the form, in order; empty when nothing would change.
    protected abstract IReadOnlyList<string> BuildStatements();

    // The stored name of a new object, as typed in the form.
    protected abstract string NewObjectName { get; }

    // For subclasses: call when a form field changes, so the preview and commands follow.
    protected void FormChanged()
    {
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(Script));
        ApplyCommand.NotifyCanExecuteChanged();
        RevertCommand.NotifyCanExecuteChanged();
        if (_lastApplied is not null && HasChanges)
            StatusText = _lastApplied = null;
    }

    private bool CanApply() => !IsBusy && HasChanges && !Connection.IsReadOnly;

    // Runs the DDL in one transaction: all of it or none. Then reloads the object from the database,
    // so the form shows what was stored.
    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        var statements = BuildStatements();
        if (Connection.IsProduction && ConfirmApply is { } confirm && !confirm(statements))
            return;
        var appliedDdl = string.Join(Environment.NewLine + Environment.NewLine, statements);
        var name = Name ?? NewObjectName;
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            using var transaction = await Connection.Session.BeginTransactionAsync();
            foreach (var statement in statements)
                await transaction.ExecuteAsync(statement);
            await transaction.CommitAsync();
        }
        catch (CoreException ex)
        {
            ErrorMessage = ex.Message;
            OnApplyFailed(ex, statements);
            IsBusy = false;
            FormChanged();
            return;
        }

        if (Name is null)
        {
            Name = name;
            Title = $"{name} ({DatabaseName})";
        }

        IsBusy = false;
        await LoadAsync();
        StatusText = _lastApplied = string.Format(CultureInfo.CurrentCulture, Strings.Editor_Applied, statements.Count);
        Applied?.Invoke(this, EventArgs.Empty);
        AppliedScript?.Invoke(this, appliedDdl);
    }

    private bool CanViewHistory() => SupportsVersionHistory;

    [RelayCommand(CanExecute = nameof(CanViewHistory))]
    private void ViewHistory() => HistoryRequested?.Invoke(this, EventArgs.Empty);

    private bool CanRevert() => !IsBusy && HasChanges;

    // Puts the form back to what the database holds (or, for a new object, to its defaults).
    [RelayCommand(CanExecute = nameof(CanRevert))]
    private Task RevertAsync()
    {
        ErrorMessage = null;
        return LoadAsync();
    }
}
