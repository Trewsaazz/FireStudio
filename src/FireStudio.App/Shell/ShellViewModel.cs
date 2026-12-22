using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.CommandPalette;
using FireStudio.App.Features.DatabaseDesigner;
using FireStudio.App.Features.Security;
using FireStudio.App.Features.DatabaseDocumentation;
using FireStudio.App.Features.DatabaseProperties;
using FireStudio.App.Features.DataTransfer;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.FindInTabs;
using FireStudio.App.Features.History;
using FireStudio.App.Features.Maintenance;
using FireStudio.App.Features.Monitoring;
using FireStudio.App.Features.Metadata;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.Output;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.QueryBuilder;
using FireStudio.App.Features.SavedQueries;
using FireStudio.App.Features.SchemaCompare;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Features.TableData;
using FireStudio.App.Features.TableDataCompare;
using FireStudio.App.Features.Welcome;
using FireStudio.App.Licensing;
using FireStudio.App.Resources;
using FireStudio.Bridge;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Shell;

public sealed partial class ShellViewModel : ObservableObject, IDebugDocumentHost
{
    private readonly WelcomeViewModel _welcome;
    private readonly ConnectionCoordinator _coordinator;
    private readonly ExplorerViewModel _explorer;
    private readonly IDialogService _dialogs;
    private readonly IScriptDatabases? _scriptDatabases;
    private readonly ConnectionManager _connections;
    private readonly SqlSessionStore _session;
    private readonly QueryBuilderSessionStore _builderSession;
    private readonly WorkspaceSessionStore _workspaceSession;
    private readonly SettingsStore _settings;
    private readonly SavedConnections _saved;
    private readonly SavedQueryStore _savedQueries;
    private readonly SavedQueryLocalStateStore _savedQueryLocalState;
    private readonly ObjectVersionHistoryStore _objectHistory;
    private readonly TableViewStateStore _tableViewState;
    private readonly ILicenseService _license;
    private readonly TimeProvider _clock;
    private readonly QueryHistoryViewModel _history;
    private readonly DebuggerViewModel _debugger;
    private readonly DependenciesViewModel _dependencies;
    private readonly ILogger<ShellViewModel> _logger;
    private int _lastSqlEditorNumber;
    private int _lastQueryBuilderNumber;
    private int _lastCompareNumber;
    private int _lastTableCompareNumber;
    private int _lastMultiDbNumber;
    private IRelayCommand? _watchedRun;
    private IRelayCommand? _watchedRunScript;
    private IRelayCommand? _watchedRunFromCaret;
    private IRelayCommand? _watchedExplainPlan;
    private IRelayCommand? _watchedProfileSql;
    private IRelayCommand? _watchedContinueScript;
    private DocumentViewModel? _watchedDocument;
    private readonly HashSet<(ActiveConnection Connection, DatabaseObjectType Type, string Name)> _pendingDrops = [];
    private readonly List<DocumentViewModel> _mruDocuments = [];
    private readonly List<ClosedTabEntry> _closedTabs = [];

    private abstract record ClosedTabEntry;
    private sealed record ClosedSqlTab(SqlEditorTarget Target, string Text, string? FilePath) : ClosedTabEntry;
    private sealed record ClosedTableDataTab(Guid ConnectionId, string TableName, DatabaseObjectType ObjectType) : ClosedTabEntry;
    private sealed record ClosedObjectEditorTab(Guid ConnectionId, string DatabaseName, DatabaseObjectType ObjectType, string ObjectName) : ClosedTabEntry;

