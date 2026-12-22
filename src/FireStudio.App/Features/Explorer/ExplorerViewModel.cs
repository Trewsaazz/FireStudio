using System.Collections.ObjectModel;
using System.Collections.Specialized;
using FireStudio.App.Connections;
using FireStudio.App.Features.SavedQueries;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Features.Explorer;

// Database explorer panel: saved and open databases (object trees come in Phase 1).
public sealed partial class ExplorerViewModel : ToolViewModel
{
    private readonly ConnectionManager _connections;
    private readonly SavedConnections _saved;
    private readonly ConnectionCoordinator _coordinator;
    private readonly ExplorerFavouritesStore _favourites;
    private readonly HashSet<ObjectFolderNode> _watchedFolders = [];
    private Func<IReadOnlyList<SavedQueryEntry>>? _savedQueriesProvider;

    public ExplorerViewModel(
        ConnectionManager connections,
        SavedConnections saved,
        ConnectionCoordinator coordinator,
        ExplorerFavouritesStore? favourites = null)
        : base("explorer", Strings.Explorer_Title, ToolLocation.Left)
    {
        _connections = connections;
        _saved = saved;
        _coordinator = coordinator;
        _favourites = favourites ?? new ExplorerFavouritesStore(null, NullLogger<ExplorerFavouritesStore>.Instance);
        _favourites.Changed += (_, key) => RefreshFavouritesForKey(key);

        foreach (var connection in _saved.Items)
            Databases.Add(new DatabaseNodeViewModel(connection, null));
        foreach (var active in _connections.Connections)
            OnConnected(active);

        _saved.Added += (_, connection) => OnSaved(connection);
        _saved.Removed += (_, connection) => OnUnsaved(connection);
        _saved.Updated += (_, connection) => OnSavedUpdated(connection);
        _connections.Added += (_, active) => OnConnected(active);
        _connections.Removed += (_, active) => OnDisconnected(active);
        Databases.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasDatabases));
            RebuildRootItems();
            if (!string.IsNullOrWhiteSpace(FilterText))
                ApplyFilter();
        };
        RebuildRootItems();
    }

    [ObservableProperty]
    public partial string FilterText { get; set; } = string.Empty;

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    public void ApplyFilter()
    {
        var needle = FilterText.Trim();
        var hasFilter = needle.Length > 0;

        foreach (var db in Databases)
        {
            var dbMatches = !hasFilter || db.Name.Contains(needle, StringComparison.OrdinalIgnoreCase);
            if (!db.IsConnected)
            {
                db.IsVisible = dbMatches;
                continue;
            }

            var anyFolderVisible = false;
            foreach (var favFolder in db.Children.OfType<FavouritesFolderNode>())
            {
                if (!hasFilter)
                {
                    favFolder.IsVisible = true;
                    foreach (var child in favFolder.Children)
                        child.IsVisible = true;
                    anyFolderVisible = true;
                    continue;
                }

                var folderMatches = favFolder.Title.Contains(needle, StringComparison.OrdinalIgnoreCase);
                var anyChildMatches = false;
                foreach (var child in favFolder.Children)
                {
                    var match = dbMatches || folderMatches || child switch
                    {
                        ObjectNode obj => obj.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                            || obj.Parent?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true,
                        FavouriteQueryNode q => q.Title.Contains(needle, StringComparison.OrdinalIgnoreCase),
                        _ => false,
                    };
                    child.IsVisible = match;
                    if (match)
                        anyChildMatches = true;
                }

                favFolder.IsVisible = dbMatches || folderMatches || anyChildMatches;
                if (anyChildMatches)
                    favFolder.IsExpanded = true;
                if (favFolder.IsVisible)
                    anyFolderVisible = true;
            }

            foreach (var folder in db.Children.OfType<ObjectFolderNode>())
            {
                if (!hasFilter)
                {
                    folder.IsVisible = true;
                    foreach (var child in folder.Children)
                        child.IsVisible = true;
                    anyFolderVisible = true;
                    continue;
                }

                var folderMatches = folder.Title.Contains(needle, StringComparison.OrdinalIgnoreCase);
                var anyChildMatches = false;
                foreach (var child in folder.Children)
                {
                    if (child is ObjectNode obj)
                    {
                        var match = dbMatches || folderMatches || obj.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                            || obj.Parent?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true;
                        obj.IsVisible = match;
                        if (match)
                            anyChildMatches = true;
                    }
                    else
                    {
                        child.IsVisible = folderMatches || dbMatches;
                    }
                }

                folder.IsVisible = dbMatches || folderMatches || anyChildMatches;
                if (anyChildMatches)
                    folder.IsExpanded = true;
                if (folder.IsVisible)
                    anyFolderVisible = true;
            }

            db.IsVisible = dbMatches || anyFolderVisible;
            if (hasFilter && anyFolderVisible)
                db.IsExpanded = true;
        }

        foreach (var rootFolder in RootItems.OfType<ConnectionFolderNode>())
        {
            var folderMatches = !hasFilter || rootFolder.Name.Contains(needle, StringComparison.OrdinalIgnoreCase);
            var anyDbVisible = rootFolder.Children.Any(d => d.IsVisible);
            rootFolder.IsVisible = folderMatches || anyDbVisible;
            if (hasFilter && anyDbVisible)
                rootFolder.IsExpanded = true;
        }
    }

    public ObservableCollection<DatabaseNodeViewModel> Databases { get; } = [];

    public ObservableCollection<ExplorerNode> RootItems { get; } = [];

    private void RebuildRootItems()
    {
        var expanded = RootItems.OfType<ConnectionFolderNode>()
            .ToDictionary(f => f.Name, f => f.IsExpanded, StringComparer.OrdinalIgnoreCase);

        RootItems.Clear();

        var grouped = Databases
            .Where(d => !string.IsNullOrWhiteSpace(d.Folder))
            .GroupBy(d => d.Folder!.Trim(), StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase);

        foreach (var group in grouped)
        {
            var folderNode = new ConnectionFolderNode(group.Key)
            {
                IsExpanded = !expanded.TryGetValue(group.Key, out var wasExpanded) || wasExpanded,
            };
            foreach (var db in group)
                folderNode.AddDatabase(db);
            RootItems.Add(folderNode);
        }

        foreach (var ungrouped in Databases.Where(d => string.IsNullOrWhiteSpace(d.Folder)))
            RootItems.Add(ungrouped);
    }

    // The node selected in the tree (set by the view).
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExtractMetadataCommand))]
    public partial ExplorerNode? SelectedNode { get; set; }

    // The database the selection belongs to; the target of Connect, Disconnect, ...
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(DisconnectCommand), nameof(RemoveCommand), nameof(ForgetPasswordCommand), nameof(ToggleProductionCommand), nameof(ToggleReadOnlyCommand), nameof(ShowPropertiesCommand), nameof(NewSqlEditorCommand), nameof(NewQueryBuilderCommand), nameof(ExtractMetadataCommand), nameof(SearchMetadataCommand))]
    [NotifyCanExecuteChangedFor(nameof(GenerateDatabaseDocumentationCommand), nameof(OpenDatabaseDesignerCommand), nameof(OpenSecurityCommand), nameof(OpenMaintenanceCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenActiveTransactionsCommand), nameof(OpenSqlMonitorCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenDatabaseStatisticsCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenIndexStatisticsCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenCodeAnalyzerCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenTraceCommand))]
    [NotifyCanExecuteChangedFor(nameof(PinSavedQueryCommand))]
    public partial DatabaseNodeViewModel? SelectedDatabase { get; set; }

    partial void OnSelectedNodeChanged(ExplorerNode? value)
    {
        if (value is not null)
            SelectedDatabase = value.Database;
        CompareTableDataCommand.NotifyCanExecuteChanged();
        CountRowsCommand.NotifyCanExecuteChanged();
    }

    public bool HasDatabases => Databases.Count > 0;

    // Raised when the user asks to see a table's or view's data; the shell opens a document.
    public event EventHandler<ObjectNode>? OpenDataRequested;

    public event EventHandler<(ObjectNode Node, SqlTemplateKind Kind)>? GenerateSqlRequested;

    [RelayCommand]
    private void GenerateSelect(ObjectNode? node)
    {
        if ((node ?? SelectedNode as ObjectNode) is { CanGenerateSelect: true, Database.IsConnected: true } target)
            GenerateSqlRequested?.Invoke(this, (target, SqlTemplateKind.Select));
    }

    [RelayCommand]
    private void GenerateInsert(ObjectNode? node)
    {
        if ((node ?? SelectedNode as ObjectNode) is { CanGenerateDml: true, Database.IsConnected: true } target)
            GenerateSqlRequested?.Invoke(this, (target, SqlTemplateKind.Insert));
    }

    [RelayCommand]
    private void GenerateUpdate(ObjectNode? node)
    {
        if ((node ?? SelectedNode as ObjectNode) is { CanGenerateDml: true, Database.IsConnected: true } target)
            GenerateSqlRequested?.Invoke(this, (target, SqlTemplateKind.Update));
    }

    [RelayCommand]
    private void GenerateDelete(ObjectNode? node)
    {
        if ((node ?? SelectedNode as ObjectNode) is { CanGenerateDml: true, Database.IsConnected: true } target)
            GenerateSqlRequested?.Invoke(this, (target, SqlTemplateKind.Delete));
    }

    [RelayCommand]
    private void GenerateExecute(ObjectNode? node)
    {
        if ((node ?? SelectedNode as ObjectNode) is { CanGenerateExecute: true, Database.IsConnected: true } target)
            GenerateSqlRequested?.Invoke(this, (target, SqlTemplateKind.ExecuteProcedure));
    }

    // Raised when the user asks to edit an object, or to create one in a folder; the shell opens
    // an editor.
    public event EventHandler<ObjectNode>? EditObjectRequested;

    // Raised when the user asks to view a function or package in the read-only PSQL source viewer.
    public event EventHandler<ObjectNode>? ViewSourceRequested;

    public event EventHandler<ObjectFolderNode>? NewObjectRequested;

    // Raised when the user asks to see what an object uses and what uses it.
    public event EventHandler<ObjectNode>? ShowDependenciesRequested;

    [RelayCommand]
    private void ShowDependencies(ObjectNode? node)
    {
        if ((node ?? SelectedNode as ObjectNode) is { Database.IsConnected: true } target)
            ShowDependenciesRequested?.Invoke(this, target);
    }

    public event EventHandler<ExplorerNode>? ExtractMetadataRequested;

    private bool CanExtractMetadata(ExplorerNode? node) =>
        (node ?? SelectedNode ?? SelectedDatabase) is { Database.Active: { } active } target &&
        target is DatabaseNodeViewModel or ObjectNode { CanExtractMetadata: true } && _connections.Connections.Contains(active);

    [RelayCommand(CanExecute = nameof(CanExtractMetadata))]
    private void ExtractMetadata(ExplorerNode? node)
    {
        var target = node ?? SelectedNode ?? SelectedDatabase;
        if (target is not null && CanExtractMetadata(target))
            ExtractMetadataRequested?.Invoke(this, target);
    }

    public event EventHandler<DatabaseNodeViewModel>? SearchMetadataRequested;

    private bool CanSearchMetadata(DatabaseNodeViewModel? node) => Target(node)?.Active is { } active && _connections.Connections.Contains(active);

    [RelayCommand(CanExecute = nameof(CanSearchMetadata))]
    private void SearchMetadata(DatabaseNodeViewModel? node)
    {
        if (Target(node) is { } target && CanSearchMetadata(target))
            SearchMetadataRequested?.Invoke(this, target);
    }

    internal async Task<bool> RevealObjectAsync(DatabaseNodeViewModel database, ActiveConnection active,
        DatabaseObjectType type, string name, CancellationToken token)
    {
        if (token.IsCancellationRequested || !ReferenceEquals(database.Active, active) || !_connections.Connections.Contains(active))
            return false;
        var folder = database.Children.OfType<ObjectFolderNode>().FirstOrDefault(candidate => candidate.Type == type);
        if (folder is null)
            return false;

        if (folder.LoadCommand.IsRunning && folder.LoadCommand.ExecutionTask is { } loading)
            await loading;
        else
            await folder.LoadCommand.ExecuteAsync(null);

        if (token.IsCancellationRequested || !ReferenceEquals(database.Active, active) || !_connections.Connections.Contains(active) ||
            folder.Children.OfType<ObjectNode>().FirstOrDefault(item => item.Name == name) is not { } target)
            return false;

        Show();
        database.IsExpanded = true;
        folder.IsExpanded = true;
        if (SelectedNode is { } previous && !ReferenceEquals(previous, target))
            previous.IsSelected = false;
        target.IsSelected = true;
        SelectedNode = target;
        return true;
    }

    // Raised when the user asks to drop an object; the shell confirms and drops it.
    public event EventHandler<ObjectNode>? DropObjectRequested;

    [RelayCommand]
    private void DropObject(ObjectNode? node)
    {
        if ((node ?? SelectedNode as ObjectNode) is { CanEdit: true, Database.IsConnected: true } target)
            DropObjectRequested?.Invoke(this, target);
    }

    [RelayCommand]
    private void EditObject(ObjectNode? node)
    {
        if ((node ?? SelectedNode as ObjectNode) is { CanEdit: true, Database.IsConnected: true } target)
            EditObjectRequested?.Invoke(this, target);
    }

    [RelayCommand]
    private void ViewSource(ObjectNode? node)
    {
        if ((node ?? SelectedNode as ObjectNode) is { CanViewSource: true, Database.IsConnected: true } target)
            ViewSourceRequested?.Invoke(this, target);
    }

    [RelayCommand]
    private void NewObject(ObjectFolderNode? folder)
    {
        if ((folder ?? SelectedNode as ObjectFolderNode) is { CanCreate: true, Database.IsConnected: true } target)
            NewObjectRequested?.Invoke(this, target);
    }

    // Reloads a connected database's folder of one type, if it has been opened: after an editor
    // created or changed an object there. With no type, every folder that has been opened: after
    // DDL from a SQL tab.
    public async Task ReloadFolderAsync(ActiveConnection connection, DatabaseObjectType? type)
    {
        var db = Databases.FirstOrDefault(d => d.Active == connection);
        var folders = db?.Children
            .OfType<ObjectFolderNode>().Where(f => f.IsLoaded && (type is null || f.Type == type)).ToList() ?? [];
        await Task.WhenAll(folders.Select(f => f.LoadAsync()));
        if (db is not null)
            RefreshFavourites(db);
    }

    // ---- Favourites ----

    public void SetSavedQueriesProvider(Func<IReadOnlyList<SavedQueryEntry>> provider)
    {
        _savedQueriesProvider = provider;
        RefreshAllFavourites();
    }

    public event EventHandler<DatabaseNodeViewModel>? PinSavedQueryRequested;
    public event EventHandler<FavouriteQueryNode>? OpenFavouriteQueryRequested;
    public event EventHandler<FavouriteQueryNode>? RunFavouriteQueryRequested;

    public IReadOnlyList<ExplorerFavouriteItem> GetFavourites(DatabaseNodeViewModel database) =>
        _favourites.Get(ExplorerFavouritesStore.KeyFor(database));

    public bool PinSavedQuery(DatabaseNodeViewModel database, string queryKey)
    {
        var key = ExplorerFavouritesStore.KeyFor(database);
        return !string.IsNullOrEmpty(key) && _favourites.PinQuery(key, queryKey);
    }

    [RelayCommand]
    private void ToggleFavouriteObject(ObjectNode? node)
    {
        if ((node ?? SelectedNode as ObjectNode) is not { Database.IsConnected: true } target)
            return;

        var key = ExplorerFavouritesStore.KeyFor(target.Database);
        if (string.IsNullOrEmpty(key))
            return;

        if (_favourites.IsObjectPinned(key, target.Type, target.Name))
            _favourites.UnpinObject(key, target.Type, target.Name);
        else
            _favourites.PinObject(key, target.Type, target.Name);
    }

    private bool CanPinSavedQuery(object? parameter) =>
        ((parameter as FavouritesFolderNode)?.Database ?? Target(parameter as DatabaseNodeViewModel)) is { IsConnected: true };

    [RelayCommand(CanExecute = nameof(CanPinSavedQuery))]
    private void PinSavedQuery(object? parameter)
    {
        var target = (parameter as FavouritesFolderNode)?.Database ?? Target(parameter as DatabaseNodeViewModel);
        if (target is { IsConnected: true })
            PinSavedQueryRequested?.Invoke(this, target);
    }

    [RelayCommand]
    private void OpenFavouriteQuery(FavouriteQueryNode? node)
    {
        if ((node ?? SelectedNode as FavouriteQueryNode) is { Database.IsConnected: true } target)
            OpenFavouriteQueryRequested?.Invoke(this, target);
    }

    [RelayCommand]
    private void RunFavouriteQuery(FavouriteQueryNode? node)
    {
        if ((node ?? SelectedNode as FavouriteQueryNode) is { Database.IsConnected: true } target)
            RunFavouriteQueryRequested?.Invoke(this, target);
    }

    [RelayCommand]
    private void UnpinFavouriteQuery(FavouriteQueryNode? node)
    {
        if ((node ?? SelectedNode as FavouriteQueryNode) is not { Database.IsConnected: true } target)
            return;

        var key = ExplorerFavouritesStore.KeyFor(target.Database);
        if (!string.IsNullOrEmpty(key))
            _favourites.UnpinQuery(key, target.QueryKey);
    }

    public void RefreshAllFavourites()
    {
        foreach (var db in Databases)
            RefreshFavourites(db);
    }

    private void RefreshFavouritesForKey(string key)
    {
        foreach (var db in Databases)
        {
            if (string.Equals(ExplorerFavouritesStore.KeyFor(db), key, StringComparison.Ordinal))
                RefreshFavourites(db);
        }
    }

    private void WatchFolderChildren(DatabaseNodeViewModel db)
    {
        foreach (var folder in db.Children.OfType<ObjectFolderNode>())
        {
            if (_watchedFolders.Add(folder))
                folder.Children.CollectionChanged += (_, args) => OnObjectFolderChildrenChanged(db, folder, args);
        }
    }

    private void OnObjectFolderChildrenChanged(DatabaseNodeViewModel db, ObjectFolderNode folder, NotifyCollectionChangedEventArgs e)
    {
        var key = ExplorerFavouritesStore.KeyFor(db);
        if (string.IsNullOrEmpty(key))
            return;

        foreach (var obj in folder.Children.OfType<ObjectNode>())
            obj.IsPinnedFavourite = _favourites.IsObjectPinned(key, obj.Type, obj.Name);

        if (folder.Children.OfType<ObjectNode>().Any(o => o.IsPinnedFavourite))
            RefreshFavourites(db);
    }

    private void RefreshFavourites(DatabaseNodeViewModel db)
    {
        if (!db.IsConnected)
            return;

        var key = ExplorerFavouritesStore.KeyFor(db);
        foreach (var folder in db.Children.OfType<ObjectFolderNode>())
        {
            foreach (var obj in folder.Children.OfType<ObjectNode>())
                obj.IsPinnedFavourite = !string.IsNullOrEmpty(key) && _favourites.IsObjectPinned(key, obj.Type, obj.Name);
        }

        var items = _favourites.Get(key);
        var built = new List<ExplorerNode>();
        var queries = items.Any(i => i.Kind == FavouriteKind.SavedQuery)
            ? (_savedQueriesProvider?.Invoke() ?? []).ToDictionary(q => q.QueryKey, StringComparer.Ordinal)
            : null;

        foreach (var item in items)
        {
            if (item.Kind == FavouriteKind.Object)
            {
                var existing = db.Children.OfType<ObjectFolderNode>()
                    .FirstOrDefault(f => f.Type == item.ObjectType)
                    ?.Children.OfType<ObjectNode>()
                    .FirstOrDefault(o => string.Equals(o.Name, item.Name, StringComparison.Ordinal));
                var info = existing?.Info ?? new DatabaseObjectInfo { Type = item.ObjectType, Name = item.Name };
                built.Add(new ObjectNode(db, info) { IsPinnedFavourite = true });
            }
            else if (item.Kind == FavouriteKind.SavedQuery && queries is not null && queries.TryGetValue(item.QueryKey, out var entry))
            {
                built.Add(new FavouriteQueryNode(db, entry));
            }
        }

        var favFolder = db.Children.OfType<FavouritesFolderNode>().FirstOrDefault();
        if (built.Count == 0)
        {
            if (favFolder is not null)
                db.Children.Remove(favFolder);
            return;
        }

        if (favFolder is null)
        {
            favFolder = new FavouritesFolderNode(db);
            db.Children.Insert(0, favFolder);
        }

        favFolder.Children.Clear();
        foreach (var child in built)
            favFolder.Children.Add(child);

        if (!string.IsNullOrWhiteSpace(FilterText))
            ApplyFilter();
    }

    [RelayCommand]
    private void OpenData(ObjectNode? node)
    {
        if ((node ?? SelectedNode as ObjectNode) is { HasData: true, Database.IsConnected: true } target)
            OpenDataRequested?.Invoke(this, target);
    }

    // Commands act on the node passed in (context menu, double-click) or else the selected one.
    private DatabaseNodeViewModel? Target(DatabaseNodeViewModel? node) => node ?? SelectedDatabase;

    [ObservableProperty]
    public partial bool IsConnecting { get; private set; }

    private bool CanConnect(DatabaseNodeViewModel? node) =>
        Target(node) is { IsSaved: true, IsConnected: false, IsConnecting: false };

    [RelayCommand(CanExecute = nameof(CanConnect), AllowConcurrentExecutions = true)]
    private async Task ConnectAsync(DatabaseNodeViewModel? node)
    {
        if (Target(node) is not { Saved: { } saved } target)
            return;

        target.IsConnecting = true;
        IsConnecting = true;
        RefreshCommands();
        try
        {
            await _coordinator.ConnectAsync(saved);
        }
        finally
        {
            target.IsConnecting = false;
            IsConnecting = Databases.Any(d => d.IsConnecting);
            RefreshCommands();
        }
    }

    private bool CanDisconnect(DatabaseNodeViewModel? node) => Target(node) is { IsConnected: true };

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private async Task DisconnectAsync(DatabaseNodeViewModel? node)
    {
        if (Target(node)?.Active is not { } active)
            return;
        if (_connections.ConfirmDisconnect is { } confirm && !await confirm(active))
            return;
        _connections.Disconnect(active);
    }

    // Raised when the user asks for a connected database's properties; the shell opens a document.
    public event EventHandler<DatabaseNodeViewModel>? ShowPropertiesRequested;

    private bool CanShowProperties(DatabaseNodeViewModel? node) => Target(node) is { IsConnected: true };

    [RelayCommand(CanExecute = nameof(CanShowProperties))]
    private void ShowProperties(DatabaseNodeViewModel? node)
    {
        if (Target(node) is { IsConnected: true } target)
            ShowPropertiesRequested?.Invoke(this, target);
    }

    // Raised when the user asks to compare a database's schema with another open database.
    public event EventHandler<DatabaseNodeViewModel>? CompareSchemasRequested;

    [RelayCommand(CanExecute = nameof(CanShowProperties))]
    private void CompareSchemas(DatabaseNodeViewModel? node)
    {
        if (Target(node) is { IsConnected: true } target)
            CompareSchemasRequested?.Invoke(this, target);
    }

    public event EventHandler<DatabaseNodeViewModel>? GenerateDatabaseDocumentationRequested;

    public event EventHandler<DatabaseNodeViewModel>? OpenDatabaseDesignerRequested;

    public event EventHandler<DatabaseNodeViewModel>? OpenSecurityRequested;
    public event EventHandler<DatabaseNodeViewModel>? OpenMaintenanceRequested;
    public event EventHandler<DatabaseNodeViewModel>? OpenActiveTransactionsRequested;

    [RelayCommand(CanExecute = nameof(CanShowProperties))]
    private void OpenActiveTransactions(DatabaseNodeViewModel? node)
    {
        if (Target(node) is { IsConnected: true } target)
            OpenActiveTransactionsRequested?.Invoke(this, target);
    }

    public event EventHandler<DatabaseNodeViewModel>? OpenDatabaseStatisticsRequested;

    [RelayCommand(CanExecute = nameof(CanShowProperties))]
    private void OpenDatabaseStatistics(DatabaseNodeViewModel? node)
    {
        if (Target(node) is { IsConnected: true } target)
            OpenDatabaseStatisticsRequested?.Invoke(this, target);
    }

    public event EventHandler<DatabaseNodeViewModel>? OpenIndexStatisticsRequested;

    [RelayCommand(CanExecute = nameof(CanShowProperties))]
    private void OpenIndexStatistics(DatabaseNodeViewModel? node)
    {
        if (Target(node) is { IsConnected: true } target)
            OpenIndexStatisticsRequested?.Invoke(this, target);
    }

    public event EventHandler<DatabaseNodeViewModel>? OpenCodeAnalyzerRequested;

    [RelayCommand(CanExecute = nameof(CanShowProperties))]
    private void OpenCodeAnalyzer(DatabaseNodeViewModel? node)
    {
        if (Target(node) is { IsConnected: true } target)
            OpenCodeAnalyzerRequested?.Invoke(this, target);
    }

    public event EventHandler<DatabaseNodeViewModel>? OpenTraceRequested;

    [RelayCommand(CanExecute = nameof(CanShowProperties))]
    private void OpenTrace(DatabaseNodeViewModel? node)
    {
        if (Target(node) is { IsConnected: true } target)
            OpenTraceRequested?.Invoke(this, target);
    }

    public event EventHandler<DatabaseNodeViewModel>? OpenSqlMonitorRequested;

    [RelayCommand(CanExecute = nameof(CanShowProperties))]
    private void OpenSqlMonitor(DatabaseNodeViewModel? node)
    {
        if (Target(node) is { IsConnected: true } target)
            OpenSqlMonitorRequested?.Invoke(this, target);
    }

    private bool CanOpenMaintenance(DatabaseNodeViewModel? node) =>
        Target(node) is { } database && (database.IsSaved || database.IsConnected);

    [RelayCommand(CanExecute = nameof(CanOpenMaintenance))]
    private void OpenMaintenance(DatabaseNodeViewModel? node)
    {
        if (Target(node) is { } target && CanOpenMaintenance(target))
            OpenMaintenanceRequested?.Invoke(this, target);
    }

    [RelayCommand(CanExecute = nameof(CanShowProperties))]
    private void OpenSecurity(DatabaseNodeViewModel? node)
    {
        if (Target(node) is { IsConnected: true } target)
            OpenSecurityRequested?.Invoke(this, target);
    }

    [RelayCommand(CanExecute = nameof(CanShowProperties))]
    private void OpenDatabaseDesigner(DatabaseNodeViewModel? node)
    {
        if (Target(node) is { IsConnected: true } target)
            OpenDatabaseDesignerRequested?.Invoke(this, target);
    }

    [RelayCommand(CanExecute = nameof(CanShowProperties))]
    private void GenerateDatabaseDocumentation(DatabaseNodeViewModel? node)
    {
        if (Target(node) is { IsConnected: true } target)
            GenerateDatabaseDocumentationRequested?.Invoke(this, target);
    }

    public event EventHandler<ObjectNode>? CompareTableDataRequested;

    public event Func<ObjectNode, Task>? CountRowsRequested;

    private bool CanCountRows(ObjectNode? node) =>
        (node ?? SelectedNode as ObjectNode) is { Type: DatabaseObjectType.Table, Database.IsConnected: true };

    [RelayCommand(CanExecute = nameof(CanCountRows))]
    private Task CountRowsAsync(ObjectNode? node) =>
        (node ?? SelectedNode as ObjectNode) is { } table && CanCountRows(table) && CountRowsRequested is { } count
            ? count(table) : Task.CompletedTask;

    private bool CanCompareTableData(ObjectNode? node) =>
        (node ?? SelectedNode as ObjectNode) is { CanCompareData: true, Database.IsConnected: true };

    [RelayCommand(CanExecute = nameof(CanCompareTableData))]
    private void CompareTableData(ObjectNode? node)
    {
        if ((node ?? SelectedNode as ObjectNode) is { CanCompareData: true, Database.IsConnected: true } table)
            CompareTableDataRequested?.Invoke(this, table);
    }

    // A SQL editor tab on a connected database (the selected one, from the File menu and Ctrl+N).
    public event EventHandler<DatabaseNodeViewModel>? NewSqlEditorRequested;

    private bool CanNewSqlEditor(DatabaseNodeViewModel? node) => Target(node) is { IsConnected: true };

    [RelayCommand(CanExecute = nameof(CanNewSqlEditor))]
    private void NewSqlEditor(DatabaseNodeViewModel? node)
    {
        if (Target(node) is { IsConnected: true } target)
            NewSqlEditorRequested?.Invoke(this, target);
    }

    // A query builder tab on a connected database (the selected one, from the File menu and Ctrl+Shift+N).
    public event EventHandler<DatabaseNodeViewModel>? NewQueryBuilderRequested;

    [RelayCommand(CanExecute = nameof(CanNewSqlEditor))]
    private void NewQueryBuilder(DatabaseNodeViewModel? node)
    {
        if (Target(node) is { IsConnected: true } target)
            NewQueryBuilderRequested?.Invoke(this, target);
    }

    // A query builder tab with a table or view on it.
    public event EventHandler<ObjectNode>? OpenInQueryBuilderRequested;

    [RelayCommand]
    private void OpenInQueryBuilder(ObjectNode? node)
    {
        if ((node ?? SelectedNode as ObjectNode) is { HasData: true, Database.IsConnected: true } target)
            OpenInQueryBuilderRequested?.Invoke(this, target);
    }

    private bool CanForgetPassword(DatabaseNodeViewModel? node) => Target(node) is { HasSavedPassword: true };

    [RelayCommand(CanExecute = nameof(CanForgetPassword))]
    private void ForgetPassword(DatabaseNodeViewModel? node)
    {
        if (Target(node)?.Saved is { } saved)
            _coordinator.ForgetPassword(saved);
    }

    private bool CanToggleProduction(DatabaseNodeViewModel? node) => Target(node) is { IsSaved: true };

    // Marks a saved database as production, or no longer: the SQL editor asks before committing to one.
    [RelayCommand(CanExecute = nameof(CanToggleProduction))]
    private void ToggleProduction(DatabaseNodeViewModel? node)
    {
        if (Target(node)?.Saved is { } saved)
            _coordinator.SetProduction(saved, !saved.IsProduction);
    }

    private bool CanToggleReadOnly(DatabaseNodeViewModel? node) =>
        Target(node) is { IsSaved: true, IsConnected: false, IsConnecting: false };

    [RelayCommand(CanExecute = nameof(CanToggleReadOnly))]
    private void ToggleReadOnly(DatabaseNodeViewModel? node)
    {
        if (Target(node)?.Saved is { } saved)
            _coordinator.SetReadOnly(saved, !saved.IsReadOnly);
    }

    private bool CanRemove(DatabaseNodeViewModel? node) => Target(node) is { IsSaved: true };

    // Forgets a saved connection. An open connection to it stays open until disconnected.
    [RelayCommand(CanExecute = nameof(CanRemove))]
    private void Remove(DatabaseNodeViewModel? node)
    {
        if (Target(node)?.Saved is { } saved)
            _saved.Remove(saved);
    }

    private void OnSaved(SavedConnection connection)
    {
        // Normally saved before it connects, but attach to an open connection just in case.
        var active = _connections.FindBySavedConnection(connection.Id);
        var node = active is null ? null : Databases.FirstOrDefault(n => n.Active == active);
        if (node is not null)
            node.Saved = connection;
        else
            Databases.Add(node = new DatabaseNodeViewModel(connection, active));

        if (node.IsConnected)
            RefreshFavourites(node);
        RefreshCommands();
    }

    private void OnSavedUpdated(SavedConnection connection)
    {
        if (Databases.FirstOrDefault(n => n.Saved?.Id == connection.Id) is { } node)
        {
            var folderChanged = !string.Equals(node.Folder, connection.Folder, StringComparison.OrdinalIgnoreCase);
            node.Saved = connection;
            if (folderChanged)
                RebuildRootItems();
        }

        RefreshCommands();
    }

    private void OnUnsaved(SavedConnection connection)
    {
        var node = Databases.FirstOrDefault(n => n.Saved?.Id == connection.Id);
        if (node is null)
            return;

        if (node.IsConnected)
            node.Saved = null;
        else
            RemoveNode(node);

        RefreshCommands();
    }

    private void OnConnected(ActiveConnection active)
    {
        var node = active.SavedConnectionId is { } id ? Databases.FirstOrDefault(n => n.Saved?.Id == id) : null;
        if (node is not null)
            node.Active = active;
        else
            Databases.Add(node = new DatabaseNodeViewModel(null, active));

        WatchFolderChildren(node);
        RefreshFavourites(node);
        SelectedDatabase = node;
        RefreshCommands();
    }

    private void OnDisconnected(ActiveConnection active)
    {
        var node = Databases.FirstOrDefault(n => n.Active == active);
        if (node is null)
            return;

        if (node.IsSaved)
            node.Active = null;
        else
            RemoveNode(node);

        RefreshCommands();
    }

    private void RemoveNode(DatabaseNodeViewModel node)
    {
        Databases.Remove(node);
        if (SelectedDatabase == node)
            SelectedDatabase = Databases.LastOrDefault();
    }

    private void SetColorTag(DatabaseNodeViewModel? node, string? color)
    {
        if (Target(node)?.Saved is { } saved)
            _coordinator.SetColorTag(saved, color);
    }

    [RelayCommand]
    private void SetColorDefault(DatabaseNodeViewModel? node) => SetColorTag(node, null);

    [RelayCommand]
    private void SetColorRed(DatabaseNodeViewModel? node) => SetColorTag(node, "Red");

    [RelayCommand]
    private void SetColorAmber(DatabaseNodeViewModel? node) => SetColorTag(node, "Amber");

    [RelayCommand]
    private void SetColorGreen(DatabaseNodeViewModel? node) => SetColorTag(node, "Green");

    [RelayCommand]
    private void SetColorBlue(DatabaseNodeViewModel? node) => SetColorTag(node, "Blue");

    [RelayCommand]
    private void SetColorPurple(DatabaseNodeViewModel? node) => SetColorTag(node, "Purple");

    private void RefreshCommands()
    {
        ConnectCommand.NotifyCanExecuteChanged();
        DisconnectCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
        ForgetPasswordCommand.NotifyCanExecuteChanged();
        ToggleReadOnlyCommand.NotifyCanExecuteChanged();
        ShowPropertiesCommand.NotifyCanExecuteChanged();
        NewSqlEditorCommand.NotifyCanExecuteChanged();
        NewQueryBuilderCommand.NotifyCanExecuteChanged();
        ExtractMetadataCommand.NotifyCanExecuteChanged();
        SearchMetadataCommand.NotifyCanExecuteChanged();
        CompareSchemasCommand.NotifyCanExecuteChanged();
        GenerateDatabaseDocumentationCommand.NotifyCanExecuteChanged();
        OpenDatabaseDesignerCommand.NotifyCanExecuteChanged();
        OpenSecurityCommand.NotifyCanExecuteChanged();
        OpenMaintenanceCommand.NotifyCanExecuteChanged();
        OpenActiveTransactionsCommand.NotifyCanExecuteChanged();
        OpenSqlMonitorCommand.NotifyCanExecuteChanged();
        OpenTraceCommand.NotifyCanExecuteChanged();
        OpenCodeAnalyzerCommand.NotifyCanExecuteChanged();
        OpenIndexStatisticsCommand.NotifyCanExecuteChanged();
        OpenDatabaseStatisticsCommand.NotifyCanExecuteChanged();
        CompareTableDataCommand.NotifyCanExecuteChanged();
        PinSavedQueryCommand.NotifyCanExecuteChanged();
    }
}
