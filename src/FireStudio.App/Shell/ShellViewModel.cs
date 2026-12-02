using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.DatabaseProperties;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.Output;
using FireStudio.App.Features.TableData;
using FireStudio.App.Features.Welcome;
using FireStudio.App.Resources;
using FireStudio.Bridge;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Shell;

public sealed partial class ShellViewModel : ObservableObject
{
    private readonly WelcomeViewModel _welcome;
    private readonly ConnectionCoordinator _coordinator;
    private readonly ExplorerViewModel _explorer;
    private readonly IDialogService _dialogs;

    public ShellViewModel(
        CommandRegistry commands,
        ConnectionCoordinator coordinator,
        ConnectionManager connections,
        RecentConnections recent,
        ExplorerViewModel explorer,
        OutputViewModel output,
        DependenciesViewModel dependencies,
        IDialogService dialogs,
        ILogger<ShellViewModel> logger)
    {
        Commands = commands;
        _coordinator = coordinator;
        _explorer = explorer;
        _dialogs = dialogs;
        Recent = recent;

        explorer.OpenDataRequested += (_, node) => OpenTableData(node);
        explorer.EditObjectRequested += (_, node) => OpenEditor(node.Database, node.Type, node.Name);
        explorer.NewObjectRequested += (_, folder) => OpenEditor(folder.Database, folder.Type, name: null);
        explorer.DropObjectRequested += (_, node) => _ = DropObjectAsync(node.Database, node.Type, node.Name);
        explorer.ShowDependenciesRequested += (_, node) => ShowDependencies(dependencies, node);
        explorer.ShowPropertiesRequested += (_, database) => OpenProperties(database);
        explorer.PropertyChanged += (_, e) =>
        {
            // The panel follows the object selected in the explorer.
            if (e.PropertyName == nameof(ExplorerViewModel.SelectedNode) && SubjectOf(explorer.SelectedNode as ObjectNode) is { } subject)
                _ = dependencies.FollowAsync(subject);
        };
        connections.Removed += (_, connection) => CloseDocumentsOf(connection);
        connections.Added += (_, _) => OnPropertyChanged(nameof(ActiveConnectionName));
        connections.Removed += (_, _) => OnPropertyChanged(nameof(ActiveConnectionName));
        CoreVersion = CoreInfo.Version;

        Tools = [explorer, output, dependencies];

        RegisterCommands(explorer, output, dependencies);

        _welcome = new WelcomeViewModel(CoreVersion, recent, OpenRecentCommand, Commands["file.connect"]);
        OpenDocument(_welcome);

        logger.LogInformation("FireStudio started (core v{CoreVersion})", CoreVersion);
    }

    public CommandRegistry Commands { get; }

    // Recently used databases, newest first (File > Recent Connections and the welcome page).
    public RecentConnections Recent { get; }

    public string CoreVersion { get; }

    public ObservableCollection<ToolViewModel> Tools { get; }

    public ObservableCollection<DocumentViewModel> Documents { get; } = [];

    [ObservableProperty]
    public partial DocumentViewModel? ActiveDocument { get; set; }

    // The database shown in the title bar: the active document's, or the only open one when the
    // active document has none (the welcome page). Null when it would be ambiguous or none is open.
    public string? ActiveConnectionName
    {
        get
        {
            var connected = _explorer.Databases.Where(database => database.IsConnected).ToList();
            if (ActiveDocument is TableDataViewModel table)
                return connected.FirstOrDefault(database => database.Active == table.Connection)?.Name;

            return connected.Count == 1 ? connected[0].Name : null;
        }
    }

    partial void OnActiveDocumentChanged(DocumentViewModel? value) => OnPropertyChanged(nameof(ActiveConnectionName));

    public void OpenDocument(DocumentViewModel document)
    {
        if (!Documents.Contains(document))
        {
            document.CloseRequested += OnDocumentCloseRequested;
            Documents.Add(document);
        }

        ActiveDocument = document;
    }