    public ShellViewModel(
        CommandRegistry commands,
        ConnectionCoordinator coordinator,
        ConnectionManager connections,
        RecentConnections recent,
        ExplorerViewModel explorer,
        OutputViewModel output,
        DependenciesViewModel dependencies,
        DebuggerViewModel debugger,
        IDialogService dialogs,
        QueryHistoryViewModel history,
        SqlSessionStore session,
        QueryBuilderSessionStore builderSession,
        SettingsStore settings,
        SavedConnections saved,
        ILicenseService license,
        TimeProvider clock,
        ILogger<ShellViewModel> logger,
        IScriptDatabases? scriptDatabases = null,
        SavedQueryStore? savedQueries = null,
        SavedQueryLocalStateStore? savedQueryLocalState = null,
        ObjectVersionHistoryStore? objectHistory = null,
        IToastService? toasts = null,
        TableViewStateStore? tableViewState = null,
        WorkspaceSessionStore? workspaceSession = null)
    {
        Commands = commands;
        _session = session;
        _builderSession = builderSession;
        _workspaceSession = workspaceSession ?? new WorkspaceSessionStore(
            Path.Combine(Path.GetDirectoryName(Path.GetFullPath(session.FilePath))!, "workspace-tabs.json"),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<WorkspaceSessionStore>.Instance);
        _settings = settings;
        _saved = saved;
        _savedQueries = savedQueries ?? new SavedQueryStore(null, Microsoft.Extensions.Logging.Abstractions.NullLogger<SavedQueryStore>.Instance);
        _savedQueryLocalState = savedQueryLocalState ?? new SavedQueryLocalStateStore(null, Microsoft.Extensions.Logging.Abstractions.NullLogger<SavedQueryLocalStateStore>.Instance);
        _objectHistory = objectHistory ?? new ObjectVersionHistoryStore();
        _tableViewState = tableViewState ?? new TableViewStateStore(
            Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settings.FilePath))!, "table-view-state.json"));
        _objectHistory.MaxVersionsPerObject = settings.Current.ObjectHistoryMaxVersions;
        Toasts = toasts ?? new ToastService(settings, clock, enableAutoDismissTimer: false);
        _license = license;
        _clock = clock;
        settings.Changed += (_, e) =>
        {
            if (e.Current.KeymapPreset != e.Previous.KeymapPreset || !Equals(e.Current.KeymapOverrides, e.Previous.KeymapOverrides))
                Keymaps.Apply(Commands, e.Current);
            if (e.Current.FoldMenu != e.Previous.FoldMenu)
                OnPropertyChanged(nameof(FoldMenu));
            _objectHistory.MaxVersionsPerObject = e.Current.ObjectHistoryMaxVersions;
            foreach (var table in Documents.OfType<TableDataViewModel>())
            {
                table.RowsPerPage = e.Current.TablePageSize;
                table.RememberColumnLayout = e.Current.RememberColumnLayout;
            }
            foreach (var editor in Documents.OfType<SqlEditorViewModel>())
                ApplySettings(editor);
            foreach (var builder in Documents.OfType<QueryBuilderViewModel>())
                builder.KeywordCase = settings.Current.KeywordCase;
            foreach (var editor in Documents.OfType<ObjectEditorViewModel>())
                editor.ApplySettings(settings.Current);
            foreach (var source in Documents.OfType<PsqlSourceDocumentViewModel>())
                source.ApplySettings(settings.Current);
            foreach (var compare in Documents.OfType<DatabaseCompareViewModel>())
                compare.EditorFontSize = settings.Current.EditorFontSize;
        };
        _history = history;
        _debugger = debugger;
        _dependencies = dependencies;
        debugger.Host = this;
        _logger = logger;
        _coordinator = coordinator;
        _explorer = explorer;
        _dialogs = dialogs;
        _scriptDatabases = scriptDatabases;
        _connections = connections;
        Recent = recent;

        OpenSqlFileCommand = new RelayCommand(OpenSqlFile, () => explorer.NewSqlEditorCommand.CanExecute(null));
        RunScriptFileCommand = new AsyncRelayCommand(OpenScriptRunAsync, () => explorer.NewSqlEditorCommand.CanExecute(null));
        explorer.NewSqlEditorCommand.CanExecuteChanged += (_, _) =>
        {
            OpenSqlFileCommand.NotifyCanExecuteChanged();
            RunScriptFileCommand.NotifyCanExecuteChanged();
        };
        SaveCommand = new RelayCommand(() => ActiveSqlEditor?.Save(), () => ActiveSqlEditor is { IsFileRun: false });
        SaveAsCommand = new RelayCommand(() => ActiveSqlEditor?.SaveAs(), () => ActiveSqlEditor is { IsFileRun: false });
        RunCommand = new RelayCommand(
            () => ActiveRunCommand?.Execute(null),
            () => ActiveRunCommand?.CanExecute(null) == true);
        RunScriptCommand = new RelayCommand(
            () => ActiveSqlEditor?.RunScriptCommand.Execute(null),
            () => ActiveSqlEditor?.RunScriptCommand.CanExecute(null) == true);
        RunFromCaretCommand = new RelayCommand(
            () => ActiveSqlEditor?.RunFromCaretCommand.Execute(null),
            () => ActiveSqlEditor?.RunFromCaretCommand.CanExecute(null) == true);
        ExplainPlanCommand = new RelayCommand(
            () => ActiveSqlEditor?.ExplainPlanCommand.Execute(null),
            () => ActiveSqlEditor?.ExplainPlanCommand.CanExecute(null) == true);
        ProfileSqlCommand = new RelayCommand(
            () => ActiveSqlEditor?.ProfileCommand.Execute(null),
            () => ActiveSqlEditor?.ProfileCommand.CanExecute(null) == true);
        ContinueScriptCommand = new RelayCommand(
            () => ActiveSqlEditor?.ContinueCommand.Execute(null),
            () => ActiveSqlEditor?.ContinueCommand.CanExecute(null) == true);
        FormatCommand = new RelayCommand(() => ActiveSqlEditor?.FormatCommand.Execute(null), () => ActiveSqlEditor is { IsFileRun: false });
        SaveToLibraryCommand = new RelayCommand(SaveToLibraryFromEditor, () => ActiveSqlEditor is { IsFileRun: false });
        CompareSqlTabsCommand = new RelayCommand(OpenSqlTextCompare, () => GetSqlCompareItems().Count >= 2);

        explorer.OpenDataRequested += (_, node) => OpenTableData(node);
        explorer.EditObjectRequested += (_, node) => OpenEditor(node.Database, node.Type, node.Name);
        explorer.ViewSourceRequested += (_, node) => _ = ShowSourceAsync(node.Database, node.Type, node.Name);
        explorer.NewObjectRequested += (_, folder) => OpenEditor(folder.Database, folder.Type, name: null);
        explorer.DropObjectRequested += (_, node) => _ = DropObjectAsync(node.Database, node.Type, node.Name);
        explorer.ShowDependenciesRequested += (_, node) => ShowDependencies(dependencies, node);
        explorer.ExtractMetadataRequested += (_, node) => _ = ExtractMetadataAsync(node);
        explorer.SearchMetadataRequested += (_, node) => SearchMetadata(node);
        explorer.ShowPropertiesRequested += (_, database) => OpenProperties(database);
        explorer.CompareSchemasRequested += (_, database) => OpenDatabaseCompare(database);
        explorer.CompareTableDataRequested += (_, table) => OpenTableDataCompare(table.Database.Active, table.Name);
        explorer.CountRowsRequested += node => CountTableRowsAsync(output, node);
        explorer.GenerateDatabaseDocumentationRequested += (_, database) => OpenDatabaseDocumentation(database);
        explorer.OpenDatabaseDesignerRequested += (_, database) => OpenDatabaseDesigner(database);
        explorer.OpenSecurityRequested += (_, database) => OpenSecurity(database);
        explorer.OpenMaintenanceRequested += (_, database) => OpenMaintenance(database);
        explorer.OpenActiveTransactionsRequested += (_, database) => OpenActiveTransactions(database);
        explorer.OpenSqlMonitorRequested += (_, database) => OpenSqlMonitor(database);
        explorer.OpenTraceRequested += (_, database) => OpenTrace(database);
        explorer.OpenCodeAnalyzerRequested += (_, database) => OpenCodeAnalyzer(database);
        explorer.OpenIndexStatisticsRequested += (_, database) => OpenIndexStatistics(database);
        explorer.OpenDatabaseStatisticsRequested += (_, database) => OpenDatabaseStatistics(database);
        explorer.NewSqlEditorRequested += (_, database) => NewSqlEditor(database);
        explorer.NewQueryBuilderRequested += (_, database) => NewQueryBuilder(database);
        explorer.PinSavedQueryRequested += (_, database) => PinSavedQueryToDatabase(database);
        explorer.OpenFavouriteQueryRequested += (_, fav) => OpenSavedQueryInEditorForDatabase(fav.Entry, fav.Database);
        explorer.RunFavouriteQueryRequested += (_, fav) => _ = RunSavedQueryForDatabaseAsync(fav.Entry, fav.Database);
        explorer.SetSavedQueriesProvider(GetSearchableSavedQueries);
        _savedQueries.Changed += (_, _) => explorer.RefreshAllFavourites();
        explorer.OpenInQueryBuilderRequested += (_, node) =>
        {
            if (NewQueryBuilder(node.Database) is { } builder)
                _ = builder.AddTableAsync(node.Name);
        };
        explorer.GenerateSqlRequested += (_, request) => _ = GenerateSqlAsync(request.Node, request.Kind);
        explorer.PropertyChanged += (_, e) =>
        {
            // The panel follows the object selected in the explorer.
            if (e.PropertyName == nameof(ExplorerViewModel.SelectedNode) && SubjectOf(explorer.SelectedNode as ObjectNode) is { } subject)
                _ = dependencies.FollowAsync(subject);
        };
        connections.Removed += (_, connection) => CloseDocumentsOf(connection);
        connections.ConfirmDisconnect = async connection =>
        {
            var debugConfirmed = _debugger.IsDebugging(connection);
            if (debugConfirmed && !_debugger.ConfirmStopForDisconnect(connection))
                return false;
            var unsaved = Documents.Any(d => d is IDatabaseDocument { HasChanges: true } open && open.Connection == connection);
            if (unsaved && !_dialogs.Confirm(Strings.Disconnect_DiscardTitle, Strings.Disconnect_DiscardPrompt))
                return false;
            if (!await EndTransactionsAsync(Documents.OfType<SqlEditorViewModel>().Where(editor => editor.Connection == connection).ToList()))
                return false;
            if (debugConfirmed && _debugger.IsDebugging(connection))
                await _debugger.StopAsync();
            await Task.WhenAll(Documents.OfType<TableDataViewModel>().Where(table => table.Connection == connection)
                .Select(table => table.StopAsync()));
            return true;
        };
        connections.Added += (_, _) => NotifyConnectionPropertiesChanged();
        // Created, changed or dropped objects show in the explorer, wherever the DDL came from.
        connections.Added += (_, connection) =>
        {
            connection.SchemaChanged += (_, type) =>
            {
                _ = _explorer.ReloadFolderAsync(connection, type);
                if (Documents.OfType<DatabaseDesignerViewModel>().FirstOrDefault(designer => designer.Connection == connection) is { } designer &&
                    designer.RefreshCommand.CanExecute(null))
                    _ = designer.RefreshCommand.ExecuteAsync(null);
            };
            _ = AttachPendingWorkspaceTabsAsync(connection);
        };
        connections.Removed += (_, _) => NotifyConnectionPropertiesChanged();
        saved.Updated += (_, _) => NotifyConnectionPropertiesChanged();
        CoreVersion = CoreInfo.Version;
        AppVersion = App.InstalledVersion();

        FindInTabs = new FindInTabsViewModel(() => Documents, doc => ActiveDocument = doc, _dialogs);
        Tools = [explorer, output, dependencies, history, debugger, FindInTabs];
        history.InsertRequested += (_, entry) => InsertFromHistory(entry);
        history.OpenRequested += (_, entry) => OpenFromHistory(entry);
        history.SaveToLibraryRequested += (_, entry) => SaveToLibraryFromHistory(entry);

        RegisterCommands(explorer, output, dependencies, history, debugger);
        Keymaps.Apply(Commands, settings.Current);
        Commands.GesturesChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(PreferencesTooltip));
            OnPropertyChanged(nameof(CommandPaletteTooltip));
        };

        CommandPalette = new CommandPaletteViewModel(
            Commands,
            connections,
            explorer,
            saved,
            recent,
            OpenObjectFromPalette,
            FocusDatabaseFromPalette,
            item => _ = OpenSavedAsync(item),
            item => _ = OpenRecentAsync(item),
            GetSearchableSavedQueries,
            entry => OpenSavedQueryInEditor(entry));

        _welcome = new WelcomeViewModel(
            AppVersion,
            recent,
            saved,
            OpenRecentCommand,
            OpenSavedCommand,
            Commands["file.connect"],
            OpenLocalFileCommand,
            Commands,
            license,
            clock,
            Commands["tools.setupWizard"]);
        Documents.CollectionChanged += (_, _) =>
        {
            for (var i = _mruDocuments.Count - 1; i >= 0; i--)
            {
                if (!Documents.Contains(_mruDocuments[i]))
                    _mruDocuments.RemoveAt(i);
            }
            OnPropertyChanged(nameof(HasNoOpenDocuments));
            CompareSqlTabsCommand.NotifyCanExecuteChanged();
            SwitchRecentTabCommand.NotifyCanExecuteChanged();
            FindInTabs.RefreshIfActive();
            OnSessionChanged();
        };

        logger.LogInformation("FireStudio v{AppVersion} started (core v{CoreVersion})", AppVersion, CoreVersion);
    }

    public WelcomeViewModel Welcome => _welcome;

    public bool HasNoOpenDocuments => Documents.Count == 0;

    public CommandRegistry Commands { get; }

    public CommandPaletteViewModel CommandPalette { get; }

    public IToastService Toasts { get; }

    public bool IsWindowActive { get; set; } = true;

    public bool FoldMenu => _settings.Current.FoldMenu;

    // The Debug panel: the status bar and the Debug menu follow it.
    public DebuggerViewModel Debugger => _debugger;

    public FindInTabsViewModel FindInTabs { get; }

    // Recently used databases, newest first (File > Recent Connections and the welcome page).
    public RecentConnections Recent { get; }

    public string CoreVersion { get; }

    public string AppVersion { get; }

    public ObservableCollection<ToolViewModel> Tools { get; }

    public ObservableCollection<DocumentViewModel> Documents { get; } = [];

    [ObservableProperty]
    public partial DocumentViewModel? ActiveDocument { get; set; }

    private Dictionary<string, bool>? _preFocusToolVisibility;

    [ObservableProperty]
    public partial bool IsFocusMode { get; private set; }

    private SqlEditorViewModel? ActiveSqlEditor => ActiveDocument as SqlEditorViewModel;

    // What Run (Ctrl+Enter) does in the active tab: run the SQL tab's statement, or the builder's query.
    private IRelayCommand? ActiveRunCommand => ActiveDocument switch
    {
        SqlEditorViewModel editor => editor.RunCommand,
        QueryBuilderViewModel builder => builder.RunCommand,
        _ => null,
    };

    // File > Open SQL File (Ctrl+O): opens a .sql file in a SQL editor on the selected database.
    public RelayCommand OpenSqlFileCommand { get; }

    public AsyncRelayCommand RunScriptFileCommand { get; }

    // Save (Ctrl+S) and Save As for the active SQL editor.
    public RelayCommand SaveCommand { get; }

    public RelayCommand SaveAsCommand { get; }

    // Query > Run (Ctrl+Enter) in the active SQL editor.
    public RelayCommand RunCommand { get; }

    public RelayCommand RunScriptCommand { get; }

    public RelayCommand RunFromCaretCommand { get; }

    public RelayCommand ExplainPlanCommand { get; }
    public RelayCommand ProfileSqlCommand { get; }

    public RelayCommand ContinueScriptCommand { get; }

    // Query > Format (Ctrl+Shift+F) in the active SQL editor.
    public RelayCommand FormatCommand { get; }

    public RelayCommand SaveToLibraryCommand { get; }

    public RelayCommand CompareSqlTabsCommand { get; }

    [ObservableProperty]
    public partial WindowProgressState WindowProgressState { get; private set; }

    [ObservableProperty]
    public partial double WindowProgressValue { get; private set; }

    public event EventHandler? AttentionRequested;

    // The tooltip and accessible name of the Preferences gear at the bottom of the activity bar, with the
    // command's shortcut: "Preferences (Ctrl+,)".
    public string PreferencesTooltip =>
        string.Format(CultureInfo.CurrentCulture, Strings.ActivityBar_Preferences, Commands["tools.preferences"].GestureText);

    public string CommandPaletteTooltip =>
        Commands["shell.commandPalette"].GestureText is { Length: > 0 } gesture
            ? string.Format(CultureInfo.CurrentCulture, Strings.CommandPalette_TitleBarTooltip, gesture)
            : Strings.Command_CommandPalette;

    // The database shown in the title bar: the active document's, or the only open one when the
    // active document has none (the welcome page). Null when it would be ambiguous or none is open.
    public string? ActiveConnectionName => ActiveDatabaseNode?.Name;

    public string? ActiveConnectionColor => ActiveDatabaseNode?.ColorTag;

    public bool HasActiveConnection => ActiveDatabaseNode is not null;

    public string StatusText
    {
        get
        {
            if (ActiveDatabaseNode is not { Active: { } active } node)
                return Strings.Status_Ready;

            var details = active.Session.Details;
            var charset = string.IsNullOrWhiteSpace(active.Session.Settings.Charset) ? "NONE" : active.Session.Settings.Charset;
            return string.Format(CultureInfo.CurrentCulture, Strings.Status_Connection,
                node.Name, details.ServerVersion, details.OdsMajor, details.OdsMinor, charset);
        }
    }

    public bool IsActiveTransactionOpen => ActiveSqlEditor?.IsInTransaction == true;

    public string? StatusCursorText => ActiveDocument?.StatusCursorText;
    public string? StatusFileFormatText => ActiveDocument?.StatusFileFormatText;

    public string? StatusQueryText => ActiveDocument?.StatusQueryText;

    private DatabaseNodeViewModel? ActiveDatabaseNode
    {
        get
        {
            var connected = _explorer.Databases.Where(database => database.IsConnected).ToList();
            if (ActiveDocument is IDatabaseDocument doc)
                return connected.FirstOrDefault(database => database.Active == doc.Connection);
            if (ActiveDocument is SqlEditorViewModel { Connection: { } editorConnection })
                return connected.FirstOrDefault(database => database.Active == editorConnection);
            if (ActiveDocument is QueryBuilderViewModel { Connection: { } builderConnection })
                return connected.FirstOrDefault(database => database.Active == builderConnection);

            return connected.Count == 1 ? connected[0] : null;
        }
    }

    private void NotifyConnectionPropertiesChanged()
    {
        OnPropertyChanged(nameof(ActiveConnectionName));
        OnPropertyChanged(nameof(ActiveConnectionColor));
        OnPropertyChanged(nameof(HasActiveConnection));
        OnPropertyChanged(nameof(StatusText));
    }

    partial void OnActiveDocumentChanged(DocumentViewModel? value)
    {
        if (value is not null && Documents.Contains(value))
        {
            _mruDocuments.Remove(value);
            _mruDocuments.Insert(0, value);
        }
        OnSessionChanged();
        _debugger.NotifyActiveDocumentChanged();
        _history.CurrentTarget = (value as SqlEditorViewModel)?.Target;
        NotifyConnectionPropertiesChanged();
        OnPropertyChanged(nameof(IsActiveTransactionOpen));
        OnPropertyChanged(nameof(StatusCursorText));
        OnPropertyChanged(nameof(StatusFileFormatText));
        OnPropertyChanged(nameof(StatusQueryText));

        if (_watchedDocument is not null)
            _watchedDocument.PropertyChanged -= OnActiveDocumentPropertyChanged;
        (_watchedDocument as MonitorViewModel)?.SetSelected(false);
        _watchedDocument = value;
        if (_watchedDocument is not null)
            _watchedDocument.PropertyChanged += OnActiveDocumentPropertyChanged;
        (value as MonitorViewModel)?.SetSelected(true);

        // Run follows the active tab's (connected, not already running).
        if (_watchedRun is not null)
            _watchedRun.CanExecuteChanged -= OnEditorRunChanged;
        _watchedRun = ActiveRunCommand;
        if (_watchedRun is not null)
            _watchedRun.CanExecuteChanged += OnEditorRunChanged;

        if (_watchedRunScript is not null)
            _watchedRunScript.CanExecuteChanged -= OnEditorRunScriptChanged;
        _watchedRunScript = ActiveSqlEditor?.RunScriptCommand;
        if (_watchedRunScript is not null)
            _watchedRunScript.CanExecuteChanged += OnEditorRunScriptChanged;

        if (_watchedRunFromCaret is not null)
            _watchedRunFromCaret.CanExecuteChanged -= OnEditorRunFromCaretChanged;
        _watchedRunFromCaret = ActiveSqlEditor?.RunFromCaretCommand;
        if (_watchedRunFromCaret is not null)
            _watchedRunFromCaret.CanExecuteChanged += OnEditorRunFromCaretChanged;

        if (_watchedExplainPlan is not null)
            _watchedExplainPlan.CanExecuteChanged -= OnEditorExplainPlanChanged;
        _watchedExplainPlan = ActiveSqlEditor?.ExplainPlanCommand;
        if (_watchedExplainPlan is not null)
            _watchedExplainPlan.CanExecuteChanged += OnEditorExplainPlanChanged;
        if (_watchedProfileSql is not null)
            _watchedProfileSql.CanExecuteChanged -= OnEditorProfileSqlChanged;
        _watchedProfileSql = ActiveSqlEditor?.ProfileCommand;
        if (_watchedProfileSql is not null)
            _watchedProfileSql.CanExecuteChanged += OnEditorProfileSqlChanged;

        if (_watchedContinueScript is not null)
            _watchedContinueScript.CanExecuteChanged -= OnEditorContinueScriptChanged;
        _watchedContinueScript = ActiveSqlEditor?.ContinueCommand;
        if (_watchedContinueScript is not null)
            _watchedContinueScript.CanExecuteChanged += OnEditorContinueScriptChanged;

        SaveCommand.NotifyCanExecuteChanged();
        SaveAsCommand.NotifyCanExecuteChanged();
        RunCommand.NotifyCanExecuteChanged();
        RunScriptCommand.NotifyCanExecuteChanged();
        RunFromCaretCommand.NotifyCanExecuteChanged();
        ExplainPlanCommand.NotifyCanExecuteChanged();
        ProfileSqlCommand.NotifyCanExecuteChanged();
        ContinueScriptCommand.NotifyCanExecuteChanged();
        FormatCommand.NotifyCanExecuteChanged();
        SaveToLibraryCommand.NotifyCanExecuteChanged();
        RevealActiveObjectCommand.NotifyCanExecuteChanged();
        UpdateWindowProgress();
    }

    private void OnActiveDocumentPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SqlEditorViewModel.IsInTransaction))
            OnPropertyChanged(nameof(IsActiveTransactionOpen));
        else if (e.PropertyName == nameof(SqlEditorViewModel.Connection))
            NotifyConnectionPropertiesChanged();
        else if (e.PropertyName == nameof(DocumentViewModel.StatusCursorText))
            OnPropertyChanged(nameof(StatusCursorText));
        else if (e.PropertyName == nameof(DocumentViewModel.StatusFileFormatText))
            OnPropertyChanged(nameof(StatusFileFormatText));
        else if (e.PropertyName == nameof(DocumentViewModel.StatusQueryText))
            OnPropertyChanged(nameof(StatusQueryText));
        if (e.PropertyName is nameof(DatabaseDesignerViewModel.SelectedTable) or nameof(ObjectEditorViewModel.Name))
            RevealActiveObjectCommand.NotifyCanExecuteChanged();
    }

    private void OnEditorRunChanged(object? sender, EventArgs e) => RunCommand.NotifyCanExecuteChanged();

    private void OnEditorRunScriptChanged(object? sender, EventArgs e) => RunScriptCommand.NotifyCanExecuteChanged();

    private void OnEditorRunFromCaretChanged(object? sender, EventArgs e) => RunFromCaretCommand.NotifyCanExecuteChanged();

    private void OnEditorExplainPlanChanged(object? sender, EventArgs e) => ExplainPlanCommand.NotifyCanExecuteChanged();
    private void OnEditorProfileSqlChanged(object? sender, EventArgs e) => ProfileSqlCommand.NotifyCanExecuteChanged();

    private void OnEditorContinueScriptChanged(object? sender, EventArgs e) => ContinueScriptCommand.NotifyCanExecuteChanged();

    private void UpdateWindowProgress()
    {
        var source = ActiveSqlEditor is { IsRunning: true } active
            ? active
            : Documents.OfType<SqlEditorViewModel>().FirstOrDefault(e => e.IsRunning);
        if (source is null)
        {
            WindowProgressState = WindowProgressState.None;
            WindowProgressValue = 0;
            return;
        }

        WindowProgressValue = Math.Clamp(source.ProgressValue, 0, 1);
        WindowProgressState = source.IsPaused ? WindowProgressState.Paused
            : source.IsProgressIndeterminate ? WindowProgressState.Indeterminate
            : source.ScriptErrorCount > 0 ? WindowProgressState.Error
            : WindowProgressState.Normal;
    }

    // Asks before quitting when a tab has work that would be lost: open transactions are committed
    // or rolled back as the user says, then unsaved or unapplied changes are confirmed. True to quit.
    public async Task<bool> ConfirmExitAsync()
    {
        var maintenance = Documents.OfType<MaintenanceViewModel>().Where(document => document.IsBusy).ToArray();
        if (maintenance.Length > 0 && !_dialogs.Confirm(Strings.Maintenance_Title, Strings.Maintenance_CancelPrompt))
            return false;
        var debugConfirmed = _debugger.IsSessionActive;
        if (debugConfirmed && !_debugger.ConfirmStopForExit())
            return false;

        // Warn about unsaved SQL tabs and query builders when exiting won't restore them next time
        // (safe mode cannot overwrite the saved workspace, and non-restore startup modes don't reopen it).
        var tabsComeBack = !IsSafeMode && _settings.Current.StartupBehavior == StartupBehavior.RestoreLastSession;
        if (!tabsComeBack && Documents.Any(document => document is SqlEditorViewModel { HasChanges: true, IsFileRun: false }
                or QueryBuilderViewModel { Model.Tables.Count: > 0 })
            && !_dialogs.Confirm(Strings.Exit_DiscardTitle,
                IsSafeMode ? Strings.Startup_SafeModeDiscardPrompt : Strings.Exit_UnsavedTabsPrompt))
            return false;

        var unsaved = Documents.Any(document => document is IDatabaseDocument { HasChanges: true });
        if (unsaved && !_dialogs.Confirm(Strings.Exit_DiscardTitle, Strings.Exit_DiscardPrompt))
            return false;

        var runningTabs = Documents.OfType<SqlEditorViewModel>().Where(e => e.IsRunning).ToList();
        if (runningTabs.Count > 0)
        {
            var prompt = runningTabs.Count == 1
                ? string.Format(CultureInfo.CurrentCulture, Strings.Exit_StopRunningOne, runningTabs[0].Name)
                : string.Format(CultureInfo.CurrentCulture, Strings.Exit_StopRunningMany, runningTabs.Count);
            if (!_dialogs.Confirm(Strings.SqlEditor_StopToCloseTitle, prompt))
                return false;
            foreach (var running in runningTabs)
            {
                if (running.StopCommand.CanExecute(null))
                    running.StopCommand.Execute(null);
                await running.WhenRunFinished;
            }
        }

        if (!await EndTransactionsAsync(Documents.OfType<SqlEditorViewModel>().ToList()))
            return false;

        if (debugConfirmed && _debugger.IsSessionActive)
            await _debugger.StopAsync();
        await Task.WhenAll(Documents.OfType<TableDataCompareViewModel>().Select(compare => compare.StopAsync()));
        await Task.WhenAll(Documents.OfType<DatabaseDocumentationViewModel>().Select(documentation => documentation.StopAsync()));
        await Task.WhenAll(Documents.OfType<IStoppableDocument>().Select(document => document.StopAsync()));
        await Task.WhenAll(maintenance.Select(document => document.StopAsync()));
        return true;
    }

    // Asks once whether to commit or roll back the open transactions of these SQL tabs, and does it.
    // True when none is left open; false if cancelled or one failed to commit (that tab is shown, with
    // the reason in its error line).
    private async Task<bool> EndTransactionsAsync(IReadOnlyList<SqlEditorViewModel> editors)
    {
        var open = editors.Where(editor => editor.IsInTransaction).ToList();
        if (open.Count == 0)
            return true;

        var choice = _dialogs.Choose(Strings.SqlEditor_OpenTransactionTitle,
            string.Format(CultureInfo.CurrentCulture, open.Count == 1 ? Strings.Shell_OpenTransactionOne : Strings.Shell_OpenTransactionMany,
                string.Join(", ", open.Select(editor => editor.Name))),
            new DialogChoice(Strings.Shell_CommitAll, DialogChoiceKind.Primary),
            new DialogChoice(Strings.Shell_RollbackAll));
        if (choice is not { } chosen)
            return false;

        foreach (var editor in open)
        {
            if (!await (chosen == 0 ? editor.CommitAsync() : editor.RollbackAsync()))
            {
                ActiveDocument = editor;
                return false;
            }
        }
        return true;
    }

    public void OpenDocument(DocumentViewModel document)
    {
        if (!Documents.Contains(document))
        {
            document.CloseRequested += OnDocumentCloseRequested;
            if (document is SqlEditorViewModel editor)
                Follow(editor);
            if (document is QueryBuilderViewModel builder)
                Follow(builder);
            if (document is DatabaseCompareViewModel compare)
                Follow(compare);
            if (document is TableDataViewModel table)
                Follow(table);
            if (document is ObjectEditorViewModel objEditor)
                Follow(objEditor);
            if (document.IsPinned)
                Documents.Insert(Documents.Count(item => item.IsPinned), document);
            else
                Documents.Add(document);
        }

        ActiveDocument = document;
    }

    // ---- Session ----

    public bool IsSafeMode { get; private set; }

    internal void EnterSafeMode()
    {
        IsSafeMode = true;
        OnPropertyChanged(nameof(IsSafeMode));
    }

    // Raised when the SQL or query builder tabs change in a way the session keeps: the window saves it
    // shortly after.
    public event EventHandler? SessionChanged;
    public event EventHandler? DocumentPinChanged;

    private void OnSessionChanged() => SessionChanged?.Invoke(this, EventArgs.Empty);

    // Writes the open SQL tabs to session.json and the query builders to query-builders.json, so they
    // come back on the next start. A failure is logged: it must never stop the user from working or
    // quitting.
    public void SaveSession()
    {
        if (IsSafeMode)
            return;
        try
        {
            _session.Save(Documents.OfType<SqlEditorViewModel>().Where(editor => !editor.IsFileRun).Select(editor => editor.SaveState(editor == ActiveDocument)).ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Couldn't save the SQL tabs to {File}", _session.FilePath);
        }
        try
        {
            _builderSession.Save(Documents.OfType<QueryBuilderViewModel>().Select(builder => builder.SaveState(builder == ActiveDocument)).ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Couldn't save the query builders to {File}", _builderSession.FilePath);
        }
        try
        {
            var workspaceTabs = new List<WorkspaceTabState>();
            foreach (var doc in Documents)
            {
                switch (doc)
                {
                    case TableDataViewModel table:
                        workspaceTabs.Add(new WorkspaceTabState
                        {
                            Kind = WorkspaceTabKind.TableData,
                            Target = SqlEditorTarget.Of(table.Connection, table.DatabaseName),
                            ObjectType = table.ObjectType,
                            ObjectName = table.Table,
                            Filter = string.IsNullOrWhiteSpace(table.AppliedFilter) ? null : table.AppliedFilter,
                            SortColumn = table.SortColumn,
                            SortDescending = table.SortDescending,
                            IsActive = doc == ActiveDocument,
                            IsPinned = table.IsPinned,
                        });
                        break;
                    case ObjectEditorViewModel { Name: { } objName } objEditor:
                        workspaceTabs.Add(new WorkspaceTabState
                        {
                            Kind = WorkspaceTabKind.ObjectEditor,
                            Target = SqlEditorTarget.Of(objEditor.Connection, objEditor.DatabaseName),
                            ObjectType = objEditor.Type,
                            ObjectName = objName,
                            IsActive = doc == ActiveDocument,
                            IsPinned = objEditor.IsPinned,
                        });
                        break;
                    case PendingWorkspaceTabViewModel pending:
                        workspaceTabs.Add(pending.State with
                        {
                            IsActive = doc == ActiveDocument,
                            IsPinned = pending.IsPinned,
                        });
                        break;
                }
            }
            _workspaceSession.Save(workspaceTabs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Couldn't save the workspace tabs to {File}", _workspaceSession.FilePath);
        }
    }

    // Reopens the SQL tabs and query builders of the last session, disconnected: each attaches when
    // its database connects.
    internal void RestoreSession()
    {
        if (IsSafeMode)
            return;
        DocumentViewModel? active = null;

        foreach (var state in Load(_session, "SQL tabs"))
        {
            if (state.Number <= 0 || Documents.OfType<SqlEditorViewModel>().Any(editor => editor.Number == state.Number))
                continue;
            var editor = SqlEditorViewModel.Restore(_connections, state, _dialogs, _scriptDatabases);
            OpenDocument(editor);
            _lastSqlEditorNumber = Math.Max(_lastSqlEditorNumber, state.Number);
            if (state.IsActive)
                active = editor;
        }

        foreach (var state in Load(_builderSession, "query builders"))
        {
            if (state.Number <= 0 || state.Target is null
                || Documents.OfType<QueryBuilderViewModel>().Any(builder => builder.Number == state.Number))
                continue;
            var builder = QueryBuilderViewModel.Restore(_connections, state);
            OpenDocument(builder);
            _lastQueryBuilderNumber = Math.Max(_lastQueryBuilderNumber, state.Number);
            if (state.IsActive)
                active = builder;
        }

        var restoredWorkspace = new List<WorkspaceTabState>();
        foreach (var state in Load(_workspaceSession, "workspace tabs"))
        {
            if (state.Target is null || string.IsNullOrWhiteSpace(state.ObjectName))
                continue;
            if (state.Kind == WorkspaceTabKind.ObjectEditor && !ObjectEditors.Supports(state.ObjectType))
                continue;
            if (restoredWorkspace.Any(existing =>
                    existing.Kind == state.Kind
                    && existing.ObjectType == state.ObjectType
                    && string.Equals(existing.ObjectName, state.ObjectName, StringComparison.OrdinalIgnoreCase)
                    && existing.Target.IsSameDatabase(state.Target)))
                continue;
            restoredWorkspace.Add(state);

            DocumentViewModel opened;
            if (_connections.Connections.FirstOrDefault(state.Target.Matches) is { } open)
            {
                var dbName = _explorer.Databases.FirstOrDefault(d => d.Active == open)?.Name ?? state.Target.DatabaseName;
                if (state.Kind == WorkspaceTabKind.TableData)
                {
                    var table = CreateConfiguredTableData(open, dbName, state.ObjectName, state.ObjectType,
                        state.Filter, null, state.SortColumn, state.SortDescending);
                    table.IsPinned = state.IsPinned;
                    OpenDocument(table);
                    _ = table.LoadAsync();
                    opened = table;
                }
                else
                {
                    var editor = CreateConfiguredEditor(open, dbName, state.ObjectType, state.ObjectName);
                    editor.IsPinned = state.IsPinned;
                    OpenDocument(editor);
                    _ = editor.LoadAsync();
                    opened = editor;
                }
            }
            else
            {
                var pending = new PendingWorkspaceTabViewModel(state, () => _coordinator.ConnectTargetAsync(state.Target));
                OpenDocument(pending);
                opened = pending;
            }

            if (state.IsActive)
                active = opened;
        }

        if (active is not null)
            ActiveDocument = active;
    }

    internal void OpenWelcomePage() => OpenDocument(_welcome);

    internal async Task AutoReconnectAsync(IReadOnlyCollection<Guid> connectionIds)
    {
        var connected = false;
        foreach (var id in connectionIds)
        {
            if (_saved.Find(id) is not { } saved)
                continue;
            try
            {
                if (await _coordinator.ConnectAsync(saved) is not null)
                    connected = true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Could not auto-reconnect saved connection {Name}", saved.Name);
            }
        }

        if (connected)
            _explorer.Show();
    }

    private IReadOnlyList<T> Load<T>(JsonListFile<T> file, string what)
    {
        try
        {
            return file.Load();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Couldn't read the {What} from {File}", what, file.FilePath);
            return [];
        }
    }

    private void ApplyNewSqlTabDefaults(SqlEditorViewModel editor)
    {
        editor.AutoCommit = _settings.Current.DefaultAutoCommit;
        editor.Isolation = _settings.Current.DefaultTransactionIsolation;
    }

    // Gives a SQL tab its database picker and keeps the session up to date with it.
    // What Preferences say about SQL tabs.
    private void ApplySettings(SqlEditorViewModel editor)
    {
        editor.CheckAsYouType = _settings.Current.CheckSqlAsYouType;
        editor.SuggestCompletions = _settings.Current.SuggestCompletions;
        editor.ShowLineNumbers = _settings.Current.EditorShowLineNumbers;
        editor.WordWrap = _settings.Current.EditorWordWrap;
        editor.WarnUnsafeDml = _settings.Current.WarnUnsafeDml;
        editor.KeywordCase = _settings.Current.KeywordCase;
        editor.BaseFontSize = _settings.Current.EditorFontSize;
        editor.ApplyScriptDefaults(_settings.Current);
    }

    // Closes the checker connection of every database no SQL tab is on any more (it opens again on
    // the next check).
    private void CloseIdleCheckers()
    {
        foreach (var connection in _connections.Connections)
        {
            if (!Documents.OfType<SqlEditorViewModel>().Any(editor => editor.Connection == connection))
                connection.Checker.Close();
        }
    }

    private void Follow(SqlEditorViewModel editor)
    {
        ApplySettings(editor);
        editor.DatabaseChoices = () => _explorer.Databases.Select(node => new SqlDatabaseChoice(
            node.Name,
            node.IsConnected,
            editor.Connection is { } current ? node.Active == current : node.Saved is { } saved && saved.Id == editor.Target.SavedConnectionId,
            () => ConnectAsync(node))).ToList();
        editor.StatementRan += (_, entry) => _history.History.Add(entry);
        DateTimeOffset? runStartedAt = null;
        editor.ScriptAttentionRequested += (_, _) =>
        {
            AttentionRequested?.Invoke(this, EventArgs.Empty);
            if (!IsWindowActive)
                Toasts.Show(editor.Title, Strings.Toast_SqlAttentionMessage, ToastSeverity.Warning);
        };
        editor.OpenFileAtLineRequested += async (_, target) => await OpenSqlFileAtLineAsync(editor, target.FilePath, target.Line);
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SqlEditorViewModel.IsRunning))
            {
                if (editor.IsRunning)
                {
                    runStartedAt = _clock.GetUtcNow();
                }
                else if (runStartedAt is { } started)
                {
                    var elapsed = _clock.GetUtcNow() - started;
                    runStartedAt = null;
                    if (!IsWindowActive && elapsed >= TimeSpan.FromSeconds(_settings.Current.LongRunNotifySeconds))
                    {
                        Toasts.Show(
                            editor.Title,
                            string.Format(CultureInfo.CurrentCulture, Strings.Toast_SqlRunFinishedMessage, editor.Title),
                            ToastSeverity.Success);
                    }
                }
            }
            if (e.PropertyName == nameof(SqlEditorViewModel.Target) && editor == ActiveDocument)
                _history.CurrentTarget = editor.Target;
            if (e.PropertyName == nameof(SqlEditorViewModel.Connection))
                CloseIdleCheckers();
            if (e.PropertyName is nameof(SqlEditorViewModel.IsRunning)
                or nameof(SqlEditorViewModel.IsPaused)
                or nameof(SqlEditorViewModel.IsProgressIndeterminate)
                or nameof(SqlEditorViewModel.ProgressValue)
                or nameof(SqlEditorViewModel.ScriptErrorCount))
                UpdateWindowProgress();
            if (e.PropertyName is nameof(SqlEditorViewModel.Text) or nameof(SqlEditorViewModel.FilePath) or nameof(SqlEditorViewModel.Target)
                or nameof(SqlEditorViewModel.AutoCommit) or nameof(SqlEditorViewModel.Isolation) or nameof(SqlEditorViewModel.Zoom)
                or nameof(SqlEditorViewModel.BookmarkLines)
                or nameof(SqlEditorViewModel.ScriptMode) or nameof(SqlEditorViewModel.ScriptOnError)
                or nameof(SqlEditorViewModel.ScriptIgnoreHarmlessErrors) or nameof(SqlEditorViewModel.ScriptAtEnd)
                or nameof(SqlEditorViewModel.ScriptCommitEvery) or nameof(SqlEditorViewModel.ScriptIsolation)
                or nameof(SqlEditorViewModel.ScriptRowsPerResult) or nameof(SqlEditorViewModel.HasCustomScriptOptions))
                OnSessionChanged();
        };
    }

    private async Task OpenSqlFileAtLineAsync(SqlEditorViewModel sourceEditor, string filePath, int line)
    {
        System.Text.Encoding? encoding = null;
        if (sourceEditor.IsFileRun)
        {
            const long maximumEditorBytes = 16 * 1024 * 1024;
            try
            {
                if (new FileInfo(filePath).Length > maximumEditorBytes)
                {
                    sourceEditor.ShowError(Strings.Script_EditorFileTooLarge);
                    return;
                }
                if (sourceEditor.ExecutedInputs?.TryGetValue(filePath, out var saved) == true)
                {
                    using var files = new FireStudio.App.Features.Scripts.ScriptRunFiles();
                    await files.ValidateAsync(new Dictionary<string, FireStudio.App.Features.Scripts.ScriptRunFiles.Revision>
                    {
                        [filePath] = saved,
                    }, CancellationToken.None);
                    encoding = saved.Encoding;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                sourceEditor.ShowError(ex.Message);
                return;
            }
        }
        var existing = Documents.OfType<SqlEditorViewModel>()
            .FirstOrDefault(e => string.Equals(e.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
        var editor = existing;
        if (editor is null)
        {
            editor = new SqlEditorViewModel(_connections, sourceEditor.Target, ++_lastSqlEditorNumber, _dialogs, _scriptDatabases);
            OpenDocument(editor);
            try
            {
                editor.Load(filePath, encoding);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                editor.ShowError(string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_OpenFailed, Path.GetFileName(filePath), ex.Message));
                return;
            }
        }

        ActiveDocument = editor;
        if (sourceEditor.IsFileRun && editor.HasChanges)
        {
            editor.ShowError(string.Format(CultureInfo.CurrentCulture, Strings.Script_NavigationChanged, line));
            return;
        }
        editor.MoveCaretTo(SqlScript.OffsetOf(editor.Text, Math.Max(1, line), 1));
    }

    private void Follow(QueryBuilderViewModel builder)
    {
        builder.KeywordCase = _settings.Current.KeywordCase;
        builder.SqlRequested += (_, request) => OpenSql(request);
        builder.StateChanged += (_, _) => OnSessionChanged();
    }

    private void Follow(DatabaseCompareViewModel compare)
    {
        compare.EditorFontSize = _settings.Current.EditorFontSize;
        compare.SqlRequested += (_, request) => OpenSql(new QuerySqlRequest(request.Sql, request.Target, Run: false));
    }

    private void Follow(TableDataViewModel table)
    {
        table.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TableDataViewModel.AppliedFilter)
                or nameof(TableDataViewModel.SortColumn)
                or nameof(TableDataViewModel.SortDescending))
                OnSessionChanged();
        };
    }

    private void Follow(ObjectEditorViewModel editor)
    {
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ObjectEditorViewModel.Name))
                OnSessionChanged();
        };
    }

    private async Task AttachPendingWorkspaceTabsAsync(ActiveConnection connection)
    {
        var pendingTabs = Documents.OfType<PendingWorkspaceTabViewModel>()
            .Where(p => p.State.Target.Matches(connection))
            .ToList();
        if (pendingTabs.Count == 0)
            return;

        var dbName = _explorer.Databases.FirstOrDefault(d => d.Active == connection)?.Name ?? ConnectionLabel(connection);
        foreach (var pending in pendingTabs)
        {
            var index = Documents.IndexOf(pending);
            if (index < 0)
                continue;
            var wasActive = ReferenceEquals(ActiveDocument, pending);
            var wasPinned = pending.IsPinned;

            pending.CloseRequested -= OnDocumentCloseRequested;
            Documents.RemoveAt(index);

            DocumentViewModel replacement;
            if (pending.State.Kind == WorkspaceTabKind.TableData)
            {
                var contentId = TableDataViewModel.ContentIdFor(connection, pending.State.ObjectName);
                if (Documents.FirstOrDefault(d => d.ContentId == contentId) is TableDataViewModel existing)
                {
                    replacement = existing;
                }
                else
                {
                    var table = CreateConfiguredTableData(
                        connection, dbName, pending.State.ObjectName, pending.State.ObjectType,
                        pending.State.Filter, contentId, pending.State.SortColumn, pending.State.SortDescending);
                    table.IsPinned = wasPinned;
                    table.CloseRequested += OnDocumentCloseRequested;
                    Follow(table);
                    Documents.Insert(Math.Clamp(index, 0, Documents.Count), table);
                    _ = table.LoadAsync();
                    replacement = table;
                }
            }
            else
            {
                var contentId = ObjectEditorViewModel.ContentIdFor(connection, pending.State.ObjectType, pending.State.ObjectName);
                if (Documents.FirstOrDefault(d => d.ContentId == contentId) is ObjectEditorViewModel existing)
                {
                    replacement = existing;
                }
                else
                {
                    var editor = CreateConfiguredEditor(connection, dbName, pending.State.ObjectType, pending.State.ObjectName);
                    editor.IsPinned = wasPinned;
                    editor.CloseRequested += OnDocumentCloseRequested;
                    Follow(editor);
                    Documents.Insert(Math.Clamp(index, 0, Documents.Count), editor);
                    await editor.LoadAsync();
                    replacement = editor;
                }
            }

            if (wasActive)
                ActiveDocument = replacement;
        }
    }

    private DatabaseCompareViewModel OpenDatabaseCompare(DatabaseNodeViewModel? database)
    {
        var compare = new DatabaseCompareViewModel(_connections, _dialogs, ++_lastCompareNumber, database?.Active);
        OpenDocument(compare);
        return compare;
    }

    private void OpenTableDataCompare(ActiveConnection? connection = null, string? table = null) =>
        OpenDocument(new TableDataCompareViewModel(_connections, ++_lastTableCompareNumber, connection, table));

    // A new SQL tab with a query builder's SELECT, run at once when asked.
    private void OpenSql(QuerySqlRequest request)
    {
        var editor = new SqlEditorViewModel(_connections, request.Target, ++_lastSqlEditorNumber, _dialogs, _scriptDatabases) { Text = request.Sql };
        OpenDocument(editor);
        if (request.Run && editor.RunCommand.CanExecute(null))
            editor.RunCommand.Execute(null);
    }

    // A new query builder tab on a connected database: "Query 1", "Query 2", ...
    private QueryBuilderViewModel? NewQueryBuilder(DatabaseNodeViewModel database)
    {
        if (database.Active is not { } connection)
            return null;

        var builder = new QueryBuilderViewModel(_connections, connection, database.Name, ++_lastQueryBuilderNumber);
        OpenDocument(builder);
        return builder;
    }

    // Puts a statement from the history at the active SQL tab's caret, or in a new tab if none is active.
    private void InsertFromHistory(QueryHistoryEntry entry)
    {
        if (ActiveSqlEditor is { } editor)
            editor.InsertAtCaret(entry.Sql);
        else
            OpenFromHistory(entry);
    }

    // A new SQL tab with the statement, on the database it ran on (it attaches when that is connected).
    private void OpenFromHistory(QueryHistoryEntry entry)
    {
        if ((entry.Target ?? ActiveSqlEditor?.Target) is not { } target)
            return;
        var editor = new SqlEditorViewModel(_connections, target, ++_lastSqlEditorNumber, _dialogs, _scriptDatabases) { Text = entry.Sql };
        OpenDocument(editor);
    }

    // The node's open connection, connecting a saved database first (null if that was cancelled or failed).
    private async Task<ActiveConnection?> ConnectAsync(DatabaseNodeViewModel node) =>
        node.Active ?? (node.Saved is { } saved ? await _coordinator.ConnectAsync(saved) : null);

    private void RegisterCommands(ExplorerViewModel explorer, OutputViewModel output, DependenciesViewModel dependencies, QueryHistoryViewModel history, DebuggerViewModel debugger)
    {
        Commands.Register("file.connect", Strings.Command_FileConnect,
            new RelayCommand(() => Connect(explorer)),
            new KeyGesture(Key.O, ModifierKeys.Control | ModifierKeys.Shift));

        Commands.Register("sql.new", Strings.Command_NewSqlEditor,
            explorer.NewSqlEditorCommand,
            new KeyGesture(Key.N, ModifierKeys.Control));

        Commands.Register("query.newBuilder", Strings.Command_NewQueryBuilder,
            explorer.NewQueryBuilderCommand,
            new KeyGesture(Key.N, ModifierKeys.Control | ModifierKeys.Shift));

        Commands.Register("file.open", Strings.Command_OpenSqlFile,
            OpenSqlFileCommand,
            new KeyGesture(Key.O, ModifierKeys.Control));

        Commands.Register("file.save", Strings.Command_Save,
            SaveCommand,
            new KeyGesture(Key.S, ModifierKeys.Control));

        Commands.Register("file.saveAs", Strings.Command_SaveAs,
            SaveAsCommand,
            new KeyGesture(Key.S, ModifierKeys.Control | ModifierKeys.Shift));

        Commands.Register("sql.run", Strings.Command_Run,
            RunCommand,
            new KeyGesture(Key.Enter, ModifierKeys.Control));

        Commands.Register("sql.runScriptFile", Strings.Script_RunFile, RunScriptFileCommand);

        Commands.Register("sql.runScript", Strings.Command_RunScript,
            RunScriptCommand,
            new KeyGesture(Key.F5));

        Commands.Register("sql.runFromCaret", Strings.Command_RunFromCaret,
            RunFromCaretCommand,
            new KeyGesture(Key.F5, ModifierKeys.Shift));

        Commands.Register("sql.continueScript", Strings.Command_ContinueScript,
            ContinueScriptCommand,
            new KeyGesture(Key.F5, ModifierKeys.Control));

        Commands.Register("sql.explainPlan", Strings.SqlPlan_Explain, ExplainPlanCommand);
        Commands.Register("sql.profile", Strings.Command_SqlProfile, ProfileSqlCommand);

        Commands.Register("sql.format", Strings.Command_Format,
            FormatCommand,
            new KeyGesture(Key.F, ModifierKeys.Control | ModifierKeys.Shift));

        Commands.Register("sql.compareTabs", Strings.Command_CompareSqlTabs, CompareSqlTabsCommand);

        Commands.Register("sql.saveToLibrary", Strings.Command_SqlSaveToLibrary, SaveToLibraryCommand);

        Commands.Register("database.disconnect", Strings.Command_Disconnect,
            explorer.DisconnectCommand);

        Commands.Register("database.properties", Strings.Command_DatabaseProperties,
            explorer.ShowPropertiesCommand,
            new KeyGesture(Key.Enter, ModifierKeys.Alt));

        Commands.Register("database.compare", Strings.Command_CompareSchemas,
            explorer.CompareSchemasCommand);
        Commands.Register("table.compare", Strings.Command_CompareTableData,
            new RelayCommand(() => OpenTableDataCompare(explorer.SelectedDatabase?.Active)));
        Commands.Register("database.documentation", Strings.Command_GenerateDatabaseDocumentation,
            explorer.GenerateDatabaseDocumentationCommand);
        Commands.Register("database.designer", Strings.Command_DatabaseDesigner, explorer.OpenDatabaseDesignerCommand);
        Commands.Register("database.security", Strings.Command_DatabaseSecurity, explorer.OpenSecurityCommand);
        Commands.Register("database.maintenance", Strings.Command_DatabaseMaintenance,
            new RelayCommand(() => OpenMaintenance(explorer.SelectedDatabase)));
        Commands.Register("database.activeTransactions", Strings.Command_ActiveTransactions, explorer.OpenActiveTransactionsCommand);
        Commands.Register("database.sqlMonitor", Strings.Command_SqlMonitor, explorer.OpenSqlMonitorCommand);
        Commands.Register("database.trace", Strings.Command_TraceViewer, explorer.OpenTraceCommand);
        Commands.Register("database.codeAnalyzer", Strings.Command_CodeAnalyzer, explorer.OpenCodeAnalyzerCommand);
        Commands.Register("database.indexStatistics", Strings.Command_IndexStatistics, explorer.OpenIndexStatisticsCommand);
        Commands.Register("database.statistics", Strings.Command_DatabaseStatistics, explorer.OpenDatabaseStatisticsCommand);
        Commands.Register("firebird.instances", Strings.Command_FirebirdInstances, new RelayCommand(OpenInstances));

        Commands.Register("file.exit", Strings.Command_FileExit,
            new RelayCommand(() => Application.Current.MainWindow?.Close())); // Closing asks about unsaved work.

        Commands.Register("view.explorer", Strings.Command_ViewExplorer,
            new RelayCommand(explorer.Show),
            new KeyGesture(Key.L, ModifierKeys.Control | ModifierKeys.Alt));
        Commands.Register("view.revealObject", Strings.Command_RevealObject, RevealActiveObjectCommand);

        Commands.Register("view.output", Strings.Command_ViewOutput,
            new RelayCommand(output.Show),
            new KeyGesture(Key.O, ModifierKeys.Control | ModifierKeys.Alt));

        Commands.Register("view.dependencies", Strings.Command_ViewDependencies,
            new RelayCommand(dependencies.Show),
            new KeyGesture(Key.D, ModifierKeys.Control | ModifierKeys.Alt));

        Commands.Register("view.history", Strings.Command_ViewHistory,
            new RelayCommand(history.Show),
            new KeyGesture(Key.H, ModifierKeys.Control | ModifierKeys.Alt));

        Commands.Register("view.savedQueries", Strings.Command_ViewSavedQueries,
            new RelayCommand(OpenSavedQueries),
            new KeyGesture(Key.Q, ModifierKeys.Control | ModifierKeys.Alt));

        Commands.Register("edit.findInTabs", Strings.Command_FindInTabs,
            new RelayCommand(OpenFindInTabs),
            new KeyGesture(Key.H, ModifierKeys.Control | ModifierKeys.Shift));

        // The debugger (docs/plans/procedure-trigger-debugger.md, section 6). F5 and Shift+F5 are the SQL script commands
        // everywhere, so in the editor of a routine they are bound by that view (ObjectEditorView), and here only shown.
        Commands.Register("debug.start", Strings.Command_DebugStart, debugger.StartOrContinueCommand, localGestureText: Strings.Gesture_F5);
        Commands.Register("debug.continue", Strings.Command_DebugContinue, debugger.ContinueCommand);
        Commands.Register("debug.pause", Strings.Command_DebugPause, debugger.PauseCommand);
        Commands.Register("debug.stop", Strings.Command_DebugStop, debugger.StopCommand, localGestureText: Strings.Gesture_ShiftF5);
        Commands.Register("debug.restart", Strings.Command_DebugRestart, debugger.RestartCommand,
            new KeyGesture(Key.F5, ModifierKeys.Control | ModifierKeys.Shift));
        Commands.Register("debug.toggleBreakpoint", Strings.Command_DebugToggleBreakpoint, debugger.ToggleBreakpointCommand,
            new KeyGesture(Key.F9));
        Commands.Register("debug.stepOver", Strings.Command_DebugStepOver, debugger.StepOverCommand,
            new KeyGesture(Key.F10));
        Commands.Register("debug.stepInto", Strings.Command_DebugStepInto, debugger.StepIntoCommand,
            new KeyGesture(Key.F11));
        Commands.Register("debug.stepOut", Strings.Command_DebugStepOut, debugger.StepOutCommand,
            new KeyGesture(Key.F11, ModifierKeys.Shift));
        Commands.Register("debug.stepBack", Strings.Command_DebugStepBack, debugger.StepBackCommand,
            new KeyGesture(Key.F11, ModifierKeys.Control | ModifierKeys.Shift));
        Commands.Register("debug.runToCursor", Strings.Command_DebugRunToCursor, debugger.RunToCursorCommand,
            new KeyGesture(Key.F10, ModifierKeys.Control));
        Commands.Register("view.debug", Strings.Command_ViewDebug,
            new RelayCommand(debugger.Show),
            new KeyGesture(Key.B, ModifierKeys.Control | ModifierKeys.Alt));

        Commands.Register("tools.preferences", Strings.Command_Preferences,
            new RelayCommand(() => _dialogs.ShowPreferences(new PreferencesViewModel(_settings, new LicensePageViewModel(_license, _clock), Commands, _saved))),
            new KeyGesture(Key.OemComma, ModifierKeys.Control, Strings.Gesture_CtrlComma));

        Commands.Register("tools.setupWizard", Strings.Command_SetupWizard,
            new RelayCommand(() => _dialogs.ShowSetupWizard(_settings)));

        Commands.Register("tools.dataPump", Strings.Command_DataPump,
            new RelayCommand(() => _dialogs.ShowDataPump(new DataPumpViewModel(_connections.Connections, _dialogs))));

        Commands.Register("connections.export", Strings.Command_ExportConnections,
            new RelayCommand(() =>
            {
                var path = _dialogs.PickFileToSave(
                    Strings.Command_ExportConnections,
                    "firestudio-connections.json",
                    "JSON (*.json)|*.json");
                if (path is null)
                    return;
                SavedConnectionsTransfer.ExportToFile(path, _saved.Items);
                var exportMessage = string.Format(CultureInfo.CurrentCulture, Strings.Connections_Exported, _saved.Items.Count, path);
                output.WriteLine(exportMessage);
                Toasts.Show(Strings.Command_ExportConnections, exportMessage, ToastSeverity.Success);
            }));

        Commands.Register("connections.import", Strings.Command_ImportConnections,
            new RelayCommand(() =>
            {
                var path = _dialogs.PickFileToOpen(
                    Strings.Command_ImportConnections,
                    "JSON (*.json)|*.json");
                if (path is null)
                    return;
                var summary = SavedConnectionsTransfer.ImportFromFile(path, _saved);
                var importMessage = string.Format(
                    CultureInfo.CurrentCulture,
                    Strings.Connections_Imported,
                    summary.Added,
                    summary.Skipped,
                    summary.Renamed);
                output.WriteLine(importMessage);
                Toasts.Show(Strings.Command_ImportConnections, importMessage, ToastSeverity.Success);
            }));

        Commands.Register("view.welcome", Strings.Command_ViewWelcome,
            new RelayCommand(() => OpenDocument(_welcome)));

        Commands.Register("view.focusMode", Strings.Command_ViewFocusMode,
            ToggleFocusModeCommand, localGestureText: Strings.Gesture_F11);

        Commands.Register("shell.commandPalette", Strings.Command_CommandPalette,
            new RelayCommand(() => CommandPalette.Open(CommandPaletteMode.All)),
            new KeyGesture(Key.K, ModifierKeys.Control));

        Commands.Register("shell.quickOpen", Strings.Command_QuickOpen,
            new RelayCommand(() => CommandPalette.Open(CommandPaletteMode.Objects)),
            new KeyGesture(Key.P, ModifierKeys.Control));

        Commands.Register("shell.reopenClosedTab", Strings.Command_ReopenClosedTab,
            ReopenClosedTabCommand,
            new KeyGesture(Key.T, ModifierKeys.Control | ModifierKeys.Shift));

        Commands.Register("shell.mruTabSwitcher", Strings.Command_MruTabSwitcher,
            SwitchRecentTabCommand,
            new KeyGesture(Key.Tab, ModifierKeys.Control));
    }

    [RelayCommand]
    private void DismissToast(Guid id) => Toasts.Dismiss(id);

    private bool CanReopenClosedTab() => _closedTabs.Count > 0;

    [RelayCommand(CanExecute = nameof(CanReopenClosedTab))]
    private void ReopenClosedTab()
    {
        while (_closedTabs.Count > 0)
        {
            var entry = _closedTabs[^1];
            _closedTabs.RemoveAt(_closedTabs.Count - 1);
            ReopenClosedTabCommand.NotifyCanExecuteChanged();

            switch (entry)
            {
                case ClosedSqlTab sql:
                    var editor = new SqlEditorViewModel(_connections, sql.Target, ++_lastSqlEditorNumber, _dialogs, _scriptDatabases)
                    {
                        Text = sql.Text,
                    };
                    if (!string.IsNullOrWhiteSpace(sql.FilePath))
                        editor.SetRestoredFilePath(sql.FilePath);
                    OpenDocument(editor);
                    return;

                case ClosedTableDataTab table:
                    if (_explorer.Databases.FirstOrDefault(d => d.Active?.Id == table.ConnectionId) is { Active: { } conn } dbNode)
                    {
                        var doc = new TableDataViewModel(conn, dbNode.Name, table.TableName, _dialogs, table.ObjectType)
                        {
                            RowsPerPage = _settings.Current.TablePageSize,
                            ViewStateStore = _tableViewState,
                            RememberColumnLayout = _settings.Current.RememberColumnLayout,
                        };
                        doc.NavigateForeignKeyRequested += (_, target) => OpenForeignKeyTarget(dbNode, target);
                        OpenDocument(doc);
                        _ = doc.LoadAsync();
                        return;
                    }
                    break;

                case ClosedObjectEditorTab obj:
                    if (_explorer.Databases.FirstOrDefault(d => d.Active?.Id == obj.ConnectionId) is { } objDb)
                    {
                        _ = ShowEditorAsync(objDb, obj.ObjectType, obj.ObjectName);
                        return;
                    }
                    break;
            }
        }
    }

    private bool CanSwitchRecentTab() => Documents.Count >= 2;

    [RelayCommand(CanExecute = nameof(CanSwitchRecentTab))]
    private void SwitchRecentTab()
    {
        if (Documents.Count < 2)
            return;

        var next = _mruDocuments.FirstOrDefault(d => d != ActiveDocument && Documents.Contains(d))
            ?? Documents.FirstOrDefault(d => d != ActiveDocument);
        if (next is not null)
            ActiveDocument = next;
    }

    private void RecordClosedTab(DocumentViewModel document)
    {
        ClosedTabEntry? entry = document switch
        {
            SqlEditorViewModel { IsFileRun: false } sql => new ClosedSqlTab(sql.Target, sql.Text, sql.FilePath),
            TableDataViewModel table => new ClosedTableDataTab(table.Connection.Id, table.Table, table.ObjectType),
            ObjectEditorViewModel { Name: { } objName } obj => new ClosedObjectEditorTab(obj.Connection.Id, obj.DatabaseName, obj.Type, objName),
            _ => null,
        };
        if (entry is null)
            return;

        _closedTabs.Add(entry);
        if (_closedTabs.Count > 20)
            _closedTabs.RemoveAt(0);
        ReopenClosedTabCommand.NotifyCanExecuteChanged();
    }

    private void OpenObjectFromPalette(DatabaseNodeViewModel database, DatabaseObjectType type, string name)
    {
        if (type is DatabaseObjectType.Table or DatabaseObjectType.View)
            OpenTableData(new ObjectNode(database, new DatabaseObjectInfo { Type = type, Name = name }));
        else if (type is DatabaseObjectType.Function or DatabaseObjectType.Package)
            _ = ShowSourceAsync(database, type, name);
        else if (ObjectEditors.Supports(type))
            OpenEditor(database, type, name);
        else if (database.Active is { } active)
            _ = _explorer.RevealObjectAsync(database, active, type, name, CancellationToken.None);
    }

    private void FocusDatabaseFromPalette(DatabaseNodeViewModel database)
    {
        _explorer.Show();
        database.IsExpanded = true;
        _explorer.SelectedNode = database;
        _explorer.SelectedDatabase = database;
    }

    [RelayCommand]
    private void ToggleFocusMode()
    {
        if (IsFocusMode)
        {
            ExitFocusMode();
            return;
        }

        _preFocusToolVisibility = Tools.ToDictionary(tool => tool.ContentId, tool => tool.IsVisible, StringComparer.Ordinal);
        IsFocusMode = true;
        foreach (var tool in Tools)
            tool.IsVisible = false;
    }

    [RelayCommand]
    private void ExitFocusMode()
    {
        if (!IsFocusMode)
            return;

        IsFocusMode = false;
        if (_preFocusToolVisibility is { } saved)
        {
            foreach (var tool in Tools)
            {
                if (saved.TryGetValue(tool.ContentId, out var wasVisible))
                    tool.IsVisible = wasVisible;
            }
            _preFocusToolVisibility = null;
        }
    }

    // The dependencies panel's view of an explorer object; null unless it is in an open database.
    private static DependencySubject? SubjectOf(ObjectNode? node) =>
        node is { Database: { Active: { } connection } database }
            ? new DependencySubject(connection, database.Name, node.Type, node.Name, node.Parent ?? string.Empty)
            : null;

    private static void ShowDependencies(DependenciesViewModel dependencies, ObjectNode node)
    {
        if (SubjectOf(node) is not { } subject)
            return;
        // Shown first, so opening the panel does not load what the explorer selected before.
        _ = dependencies.ShowAsync(subject);
        dependencies.Show();
    }

    public void OpenSymbolDefinition(ActiveConnection? connection, SqlSymbolTarget target)
    {
        if (connection is null || _explorer.Databases.FirstOrDefault(d => d.Active == connection) is not { } database)
            return;

        if (target.Type == DatabaseObjectType.Package)
        {
            if (target.RoutineName is { } routineName && target.RoutineKind is { } kind)
            {
                var psqlKind = kind == OutlineRoutineKind.Procedure ? PsqlRoutineKind.Procedure : PsqlRoutineKind.Function;
                _ = ShowSourceAsync(database, DatabaseObjectType.Package, target.Name, (psqlKind, routineName));
            }
            else
            {
                _ = ShowSourceAsync(database, DatabaseObjectType.Package, target.Name);
            }
            return;
        }

        if (target.Type == DatabaseObjectType.Function)
        {
            _ = ShowSourceAsync(database, DatabaseObjectType.Function, target.Name);
            return;
        }

        if (ObjectEditors.Supports(target.Type))
            OpenEditor(database, target.Type, target.Name);
    }

    public void FindSymbolUsages(ActiveConnection? connection, SqlSymbolTarget target)
    {
        if (connection is null || _explorer.Databases.FirstOrDefault(d => d.Active == connection) is not { } database)
            return;

        var subject = new DependencySubject(connection, database.Name, target.Type, target.Name, string.Empty);
        _ = _dependencies.ShowAsync(subject);
        _dependencies.Show();
    }

    private async Task ExtractMetadataAsync(ExplorerNode node)
    {
        if (node.Database.Active is not { } active || !_connections.Connections.Contains(active))
            return;

        var obj = node as ObjectNode;
        using var preview = new MetadataViewModel(_dialogs, active.Session, obj?.Name ?? node.Database.Name, obj?.Type);
        _connections.Removed += OnRemoved;
        var load = preview.LoadAsync();
        try
        {
            _dialogs.ShowMetadata(preview);
        }
        finally
        {
            _connections.Removed -= OnRemoved;
            preview.Cancel();
            await load;
        }

        void OnRemoved(object? sender, ActiveConnection removed)
        {
            if (ReferenceEquals(removed, active))
                preview.Cancel();
        }
    }

    private void SearchMetadata(DatabaseNodeViewModel database)
    {
        if (database.Active is not { } active || !_connections.Connections.Contains(active))
            return;

        using var search = new MetadataSearchViewModel(database.Name, active.Checker,
            (match, token) => _explorer.RevealObjectAsync(database, active, match.Type, match.Name, token));
        _connections.Removed += OnRemoved;
        try
        {
            _dialogs.ShowMetadataSearch(search);
        }
        finally
        {
            _connections.Removed -= OnRemoved;
        }

        void OnRemoved(object? sender, ActiveConnection removed)
        {
            if (ReferenceEquals(removed, active))
                search.Disconnect();
        }
    }

    private void Connect(ExplorerViewModel explorer)
    {
        if (_coordinator.ShowManager(Recent) is not null)
            explorer.Show();
    }

    internal void OpenLocalFilePath(string path)
    {
        if (_coordinator.ConnectLocalFile(path) is not null)
            _explorer.Show();
    }

    internal void OpenDroppedFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                continue;

            var ext = Path.GetExtension(path);
            if (string.Equals(ext, ".fdb", StringComparison.OrdinalIgnoreCase))
                OpenLocalFilePath(path);
            else if (string.Equals(ext, ".sql", StringComparison.OrdinalIgnoreCase))
                OpenSqlFilePath(path);
        }
    }

    internal void OpenSqlFilePath(string path)
    {
        var existing = Documents.OfType<SqlEditorViewModel>()
            .FirstOrDefault(editor => string.Equals(editor.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            ActiveDocument = existing;
            return;
        }

        var database = ActiveDatabaseNode
            ?? _explorer.SelectedDatabase
            ?? _explorer.Databases.FirstOrDefault(d => d.IsConnected);

        SqlEditorViewModel? editor;
        if (database is not null)
        {
            editor = NewSqlEditor(database);
        }
        else
        {
            var target = ResolveEditorTarget(null)
                ?? new SqlEditorTarget(null, string.Empty, 3050, string.Empty, string.Empty, Strings.App_Name);
            editor = new SqlEditorViewModel(_connections, target, ++_lastSqlEditorNumber, _dialogs, _scriptDatabases);
            ApplyNewSqlTabDefaults(editor);
            OpenDocument(editor);
        }

        if (editor is null)
            return;

        try
        {
            editor.Load(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            editor.ShowError(string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_OpenFailed, Path.GetFileName(path), ex.Message));
        }
    }

    [RelayCommand]
    private void TogglePinDocument(DocumentViewModel? document)
    {
        if (document is null || !Documents.Contains(document))
            return;
        var active = ActiveDocument;
        document.IsPinned = !document.IsPinned;
        var target = Documents.Count(item => item.IsPinned && item != document);
        var current = Documents.IndexOf(document);
        if (current != target)
            Documents.Move(current, target);
        DocumentPinChanged?.Invoke(this, EventArgs.Empty);
        ActiveDocument = active;
        OnSessionChanged();
    }

    [RelayCommand]
    private async Task CloseOtherDocumentsAsync(DocumentViewModel? keep)
    {
        var target = keep ?? ActiveDocument;
        if (target is null)
            return;

        foreach (var doc in Documents.Where(d => !ReferenceEquals(d, target) && !d.IsPinned).ToList())
            await CloseDocumentAsync(doc);
    }

    [RelayCommand]
    private async Task CloseDocumentsToRightAsync(DocumentViewModel? anchor)
    {
        var target = anchor ?? ActiveDocument;
        if (target is null)
            return;

        var index = Documents.IndexOf(target);
        if (index < 0 || index + 1 >= Documents.Count)
            return;

        foreach (var doc in Documents.Skip(index + 1).Where(d => !d.IsPinned).ToList())
            await CloseDocumentAsync(doc);
    }

    [RelayCommand]
    private void OpenLocalFile()
    {
        if (_dialogs.PickFileToOpen(Strings.Connect_BrowseTitle, Strings.Connect_BrowseFilter) is { } path
            && _coordinator.ConnectLocalFile(path) is not null)
            _explorer.Show();
    }

    [RelayCommand]
    private async Task OpenSavedAsync(SavedConnection saved)
    {
        if (await _coordinator.ConnectAsync(saved) is not null)
            _explorer.Show();
    }

    [RelayCommand]
    private async Task OpenRecentAsync(RecentConnection recent)
    {
        if (await _coordinator.ConnectRecentAsync(recent) is not null)
            _explorer.Show();
    }

    // A new SQL editor tab on a connected database: "SQL 1", "SQL 2", ...
    private SqlEditorViewModel? NewSqlEditor(DatabaseNodeViewModel database)
    {
        if (database.Active is not { } connection)
            return null;

        var editor = new SqlEditorViewModel(_connections, connection, database.Name, ++_lastSqlEditorNumber, _dialogs, _scriptDatabases);
        ApplyNewSqlTabDefaults(editor);
        OpenDocument(editor);
        return editor;
    }

    private async Task GenerateSqlAsync(ObjectNode node, SqlTemplateKind kind)
    {
        if (node.Database.Active is not { } connection)
            return;

        SchemaOutline? outline = connection.Schema.Current;
        if (outline is null)
        {
            try
            {
                outline = await connection.Schema.GetAsync();
            }
            catch (CoreException)
            {
                outline = null;
            }
        }

        if (NewSqlEditor(node.Database) is { } editor)
            editor.Text = SqlTemplateGenerator.Generate(node.Type, node.Name, kind, outline);
    }

    // Opens a .sql file in a new editor on the selected database, or shows the tab that has it.
    private async Task OpenScriptRunAsync()
    {
        if (_explorer.SelectedDatabase is not { IsConnected: true, Active: { } connection } database ||
            _dialogs.PickFileToOpen(Strings.Script_RunFile, Strings.SqlEditor_FileFilter) is not { } path)
            return;

        var editor = new SqlEditorViewModel(_connections, connection, database.Name, ++_lastSqlEditorNumber, _dialogs, _scriptDatabases);
        try
        {
            var info = await Task.Run(() =>
            {
                using var reader = FireStudio.App.Features.Scripts.ScriptFileEncoding.Open(path, CancellationToken.None);
                return (reader.CurrentEncoding, reader.BaseStream.Length);
            });
            editor.ConfigureFileRun(path, info.CurrentEncoding, info.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            editor.ConfigureFileRun(path, new System.Text.UTF8Encoding(false, true), 0);
            editor.ShowError(string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_OpenFailed, Path.GetFileName(path), ex.Message));
        }
        OpenDocument(editor);
    }

    private void OpenSqlFile()
    {
        if (_explorer.SelectedDatabase is not { IsConnected: true } database
            || _dialogs.PickFileToOpen(Strings.SqlEditor_OpenTitle, Strings.SqlEditor_FileFilter) is not { } path)
            return;

        var existing = Documents.OfType<SqlEditorViewModel>()
            .FirstOrDefault(editor => string.Equals(editor.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            ActiveDocument = existing;
            return;
        }

        if (NewSqlEditor(database) is not { } editor)
            return;
        try
        {
            editor.Load(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            editor.ShowError(string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_OpenFailed, Path.GetFileName(path), ex.Message));
        }
    }

    // Shows a connected database's properties, reusing its tab if already open (and reading them
    // again, as they change while the database is used).
    private void OpenProperties(DatabaseNodeViewModel database)
    {
        if (database.Active is not { } connection)
            return;

        if (Documents.FirstOrDefault(d => d.ContentId == DatabasePropertiesViewModel.ContentIdFor(connection)) is DatabasePropertiesViewModel existing)
        {
            ActiveDocument = existing;
            _ = existing.LoadAsync();
            return;
        }

        var document = new DatabasePropertiesViewModel(connection, database.Name);
        OpenDocument(document);
        _ = document.LoadAsync();
    }

    private void OpenDatabaseDocumentation(DatabaseNodeViewModel database)
    {
        if (database.Active is not { } connection)
            return;
        if (Documents.FirstOrDefault(document => document.ContentId == DatabaseDocumentationViewModel.ContentIdFor(connection)) is { } existing)
        {
            ActiveDocument = existing;
            return;
        }

        var documentation = new DatabaseDocumentationViewModel(connection, database.Name, _dialogs);
        OpenDocument(documentation);
        _ = documentation.RefreshCommand.ExecuteAsync(null);
    }

    private void OpenDatabaseDesigner(DatabaseNodeViewModel database)
    {
        if (database.Active is not { } connection)
            return;
        if (Documents.FirstOrDefault(document => document.ContentId == DatabaseDesignerViewModel.ContentIdFor(connection)) is { } existing)
        {
            ActiveDocument = existing;
            return;
        }

        var designer = new DatabaseDesignerViewModel(connection, database.Name, _dialogs,
            name => OpenEditor(database, DatabaseObjectType.Table, name));
        OpenDocument(designer);
        _ = designer.RefreshCommand.ExecuteAsync(null);
    }

    private void OpenActiveTransactions(DatabaseNodeViewModel database)
    {
        if (database.Active is not { } connection)
            return;
        if (Documents.FirstOrDefault(document => document.ContentId == ActiveTransactionsViewModel.ContentIdFor(connection)) is { } existing)
        {
            ActiveDocument = existing;
            return;
        }

        var monitor = new ActiveTransactionsViewModel(connection, database.Name, _dialogs);
        OpenDocument(monitor);
        _ = monitor.RefreshCommand.ExecuteAsync(null);
    }

    // Opens, or focuses, the one tab a tool has per connection; start runs its first read.
    private void OpenPerConnection<T>(DatabaseNodeViewModel database, Func<ActiveConnection, string> contentId,
        Func<ActiveConnection, T> create, Func<T, Task>? start) where T : DocumentViewModel
    {
        if (database.Active is not { } connection)
            return;
        if (Documents.FirstOrDefault(document => document.ContentId == contentId(connection)) is { } existing)
        {
            ActiveDocument = existing;
            return;
        }

        var tool = create(connection);
        OpenDocument(tool);
        if (start is not null)
            _ = start(tool);
    }

    private void OpenDatabaseStatistics(DatabaseNodeViewModel database) =>
        OpenPerConnection(database, DatabaseStatisticsViewModel.ContentIdFor, connection => new DatabaseStatisticsViewModel(connection, database.Name), tool => tool.RefreshCommand.ExecuteAsync(null));

    private void OpenIndexStatistics(DatabaseNodeViewModel database) =>
        OpenPerConnection(database, IndexStatisticsViewModel.ContentIdFor, connection => new IndexStatisticsViewModel(connection, database.Name), tool => tool.RefreshCommand.ExecuteAsync(null));

    private void OpenCodeAnalyzer(DatabaseNodeViewModel database) =>
        OpenPerConnection(database, CodeAnalyzerViewModel.ContentIdFor, connection =>
        {
            var analyzer = new CodeAnalyzerViewModel(connection, database.Name);
            analyzer.OpenRequested += (_, finding) => OpenEditor(database, finding.Type, finding.ObjectName);
            return analyzer;
        }, tool => tool.RefreshCommand.ExecuteAsync(null));

    private void OpenTrace(DatabaseNodeViewModel database) =>
        OpenPerConnection(database, TraceViewModel.ContentIdFor, connection => new TraceViewModel(connection, database.Name), null);

    private void OpenSqlMonitor(DatabaseNodeViewModel database)
    {
        if (database.Active is not { } connection)
            return;
        if (Documents.FirstOrDefault(document => document.ContentId == SqlMonitorViewModel.ContentIdFor(connection)) is { } existing)
        {
            ActiveDocument = existing;
            return;
        }

        var monitor = new SqlMonitorViewModel(connection, database.Name, _dialogs);
        OpenDocument(monitor);
        _ = monitor.RefreshCommand.ExecuteAsync(null);
    }

    private void OpenSecurity(DatabaseNodeViewModel database)
    {
        if (database.Active is not { } connection)
            return;
        if (Documents.FirstOrDefault(document => document.ContentId == SecurityViewModel.ContentIdFor(connection)) is { } existing)
        {
            ActiveDocument = existing;
            return;
        }

        var security = new SecurityViewModel(connection, database.Name, _dialogs);
        OpenDocument(security);
        _ = security.RefreshCommand.ExecuteAsync(null);
    }

    private void OpenMaintenance(DatabaseNodeViewModel? database)
    {
        var active = database?.Active;
        var registration = database?.Saved;
        var id = registration?.Id ?? active?.Id;
        var contentId = id is { } connectionId ? $"database.maintenance:{connectionId:D}" : "database.maintenance:local";
        if (Documents.FirstOrDefault(document => document.ContentId == contentId) is { } existing)
        {
            ActiveDocument = existing;
            return;
        }

        var settings = active?.Session.Settings is { } current
            ? ConnectionTransport.Copy(current)
            : registration is { } saved ? _coordinator.MaintenanceSettings(saved)
            : new ConnectionSettings { Database = "", User = "SYSDBA" };
        var maintenance = new MaintenanceViewModel(contentId, id is null ? Strings.Explorer_Local : database!.Name, settings,
            () => database?.Active, DisconnectForMaintenanceAsync, _dialogs);
        OpenDocument(maintenance);
    }

    internal async Task<bool> DisconnectForMaintenanceAsync(ActiveConnection connection)
    {
        if (_connections.ConfirmDisconnect is { } confirm && !await confirm(connection))
            return false;
        var editors = Documents.OfType<SqlEditorViewModel>().Where(editor => editor.Connection == connection).ToArray();
        _connections.Disconnect(connection);
        await Task.WhenAll(editors.Select(editor => editor.WhenFileConnectionClosed)
            .Append(connection.Editor.Closed).Append(connection.Checker.WhenClosed));
        return true;
    }

    private void OpenInstances()
    {
        if (Documents.FirstOrDefault(document => document.ContentId == InstancesViewModel.DocumentId) is { } existing)
        {
            ActiveDocument = existing;
            return;
        }
        var instances = new InstancesViewModel(_dialogs);
        OpenDocument(instances);
        _ = instances.RefreshCommand.ExecuteAsync(null);
    }

    private SavedQueriesViewModel CreateSavedQueriesViewModel()
    {
        var vm = new SavedQueriesViewModel(_savedQueries, _savedQueryLocalState, _saved, _connections, _dialogs);
        vm.OpenInEditorRequested += (_, entry) => OpenSavedQueryInEditor(entry);
        vm.RunRequested += (_, entry) => _ = RunSavedQueryAsync(entry);
        vm.MultiDbRunRequested += (_, entry) => _ = RunSavedQueryMultiDbAsync(entry);
        return vm;
    }

    private void OpenSavedQueries()
    {
        if (Documents.OfType<SavedQueriesViewModel>().FirstOrDefault() is { } existing)
        {
            ActiveDocument = existing;
            return;
        }

        OpenDocument(CreateSavedQueriesViewModel());
    }

    private IReadOnlyList<SavedQueryEntry> GetSearchableSavedQueries()
    {
        if (Documents.OfType<SavedQueriesViewModel>().FirstOrDefault() is { } open)
            return open.GetSearchableEntries();

        var local = _savedQueries.Queries.Select(q => new SavedQueryEntry(
            QueryKey: $"local:{q.Id:N}",
            Query: q,
            Source: SavedQuerySourceKind.Local,
            Safety: SavedQueryClassifier.Classify(q.Sql)));
        return local.Concat(BuiltInStarterQueries.All).ToList();
    }

    private void SaveToLibraryFromEditor()
    {
        if (ActiveSqlEditor is not { IsFileRun: false } editor)
            return;

        var sql = editor.SelectionLength > 0 && editor.SelectionStart + editor.SelectionLength <= editor.Text.Length
            ? editor.Text.Substring(editor.SelectionStart, editor.SelectionLength)
            : editor.Text;
        if (string.IsNullOrWhiteSpace(sql))
            return;

        var title = Path.GetFileNameWithoutExtension(editor.FilePath) ?? editor.Title;
        SaveSqlToLibrary(title, sql, editor.Target.SavedConnectionId);
    }

    private void SaveToLibraryFromHistory(QueryHistoryEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Sql))
            return;

        var suggested = entry.OneLine.Length > 48 ? entry.OneLine[..48] : entry.OneLine;
        SaveSqlToLibrary(suggested, entry.Sql, entry.Target?.SavedConnectionId);
    }

    private void SaveSqlToLibrary(string suggestedTitle, string sql, Guid? defaultConnectionId)
    {
        var scopes = new List<SaveQueryScopeOption> { new(null, Strings.SavedQueries_ScopeGlobal) };
        foreach (var saved in _saved.Items.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            scopes.Add(new SaveQueryScopeOption(saved.Id, saved.Name));

        var libraries = new List<SaveQueryLibraryTarget> { new(null, Strings.SavedQueries_SourceLocal) };
        foreach (var lib in _savedQueries.SharedLibraries.Where(l => !l.IsReadOnly))
            libraries.Add(new SaveQueryLibraryTarget(lib.Id, lib.Name));

        var request = new SaveQueryRequest(
            SuggestedTitle: string.IsNullOrWhiteSpace(suggestedTitle) ? Strings.SavedQueries_DefaultNewTitle : suggestedTitle.Trim(),
            Sql: sql,
            SuggestedFolder: string.Empty,
            SuggestedTags: [],
            Scopes: scopes,
            DefaultConnectionId: defaultConnectionId,
            Libraries: libraries);

        if (_dialogs.ShowSaveQuery(request) is not { } result)
            return;

        var now = DateTimeOffset.UtcNow;
        var query = new SavedQuery
        {
            Id = Guid.NewGuid(),
            Title = result.Title,
            Description = result.Description,
            Sql = sql,
            Folder = result.Folder,
            Tags = result.Tags,
            Parameters = SavedQueryClassifier.ReconcileParameters(sql, null),
            ConnectionId = result.ConnectionId,
            IsPinned = false,
            CreatedUtc = now,
            UpdatedUtc = now,
        };

        if (result.TargetLibraryId is { } libId && _savedQueries.SharedLibraries.FirstOrDefault(l => l.Id == libId) is { } cfg)
        {
            var lib = new SharedQueryLibrary(cfg);
            lib.Create(query);
            if (Documents.OfType<SavedQueriesViewModel>().FirstOrDefault() is { } openSaved)
                openSaved.RetryOfflineLibrariesCommand.Execute(null);
            OpenSavedQueries();
            return;
        }

        var added = _savedQueries.Add(query);
        if (Documents.OfType<SavedQueriesViewModel>().FirstOrDefault() is { } open)
            open.FocusQuery(added.Id);
    }

    private void PinSavedQueryToDatabase(DatabaseNodeViewModel database)
    {
        var pinned = _explorer.GetFavourites(database)
            .Where(i => i.Kind == FavouriteKind.SavedQuery)
            .Select(i => i.QueryKey)
            .ToHashSet(StringComparer.Ordinal);
        var dbId = database.Saved?.Id;
        var candidates = GetSearchableSavedQueries()
            .Where(e => !pinned.Contains(e.QueryKey))
            .OrderByDescending(e => dbId is not null && e.Query.ConnectionId == dbId)
            .ThenBy(e => e.Query.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (candidates.Count == 0)
        {
            Toasts.Show(Strings.Explorer_PinSavedQueryTitle, Strings.Explorer_NoSavedQueriesToPin, ToastSeverity.Info);
            return;
        }

        var choices = candidates
            .Select(e => new DialogChoice(string.IsNullOrEmpty(e.Query.Folder) ? e.Query.Title : $"{e.Query.Title} ({e.Query.Folder})"))
            .ToList();
        var picked = _dialogs.Choose(
            Strings.Explorer_PinSavedQueryTitle,
            string.Format(CultureInfo.CurrentCulture, Strings.Explorer_PinSavedQueryPrompt, database.Name),
            choices);
        if (picked is >= 0 && picked.Value < candidates.Count)
            _explorer.PinSavedQuery(database, candidates[picked.Value].QueryKey);
    }

    private SqlEditorViewModel OpenSqlEditorForQuery(SavedQueryEntry entry, ActiveConnection connection, string databaseName)
    {
        var target = SqlEditorTarget.Of(connection, databaseName);
        var editor = new SqlEditorViewModel(_connections, target, ++_lastSqlEditorNumber, _dialogs, _scriptDatabases)
        {
            Text = entry.Query.Sql,
        };
        ApplyNewSqlTabDefaults(editor);
        var localState = _savedQueryLocalState.Get(entry.QueryKey);
        editor.SeedParameters(entry.Query.Parameters, localState.LastParameters, values =>
            _savedQueryLocalState.RecordRun(entry.QueryKey, _clock.GetUtcNow(), values));
        OpenDocument(editor);
        return editor;
    }

    private void OpenSavedQueryInEditorForDatabase(SavedQueryEntry entry, DatabaseNodeViewModel database)
    {
        if (database.Active is { } connection)
            OpenSqlEditorForQuery(entry, connection, database.Name);
    }

    private async Task RunSavedQueryForDatabaseAsync(SavedQueryEntry entry, DatabaseNodeViewModel database)
    {
        if (database.Active is not { } connection)
            return;

        if (entry.Safety != SavedQuerySafetyKind.ReadOnly && connection.IsProduction)
        {
            var message = string.Format(CultureInfo.CurrentCulture, Strings.SavedQueries_ProductionRunConfirm, entry.Query.Title, database.Name);
            if (!_dialogs.Confirm(Strings.SavedQueries_ProductionRunTitle, message))
                return;
        }

        _savedQueryLocalState.RecordRun(entry.QueryKey, _clock.GetUtcNow());
        var editor = OpenSqlEditorForQuery(entry, connection, database.Name);
        if (editor.RunCommand.CanExecute(null))
            editor.RunCommand.Execute(null);
        await Task.CompletedTask;
    }

    private void OpenSavedQueryInEditor(SavedQueryEntry entry)
    {
        var target = ResolveEditorTarget(entry.Query.ConnectionId);
        if (target is null)
            return;

        var editor = new SqlEditorViewModel(_connections, target, ++_lastSqlEditorNumber, _dialogs, _scriptDatabases)
        {
            Text = entry.Query.Sql,
        };
        ApplyNewSqlTabDefaults(editor);
        var localState = _savedQueryLocalState.Get(entry.QueryKey);
        editor.SeedParameters(entry.Query.Parameters, localState.LastParameters, values =>
            _savedQueryLocalState.RecordRun(entry.QueryKey, _clock.GetUtcNow(), values));
        OpenDocument(editor);
    }

    private string ConnectionLabel(ActiveConnection connection)
    {
        if (connection.SavedConnectionId is { } id && _saved.Find(id) is { } saved)
            return saved.Name;
        var db = connection.Session.Settings.Database;
        return string.IsNullOrWhiteSpace(db) ? Strings.SavedQueries_ScopeGlobal : Path.GetFileName(db);
    }

    private async Task RunSavedQueryAsync(SavedQueryEntry entry)
    {
        var connection = await ResolveRunConnectionAsync(entry.Query.ConnectionId);
        if (connection is null)
            return;

        var connName = ConnectionLabel(connection);
        if (entry.Safety != SavedQuerySafetyKind.ReadOnly && connection.IsProduction)
        {
            var message = string.Format(CultureInfo.CurrentCulture, Strings.SavedQueries_ProductionRunConfirm, entry.Query.Title, connName);
            if (!_dialogs.Confirm(Strings.SavedQueries_ProductionRunTitle, message))
                return;
        }

        _savedQueryLocalState.RecordRun(entry.QueryKey, _clock.GetUtcNow());
        var target = SqlEditorTarget.Of(connection, connName);
        var editor = new SqlEditorViewModel(_connections, target, ++_lastSqlEditorNumber, _dialogs, _scriptDatabases)
        {
            Text = entry.Query.Sql,
        };
        ApplyNewSqlTabDefaults(editor);
        var localState = _savedQueryLocalState.Get(entry.QueryKey);
        editor.SeedParameters(entry.Query.Parameters, localState.LastParameters, values =>
            _savedQueryLocalState.RecordRun(entry.QueryKey, _clock.GetUtcNow(), values));
        OpenDocument(editor);
        if (editor.RunCommand.CanExecute(null))
            editor.RunCommand.Execute(null);
    }

    private async Task RunSavedQueryMultiDbAsync(SavedQueryEntry entry)
    {
        if (entry.Safety != SavedQuerySafetyKind.ReadOnly)
            return;

        var connected = _connections.Connections.ToList();
        if (connected.Count == 0)
        {
            Connect(_explorer);
            return;
        }

        var selected = _dialogs.PickMultiDbConnections(entry.Query.Title, connected);
        if (selected is not { Count: > 0 })
            return;

        var sql = entry.Query.Sql;
        var statements = SqlScript.Split(sql);
        var paramNames = SqlExecutionGuard.ExtractNamedParameters(statements);
        if (paramNames.Count > 0)
        {
            var localState = _savedQueryLocalState.Get(entry.QueryKey);
            var inputs = paramNames.Select(name =>
            {
                var def = entry.Query.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
                if (localState.LastParameters is not null && localState.LastParameters.TryGetValue(name, out var prev))
                    return new SqlParameterInput(name, prev.Value, prev.IsNull, def?.Description ?? "", def?.TypeHint ?? "");
                return new SqlParameterInput(name, def?.DefaultValue ?? string.Empty, false, def?.Description ?? "", def?.TypeHint ?? "");
            }).ToList();

            if (_dialogs.PromptSqlParameters(inputs) is not { } entered)
                return;

            _savedQueryLocalState.RecordRun(entry.QueryKey, _clock.GetUtcNow(), entered);
            sql = SqlExecutionGuard.ApplyParameters(sql, entered);
        }
        else
        {
            _savedQueryLocalState.RecordRun(entry.QueryKey, _clock.GetUtcNow());
        }

        var doc = new MultiDbQueryResultViewModel(
            entry.Query.Title,
            sql,
            selected,
            _connections,
            _dialogs,
            $"multi-db-{++_lastMultiDbNumber}");
        OpenDocument(doc);
        await doc.StartAsync();
    }

    private SqlEditorTarget? ResolveEditorTarget(Guid? scopedConnectionId)
    {
        if (scopedConnectionId is { } id)
        {
            if (_connections.FindBySavedConnection(id) is { } open)
                return SqlEditorTarget.Of(open, ConnectionLabel(open));
            if (_saved.Find(id) is { } saved)
                return new SqlEditorTarget(saved.Id, saved.Host, saved.Port, saved.Database, saved.User, saved.Name);
        }

        if (ActiveSqlEditor is { Target: { } activeTarget })
            return activeTarget;
        if (_explorer.SelectedDatabase?.Active is { } selected)
            return SqlEditorTarget.Of(selected, _explorer.SelectedDatabase.Name);
        if (_connections.Connections.FirstOrDefault() is { } first)
            return SqlEditorTarget.Of(first, ConnectionLabel(first));
        if (_saved.Items.FirstOrDefault() is { } firstSaved)
            return new SqlEditorTarget(firstSaved.Id, firstSaved.Host, firstSaved.Port, firstSaved.Database, firstSaved.User, firstSaved.Name);
        return null;
    }

    private async Task<ActiveConnection?> ResolveRunConnectionAsync(Guid? scopedConnectionId)
    {
        if (scopedConnectionId is { } id)
        {
            if (_connections.FindBySavedConnection(id) is { } open)
                return open;

            if (_saved.Find(id) is { } saved)
                return await _coordinator.ConnectAsync(saved);
        }

        var connected = _connections.Connections.ToList();
        if (connected.Count == 0)
        {
            Connect(_explorer);
            return _connections.Connections.FirstOrDefault();
        }

        if (connected.Count == 1)
            return connected[0];

        var choices = connected.Select(c => new DialogChoice(ConnectionLabel(c))).ToList();
        var picked = _dialogs.Choose(Strings.SavedQueries_PickConnectionTitle, Strings.SavedQueries_PickConnectionMessage, choices);
        return picked is >= 0 && picked < connected.Count ? connected[picked.Value] : null;
    }

    private static async Task CountTableRowsAsync(OutputViewModel output, ObjectNode node)
    {
        if (node.Database.Active is not { } connection)
            return;
        output.Show();
        try
        {
            var result = await connection.Session.ExecuteAsync($"select count(*) from {TableQuery.Quote(node.Name)}");
            var count = Convert.ToInt64(result.Rows[0][0], CultureInfo.InvariantCulture);
            output.WriteLine(string.Format(CultureInfo.CurrentCulture, Strings.Explorer_TableRowCount, node.Database.Name, node.Name, count));
        }
        catch (CoreException error)
        {
            output.WriteLine(string.Format(CultureInfo.CurrentCulture, Strings.Explorer_TableRowCountError, node.Name, error.Message));
        }
    }

    private bool CanRevealActiveObject() => ActiveExplorerObject() is not null;

    private (DatabaseObjectType Type, string Name)? ActiveExplorerObject() => ActiveDocument switch
    {
        TableDataViewModel table => (table.ObjectType, table.Table),
        ObjectEditorViewModel { Name: { } name } editor => (editor.Type, name),
        PsqlSourceDocumentViewModel source => (source.ObjectType, source.ObjectName),
        DatabaseDesignerViewModel { SelectedTable: { } table } => (DatabaseObjectType.Table, table.Name),
        _ => null
    };

    [RelayCommand(CanExecute = nameof(CanRevealActiveObject))]
    private async Task RevealActiveObjectAsync()
    {
        if (ActiveExplorerObject() is { } subject && ActiveDatabaseNode is { Active: { } connection } database)
            await _explorer.RevealObjectAsync(database, connection, subject.Type, subject.Name, CancellationToken.None);
    }

    private TableDataViewModel CreateConfiguredTableData(
        ActiveConnection connection,
        string databaseName,
        string tableName,
        DatabaseObjectType objectType,
        string? initialFilter = null,
        string? contentId = null,
        string? initialSortColumn = null,
        bool initialSortDescending = false)
    {
        var document = new TableDataViewModel(connection, databaseName, tableName, _dialogs, objectType,
            initialFilter, contentId, initialSortColumn, initialSortDescending)
        {
            RowsPerPage = _settings.Current.TablePageSize,
            ViewStateStore = _tableViewState,
            RememberColumnLayout = _settings.Current.RememberColumnLayout,
        };
        document.NavigateForeignKeyRequested += (_, target) =>
        {
            if (_explorer.Databases.FirstOrDefault(d => d.Active == connection) is { } dbNode)
                OpenForeignKeyTarget(dbNode, target);
        };
        return document;
    }

    // Shows a table's or view's rows, reusing its tab if already open.
    private void OpenTableData(ObjectNode node)
    {
        if (node.Database.Active is not { } connection)
            return;

        var contentId = TableDataViewModel.ContentIdFor(connection, node.Name);
        if (Documents.FirstOrDefault(d => d.ContentId == contentId) is { } existing)
        {
            ActiveDocument = existing;
            return;
        }

        var document = CreateConfiguredTableData(connection, node.Database.Name, node.Name, node.Type, contentId: contentId);
        OpenDocument(document);
        _ = document.LoadAsync();
    }

    private void OpenForeignKeyTarget(DatabaseNodeViewModel database, ForeignKeyTarget target)
    {
        if (database.Active is not { } connection)
            return;

        var defaultId = TableDataViewModel.ContentIdFor(connection, target.TargetTable);
        var existing = Documents.OfType<TableDataViewModel>().FirstOrDefault(d => d.ContentId == defaultId);
        if (existing is not null && !existing.HasChanges && !existing.IsLoading)
        {
            ActiveDocument = existing;
            _ = existing.ApplyFilterTextAsync(target.Filter);
            return;
        }

        var contentId = existing is null
            ? defaultId
            : $"table:{connection.Id:N}:{target.TargetTable}:fk:{Guid.NewGuid():N}";
        var document = new TableDataViewModel(connection, database.Name, target.TargetTable, _dialogs,
            DatabaseObjectType.Table, target.Filter, contentId)
        {
            RowsPerPage = _settings.Current.TablePageSize,
            ViewStateStore = _tableViewState,
            RememberColumnLayout = _settings.Current.RememberColumnLayout,
        };
        document.NavigateForeignKeyRequested += (_, next) => OpenForeignKeyTarget(database, next);
        OpenDocument(document);
        _ = document.LoadAsync();
    }

    // Opens a function or package in the read-only PSQL source viewer, reusing its tab if already open.
    private async Task<PsqlSourceDocumentViewModel?> ShowSourceAsync(
        DatabaseNodeViewModel database, DatabaseObjectType type, string name, (PsqlRoutineKind Kind, string Name)? routine = null)
    {
        if (database.Active is not { } connection || type is not (DatabaseObjectType.Function or DatabaseObjectType.Package))
            return null;

        var contentId = PsqlSourceDocumentViewModel.ContentIdFor(connection, type, name);
        if (Documents.FirstOrDefault(d => d.ContentId == contentId) is PsqlSourceDocumentViewModel existing)
        {
            ActiveDocument = existing;
            if (routine is { } target)
                await existing.SelectRoutineAsync(target.Kind, target.Name);
            return existing;
        }

        var viewer = new PsqlSourceDocumentViewModel(connection, database.Name, type, name);
        viewer.ApplySettings(_settings.Current);
        _debugger.Attach(viewer);
        OpenDocument(viewer);
        await viewer.LoadAsync();
        if (routine is { } initial)
            await viewer.SelectRoutineAsync(initial.Kind, initial.Name);
        return viewer;
    }

    // Edits an object, reusing its editor if already open, or creates one (name null). After an
    // Apply the explorer reloads the object's folder, so new and renamed objects show up.
    private void OpenEditor(DatabaseNodeViewModel database, DatabaseObjectType type, string? name) =>
        _ = ShowEditorAsync(database, type, name);

    private ObjectEditorViewModel CreateConfiguredEditor(
        ActiveConnection connection,
        string databaseName,
        DatabaseObjectType type,
        string? name)
    {
        var editor = ObjectEditors.Create(connection, databaseName, type, name);
        editor.ApplySettings(_settings.Current);
        editor.ConfirmApply = statements => ConfirmProductionObjectApply(databaseName, editor.Name, statements);
        if (editor is IDebuggableDocument debuggable)
            _debugger.Attach(debuggable);
        editor.Applied += (_, _) => connection.NotifySchemaChanged(type);
        editor.AppliedScript += (_, ddl) =>
        {
            if (_settings.Current.AutoSnapshotObjectHistory
                && editor.Name is { } objectName
                && ObjectVersionHistoryStore.IsTrackedObjectType(editor.Type))
            {
                _objectHistory.Record(connection.Session.Settings.Database, editor.Type, objectName, ddl);
            }
        };
        editor.HistoryRequested += (_, _) =>
        {
            if (_explorer.Databases.FirstOrDefault(d => d.Active == connection) is { } dbNode)
                ShowObjectHistory(dbNode, connection, editor);
        };
        editor.DropRequested += (_, _) =>
        {
            if (_explorer.Databases.FirstOrDefault(d => d.Active == connection) is { } dbNode)
                _ = DropObjectAsync(dbNode, type, editor.Name!, editor);
        };
        return editor;
    }

    // Returns true when any DDL statement drops something or changes a column's type.
    internal static bool HasDestructiveObjectStatement(IReadOnlyList<string> statements) =>
        statements.Any(statement =>
            Regex.IsMatch(statement, @"^\s*drop\b", RegexOptions.IgnoreCase)
            || Regex.IsMatch(statement, @"\balter\b[\s\S]*?\bdrop\b", RegexOptions.IgnoreCase)
            || Regex.IsMatch(statement, @"\balter\b[\s\S]*?\btype\b", RegexOptions.IgnoreCase));

    private bool ConfirmProductionObjectApply(string databaseName, string? objectName, IReadOnlyList<string> statements)
    {
        var ddl = string.Join(Environment.NewLine + Environment.NewLine, statements);
        if (HasDestructiveObjectStatement(statements) && !string.IsNullOrWhiteSpace(objectName))
            return _dialogs.ConfirmTyped(Strings.SqlEditor_ProductionTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.ObjectEditor_ProductionApplyDestructivePrompt, databaseName, objectName, ddl),
                objectName, Strings.Editor_Apply);
        return _dialogs.Confirm(Strings.SqlEditor_ProductionTitle,
            string.Format(CultureInfo.CurrentCulture, Strings.ObjectEditor_ProductionApplyPrompt, databaseName, ddl));
    }

    // Shows the editor and returns it once it has loaded; null when there is none for the type.
    internal async Task<ObjectEditorViewModel?> ShowEditorAsync(DatabaseNodeViewModel database, DatabaseObjectType type, string? name)
    {
        if (database.Active is not { } connection || !ObjectEditors.Supports(type))
            return null;

        if (name is not null
            && Documents.FirstOrDefault(d => d.ContentId == ObjectEditorViewModel.ContentIdFor(connection, type, name)) is ObjectEditorViewModel existing)
        {
            ActiveDocument = existing;
            return existing;
        }

        var editor = CreateConfiguredEditor(connection, database.Name, type, name);
        OpenDocument(editor);
        await editor.LoadAsync();
        return editor;
    }

    private void ShowObjectHistory(DatabaseNodeViewModel database, ActiveConnection connection, ObjectEditorViewModel editor)
    {
        if (editor.Name is not { } objectName)
            return;

        var model = new ObjectHistoryViewModel(
            connection.Session.Settings.Database,
            database.Name,
            editor.Type,
            objectName,
            editor.Script,
            _objectHistory,
            _dialogs.CopyText,
            ddl =>
            {
                if (NewSqlEditor(database) is { } sqlTab)
                    sqlTab.Text = ddl;
            });
        _dialogs.ShowObjectHistory(model);
    }

    private IReadOnlyList<SqlTabCompareItem> GetSqlCompareItems()
    {
        var items = new List<SqlTabCompareItem>();
        foreach (var sql in Documents.OfType<SqlEditorViewModel>())
            items.Add(new SqlTabCompareItem(sql.ContentId, sql.Title, sql.Text));
        foreach (var obj in Documents.OfType<ObjectEditorViewModel>())
            items.Add(new SqlTabCompareItem(obj.ContentId, obj.Title, obj.Script));
        return items;
    }

    private void OpenFindInTabs()
    {
        string? initialQuery = null;
        if (ActiveSqlEditor is { IsFileRun: false, SelectionLength: > 0 } sql
            && sql.SelectionStart >= 0
            && sql.SelectionStart + sql.SelectionLength <= sql.Text.Length)
        {
            var selected = sql.Text.Substring(sql.SelectionStart, sql.SelectionLength);
            if (!selected.Contains('\n') && !selected.Contains('\r'))
                initialQuery = selected;
        }
        FindInTabs.OpenAndFocus(initialQuery);
    }

    private void OpenSqlTextCompare()
    {
        var items = GetSqlCompareItems();
        if (items.Count < 2)
            return;
        _dialogs.ShowSqlCompare(new SqlTextCompareViewModel(items, _dialogs.CopyText));
    }

    // Drops an object after asking, from its editor or the explorer. Once dropped, its editor and
    // data tabs close and its folder reloads. When Firebird refuses, the reason shows in the
    // object's editor, opened if needed, next to what it is about.
    internal async Task DropObjectAsync(DatabaseNodeViewModel database, DatabaseObjectType type, string name, ObjectEditorViewModel? from = null)
    {
        if (database.Active is not { } connection
            || !_pendingDrops.Add((connection, type, name)))
            return;

        try
        {
            if (connection.IsProduction && type == DatabaseObjectType.Table
                && !_dialogs.ConfirmTyped(Strings.Drop_Title,
                    string.Format(CultureInfo.CurrentCulture, Strings.Drop_ProductionTablePrompt, name, database.Name),
                    name, Strings.Drop_ConfirmChoice))
                return;

            var choice = _dialogs.Choose(Strings.Drop_Title, ObjectEditors.DropPrompt(type, name),
                new DialogChoice(Strings.Drop_CopyDdlAndDrop, DialogChoiceKind.Danger),
                new DialogChoice(Strings.Drop_ConfirmChoice, DialogChoiceKind.Danger));
            if (choice is null || choice == 0 && !await CopyDefinitionAsync() || database.Active != connection)
                return;

            await ObjectEditors.DropAsync(connection, type, name);

            var gone = new[] { ObjectEditorViewModel.ContentIdFor(connection, type, name), TableDataViewModel.ContentIdFor(connection, name) };
            foreach (var document in Documents.Where(d => d is IDatabaseDocument && gone.Contains(d.ContentId)).ToList())
            {
                document.CloseRequested -= OnDocumentCloseRequested;
                Documents.Remove(document);
            }
            connection.NotifySchemaChanged(type);
        }
        catch (CoreException ex)
        {
            await ShowDropErrorAsync(ex.Message);
        }
        finally
        {
            _pendingDrops.Remove((connection, type, name));
        }

        async Task<bool> CopyDefinitionAsync()
        {
            using var preview = new MetadataViewModel(_dialogs, connection.Session, name, type);
            void OnRemoved(object? sender, ActiveConnection removed)
            {
                if (ReferenceEquals(removed, connection))
                    preview.Cancel();
            }
            _connections.Removed += OnRemoved;
            try
            {
                await preview.LoadAsync();
                if (database.Active != connection)
                    return false;
                if (preview.CanCopyObjectDdl)
                    preview.CopyObjectDdl(_dialogs.CopyText);
                if (preview.Error is { } error)
                {
                    await ShowDropErrorAsync(string.Format(CultureInfo.CurrentCulture, Strings.Drop_CopyFailed, error));
                    return false;
                }
                return preview.CanCopyObjectDdl;
            }
            finally { _connections.Removed -= OnRemoved; }
        }

        async Task ShowDropErrorAsync(string error)
        {
            if (database.Active == connection && (from is not null && Documents.Contains(from) ? from
                : await ShowEditorAsync(database, type, name)) is { } editor)
                editor.ShowError(error);
        }
    }

    // A disconnected database's documents cannot work any more.
    private void CloseDocumentsOf(ActiveConnection connection)
    {
        // A run on a connection that goes away is rolled back with it (a confirmed disconnect has stopped it already).
        if (_debugger.IsDebugging(connection))
            _ = _debugger.StopAsync();
        foreach (var document in Documents.Where(d => d is IDatabaseDocument { } open && open.Connection == connection).ToList())
        {
            if (document is DatabaseDocumentationViewModel documentation)
                documentation.Dispose();
            if (document is DatabaseDesignerViewModel designer)
                designer.Dispose();
            if (document is SecurityViewModel security)
                security.Dispose();
            if (document is IStoppableDocument stoppable)
                stoppable.Dispose();
            document.CloseRequested -= OnDocumentCloseRequested;
            Documents.Remove(document);
        }
    }

    private async void OnDocumentCloseRequested(object? sender, EventArgs e)
    {
        if (sender is DocumentViewModel document)
            await CloseDocumentAsync(document);
    }

    // Closes a tab, asking first about work it would lose (an open transaction is committed or rolled
    // back as the user says).
    public async Task CloseDocumentAsync(DocumentViewModel document)
    {
        if (document is SqlEditorViewModel { IsRunning: true } running)
        {
            if (!_dialogs.Confirm(Strings.SqlEditor_StopToCloseTitle,
                    string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_StopToClosePrompt, running.Name)))
                return;
            if (running.StopCommand.CanExecute(null))
                running.StopCommand.Execute(null);
            await running.WhenRunFinished;
        }

        if (document is SqlEditorViewModel { IsInTransaction: true } transactional)
        {
            var choice = _dialogs.Choose(Strings.SqlEditor_OpenTransactionTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_ClosePrompt, transactional.Name),
                new DialogChoice(Strings.SqlEditor_CommitChoice, DialogChoiceKind.Primary),
                new DialogChoice(Strings.SqlEditor_RollbackChoice));
            if (choice is not { } chosen || !await (chosen == 0 ? transactional.CommitAsync() : transactional.RollbackAsync()))
                return;
        }

        var needsDebugStop = document is IDebuggableDocument debuggable && _debugger.NeedsStopToClose(debuggable);
        if (needsDebugStop && !_debugger.ConfirmStopForClose((IDebuggableDocument)document))
            return;

        if (document is TableDataViewModel { HasChanges: true } table
            && !_dialogs.Confirm(Strings.TableData_DiscardTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.TableData_DiscardPrompt, table.Table, table.PendingChanges)))
            return;

        if (document is ObjectEditorViewModel { HasChanges: true } editor
            && !_dialogs.Confirm(Strings.Editor_DiscardTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.Editor_DiscardPrompt, editor.HeaderName)))
            return;

        if (document is SqlEditorViewModel { HasChanges: true } sql
            && !_dialogs.Confirm(Strings.SqlEditor_DiscardTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_DiscardPrompt, sql.Name)))
            return;

        if (needsDebugStop)
            await _debugger.StopAsync();

        if (document is TableDataCompareViewModel compare)
            await compare.StopAsync();
        if (document is DatabaseDocumentationViewModel documentation)
            await documentation.StopAsync();
        if (document is IStoppableDocument stoppable)
            await stoppable.StopAsync();
        if (document is MaintenanceViewModel { IsBusy: true } maintenance)
        {
            if (!_dialogs.Confirm(Strings.Maintenance_Title, Strings.Maintenance_CancelPrompt))
                return;
            await maintenance.StopAsync();
        }

        RecordClosedTab(document);
        document.CloseRequested -= OnDocumentCloseRequested;
        Documents.Remove(document);
        if (document is IDebuggableDocument closed)
            _debugger.Detach(closed);
        (document as IDisposable)?.Dispose();
        if (document is SqlEditorViewModel)
        {
            CloseIdleCheckers();
            UpdateWindowProgress();
        }
    }

    // ---- IDebugDocumentHost: the editors the debugger marks ----

    IDebuggableDocument? IDebugDocumentHost.ActiveDocument => ActiveDocument as IDebuggableDocument;

    IDebuggableDocument? IDebugDocumentHost.Find(ActiveConnection connection, string routineKey) =>
        Documents.OfType<IDebuggableDocument>().FirstOrDefault(d => d.Connection == connection && d.RoutineKey == routineKey);

    // The editor or source viewer of a routine, opened and shown when it is not open yet (a run that steps into a callee).
    async Task<IDebuggableDocument?> IDebugDocumentHost.ShowAsync(
        ActiveConnection connection, PsqlRoutineKind kind, string? package, string routineName)
    {
        var database = _explorer.Databases.FirstOrDefault(d => d.Active == connection);
        if (database is null)
            return null;
        if (!string.IsNullOrEmpty(package))
            return await ShowSourceAsync(database, DatabaseObjectType.Package, package, (kind, routineName));
        if (kind == PsqlRoutineKind.Function)
            return await ShowSourceAsync(database, DatabaseObjectType.Function, routineName);
        if (kind == PsqlRoutineKind.Trigger)
            return await ShowEditorAsync(database, DatabaseObjectType.Trigger, routineName) as IDebuggableDocument;
        return await ShowEditorAsync(database, DatabaseObjectType.Procedure, routineName) as IDebuggableDocument;
    }
}