    private void RegisterCommands(ExplorerViewModel explorer, OutputViewModel output, DependenciesViewModel dependencies)
    {
        Commands.Register("file.connect", Strings.Command_FileConnect,
            new RelayCommand(() => Connect(explorer)),
            new KeyGesture(Key.O, ModifierKeys.Control | ModifierKeys.Shift));

        Commands.Register("database.disconnect", Strings.Command_Disconnect,
            explorer.DisconnectCommand);

        Commands.Register("database.properties", Strings.Command_DatabaseProperties,
            explorer.ShowPropertiesCommand,
            new KeyGesture(Key.Enter, ModifierKeys.Alt));

        Commands.Register("file.exit", Strings.Command_FileExit,
            new RelayCommand(() => Application.Current.Shutdown()));

        Commands.Register("view.explorer", Strings.Command_ViewExplorer,
            new RelayCommand(explorer.Show),
            new KeyGesture(Key.L, ModifierKeys.Control | ModifierKeys.Alt));

        Commands.Register("view.output", Strings.Command_ViewOutput,
            new RelayCommand(output.Show),
            new KeyGesture(Key.O, ModifierKeys.Control | ModifierKeys.Alt));

        Commands.Register("view.dependencies", Strings.Command_ViewDependencies,
            new RelayCommand(dependencies.Show),
            new KeyGesture(Key.D, ModifierKeys.Control | ModifierKeys.Alt));

        Commands.Register("view.welcome", Strings.Command_ViewWelcome,
            new RelayCommand(() => OpenDocument(_welcome)));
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

    private void Connect(ExplorerViewModel explorer)
    {
        if (_coordinator.ConnectNew() is not null)
            explorer.Show();
    }

    [RelayCommand]
    private async Task OpenRecentAsync(RecentConnection recent)
    {
        if (await _coordinator.ConnectRecentAsync(recent) is not null)
            _explorer.Show();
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

        var document = new TableDataViewModel(connection, node.Database.Name, node.Name, _dialogs);
        OpenDocument(document);
        _ = document.LoadAsync();
    }

    // Edits an object, reusing its editor if already open, or creates one (name null). After an
    // Apply the explorer reloads the object's folder, so new and renamed objects show up.
    private void OpenEditor(DatabaseNodeViewModel database, DatabaseObjectType type, string? name) =>
        _ = ShowEditorAsync(database, type, name);

    // Shows the editor and returns it once it has loaded; null when there is none for the type.
    private async Task<ObjectEditorViewModel?> ShowEditorAsync(DatabaseNodeViewModel database, DatabaseObjectType type, string? name)
    {
        if (database.Active is not { } connection || !ObjectEditors.Supports(type))
            return null;

        if (name is not null
            && Documents.FirstOrDefault(d => d.ContentId == ObjectEditorViewModel.ContentIdFor(connection, type, name)) is ObjectEditorViewModel existing)
        {
            ActiveDocument = existing;
            return existing;
        }

        var editor = ObjectEditors.Create(connection, database.Name, type, name);
        editor.Applied += (_, _) => _ = _explorer.ReloadFolderAsync(connection, type);
        editor.DropRequested += (_, _) => _ = DropObjectAsync(database, type, editor.Name!, editor);
        OpenDocument(editor);
        await editor.LoadAsync();
        return editor;
    }

    // Drops an object after asking, from its editor or the explorer. Once dropped, its editor and
    // data tabs close and its folder reloads. When Firebird refuses, the reason shows in the
    // object's editor, opened if needed, next to what it is about.
    private async Task DropObjectAsync(DatabaseNodeViewModel database, DatabaseObjectType type, string name, ObjectEditorViewModel? from = null)
    {
        if (database.Active is not { } connection
            || !_dialogs.Confirm(Strings.Drop_Title, ObjectEditors.DropPrompt(type, name)))
            return;

        try
        {
            await ObjectEditors.DropAsync(connection, type, name);
        }
        catch (CoreException ex)
        {
            if ((from ?? await ShowEditorAsync(database, type, name)) is { } editor)
                editor.ShowError(ex.Message);
            return;
        }

        var gone = new[] { ObjectEditorViewModel.ContentIdFor(connection, type, name), TableDataViewModel.ContentIdFor(connection, name) };
        foreach (var document in Documents.Where(d => d is IDatabaseDocument && gone.Contains(d.ContentId)).ToList())
        {
            document.CloseRequested -= OnDocumentCloseRequested;
            Documents.Remove(document);
        }
        await _explorer.ReloadFolderAsync(connection, type);
    }

    // A disconnected database's documents cannot work any more.
    private void CloseDocumentsOf(ActiveConnection connection)
    {
        foreach (var document in Documents.Where(d => d is IDatabaseDocument { } open && open.Connection == connection).ToList())
        {
            document.CloseRequested -= OnDocumentCloseRequested;
            Documents.Remove(document);
        }
    }

    private void OnDocumentCloseRequested(object? sender, EventArgs e)
    {
        if (sender is not DocumentViewModel document)
            return;

        if (document is TableDataViewModel { HasChanges: true } table
            && !_dialogs.Confirm(Strings.TableData_DiscardTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.TableData_DiscardPrompt, table.Table, table.PendingChanges)))
            return;

        if (document is ObjectEditorViewModel { HasChanges: true } editor
            && !_dialogs.Confirm(Strings.Editor_DiscardTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.Editor_DiscardPrompt, editor.HeaderName)))
            return;

        document.CloseRequested -= OnDocumentCloseRequested;
        Documents.Remove(document);
    }
}
