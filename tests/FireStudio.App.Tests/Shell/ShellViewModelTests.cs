using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.DatabaseProperties;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.History;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.Output;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.QueryBuilder;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Features.TableData;
using FireStudio.App.Features.Maintenance;
using FireStudio.App.Features.Monitoring;
using FireStudio.App.Features.Welcome;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Shell;

// These tests also exercise the real C++/CLI bridge and native core (ShellViewModel reads CoreInfo.Version).
public sealed class ShellViewModelTests : IDisposable
{
    private readonly CommandRegistry _commands = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);
    private readonly TempSavedConnections _temp = new();
    private readonly ExplorerViewModel _explorer;
    private readonly OutputViewModel _output = new();
    private readonly CapturingLoggerProvider _logs = new();
    private readonly ILoggerFactory _loggerFactory;
    private readonly DependenciesViewModel _dependencies;
    private readonly ConnectionCoordinator _coordinator;
    private readonly ShellViewModel _shell;

    // A shell as the app starts one (it restores the SQL tabs of the last session). A restarted
    // shell gets its own command registry, as a new process would.
    private ShellViewModel NewShell(CommandRegistry? commands = null, bool restoreSession = false)
    {
        var shell = new ShellViewModel(commands ?? _commands, _coordinator, _connections, _temp.CreateRecent(_connections), _explorer, _output, _dependencies,
            new DebuggerViewModel(new DebuggerService(), _dialogs, new BreakpointStore(null), _temp.Settings), _dialogs,
            _temp.History, _temp.Session, _temp.Builders, _temp.Settings, _temp.Saved, _temp.License(), TimeProvider.System,
            _loggerFactory.CreateLogger<ShellViewModel>());
        if (restoreSession)
            shell.RestoreSession();
        return shell;
    }

    public ShellViewModelTests()
    {
        _loggerFactory = _logs.CreateFactory();
        var coordinator = TestData.Coordinator(_dialogs, _connections, _temp.Saved);
        _explorer = new ExplorerViewModel(_connections, _temp.Saved, coordinator);
        _dependencies = new DependenciesViewModel(_connections);
        _coordinator = coordinator;
        _shell = NewShell();
    }

    public void Dispose()
    {
        _loggerFactory.Dispose();
        _temp.Dispose();
    }

    [Fact]
    public void Startup_StartsWithEmptyDocuments()
    {
        Assert.Empty(_shell.Documents);
        Assert.True(_shell.HasNoOpenDocuments);
        Assert.Null(_shell.ActiveDocument);
    }

    [Fact]
    public async Task PinnedTabsStayToTheLeftAndSurviveBulkClose()
    {
        _connections.Add(ShopSession());
        _commands["sql.new"].Execute(null);
        _commands["sql.new"].Execute(null);
        _commands["sql.new"].Execute(null);
        var first = _shell.Documents[0];
        var second = _shell.Documents[1];
        var third = _shell.Documents[2];

        _shell.TogglePinDocumentCommand.Execute(third);
        _shell.TogglePinDocumentCommand.Execute(second);
        Assert.Equal([third, second, first], _shell.Documents);
        Assert.True(third.IsPinned);
        Assert.Same(third, _shell.ActiveDocument);
        await _shell.CloseOtherDocumentsCommand.ExecuteAsync(first);
        Assert.Equal([third, second, first], _shell.Documents);
        await _shell.CloseDocumentsToRightCommand.ExecuteAsync(third);
        Assert.Equal([third, second], _shell.Documents);

        _shell.TogglePinDocumentCommand.Execute(third);
        Assert.False(third.IsPinned);
        Assert.Equal([second, third], _shell.Documents);
        await _shell.CloseDocumentAsync(second);
        Assert.Equal([third], _shell.Documents);
    }

    [Fact]
    public void PinnedSqlAndQueryBuilderTabsRestoreTheirPinState()
    {
        _connections.Add(ShopSession());
        _commands["sql.new"].Execute(null);
        _commands["sql.new"].Execute(null);
        var sql = (SqlEditorViewModel)_shell.ActiveDocument!;
        _shell.TogglePinDocumentCommand.Execute(sql);
        _commands["query.newBuilder"].Execute(null);
        _shell.TogglePinDocumentCommand.Execute(_shell.ActiveDocument);
        _shell.SaveSession();

        var restored = NewShell(new CommandRegistry(), restoreSession: true);
        Assert.True(restored.Documents[0].IsPinned);
        Assert.True(restored.Documents[1].IsPinned);
        Assert.False(restored.Documents[2].IsPinned);
        Assert.Equal(sql.Number, Assert.IsType<SqlEditorViewModel>(restored.Documents[0]).Number);
        Assert.IsType<QueryBuilderViewModel>(restored.Documents[1]);
    }

    [Theory]
    [InlineData("--safe-mode", true)]
    [InlineData("--SAFE-MODE", true)]
    [InlineData("example--safe-mode.fdb", false)]
    public void Startup_RecognizesOnlyTheSafeModeSwitch(string argument, bool expected) =>
        Assert.Equal(expected, App.IsSafeModeRequested(["example.fdb", argument]));

    [Fact]
    public async Task SafeMode_SkipsRestoreAndPreservesSavedWorkspaceWhenExiting()
    {
        _connections.Add(ShopSession());
        _commands["sql.new"].Execute(null);
        ((SqlEditorViewModel)_shell.ActiveDocument!).Text = "select 1";
        _commands["query.newBuilder"].Execute(null);
        await ((QueryBuilderViewModel)_shell.ActiveDocument!).AddTableAsync("CUSTOMERS", 40, 60);
        _shell.SaveSession();
        var savedSql = System.IO.File.ReadAllText(_temp.Session.FilePath);
        var savedBuilders = System.IO.File.ReadAllText(_temp.Builders.FilePath);

        var safe = NewShell(new CommandRegistry());
        safe.EnterSafeMode();
        safe.RestoreSession();
        Assert.Empty(safe.Documents);
        safe.SaveSession();
        Assert.Equal(savedSql, System.IO.File.ReadAllText(_temp.Session.FilePath));
        Assert.Equal(savedBuilders, System.IO.File.ReadAllText(_temp.Builders.FilePath));

        safe.Commands["sql.new"].Execute(null);
        ((SqlEditorViewModel)safe.ActiveDocument!).Text = "select 2";
        _dialogs.ConfirmAnswer = false;
        Assert.False(await safe.ConfirmExitAsync());
        _dialogs.ConfirmAnswer = true;
        Assert.True(await safe.ConfirmExitAsync());
        safe.SaveSession();
        Assert.Equal(savedSql, System.IO.File.ReadAllText(_temp.Session.FilePath));
        Assert.Equal(savedBuilders, System.IO.File.ReadAllText(_temp.Builders.FilePath));

        var normal = NewShell(new CommandRegistry(), restoreSession: true);
        Assert.Equal("select 1", Assert.Single(normal.Documents.OfType<SqlEditorViewModel>()).Text);
        Assert.Single(normal.Documents.OfType<QueryBuilderViewModel>());
    }

    [Fact]
    public void Startup_ReadsVersionFromNativeCore()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+$", _shell.CoreVersion);
    }

    [Fact]
    public void Startup_ExposesProductVersionForShellAndWelcome()
    {
        Assert.Equal("1.2.0", _shell.AppVersion);
        Assert.Equal("1.2.0", _shell.Welcome.AppVersion);
    }

    [Fact]
    public void Startup_HostsExplorerOutputDependenciesHistoryAndDebugPanels()
    {
        Assert.Equal(new ToolViewModel[] { _explorer, _output, _dependencies, _temp.History, _shell.Debugger, _shell.FindInTabs }, _shell.Tools);
        Assert.False(_shell.Debugger.IsVisible);
    }

    [Fact]
    public void Startup_LogsCoreVersion()
    {
        var entry = Assert.Single(_logs.Entries);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains(_shell.CoreVersion, entry.Message);
    }

    [Theory]
    [InlineData("file.connect")]
    [InlineData("database.disconnect")]
    [InlineData("database.properties")]
    [InlineData("file.exit")]
    [InlineData("view.explorer")]
    [InlineData("view.output")]
    [InlineData("view.welcome")]
    [InlineData("sql.new")]
    [InlineData("sql.run")]
    [InlineData("file.open")]
    [InlineData("file.save")]
    [InlineData("file.saveAs")]
    public void Startup_RegistersShellCommands(string id)
    {
        Assert.Equal(id, _commands[id].Id);
    }

    [Fact]
    public void ClosingADocument_RemovesIt()
    {
        _commands["view.welcome"].Execute(null);
        var welcome = _shell.Documents[0];

        welcome.CloseCommand.Execute(null);

        Assert.Empty(_shell.Documents);
    }

    [Fact]
    public void ViewWelcome_ReopensClosedWelcomePage()
    {
        _commands["view.welcome"].Execute(null);
        var welcome = _shell.Documents[0];
        welcome.CloseCommand.Execute(null);

        _commands["view.welcome"].Execute(null);

        Assert.Same(welcome, Assert.Single(_shell.Documents));
        Assert.Same(welcome, _shell.ActiveDocument);
    }

    [Fact]
    public void ViewWelcome_WhenAlreadyOpen_DoesNotDuplicateIt()
    {
        _commands["view.welcome"].Execute(null);
        _commands["view.welcome"].Execute(null);

        Assert.Single(_shell.Documents);
    }

    [Theory]
    [InlineData("view.explorer")]
    [InlineData("view.output")]
    [InlineData("view.dependencies")]
    public void ViewToolCommand_ShowsAndFocusesHiddenPanel(string id)
    {
        ToolViewModel tool = id switch { "view.explorer" => _explorer, "view.output" => _output, _ => _dependencies };
        tool.IsVisible = false;
        tool.IsActive = false;

        _commands[id].Execute(null);

        Assert.True(tool.IsVisible);
        Assert.True(tool.IsActive);
    }

    [Fact]
    public void Connect_WhenTheDialogSucceeds_AddsTheConnectionAndShowsTheExplorer()
    {
        var session = new FakeSession();
        _dialogs.ConnectResult = new ConnectResult(session, SavedAs: null);
        _explorer.IsVisible = false;

        _commands["file.connect"].Execute(null);

        Assert.Same(session, Assert.Single(_connections.Connections).Session);
        Assert.True(_explorer.IsVisible);
    }

    [Fact]
    public void Connect_WhenTheDialogIsCancelled_DoesNothing()
    {
        _commands["file.connect"].Execute(null);

        Assert.Equal(1, _dialogs.ConnectionManagerOpenedCount);
        Assert.Empty(_connections.Connections);
    }

    [Fact]
    public void Disconnect_ClosesTheSelectedDatabase()
    {
        var session = new FakeSession();
        _connections.Add(session);

        _commands["database.disconnect"].Execute(null);

        Assert.Empty(_connections.Connections);
        Assert.Equal(1, session.DisposeCount);
    }

    [Fact]
    public void Connections_AreAddedToRecent()
    {
        _connections.Add(new FakeSession("C:/data/employee.fdb"));

        Assert.Equal("employee.fdb", Assert.Single(_shell.Recent.Items).Name);
    }

    [Fact]
    public async Task OpenRecent_ReconnectsAndShowsTheExplorer()
    {
        var active = _connections.Add(new FakeSession("C:/data/employee.fdb"));
        _connections.Disconnect(active);
        _dialogs.ConnectResult = new ConnectResult(new FakeSession("C:/data/employee.fdb"), SavedAs: null);
        _explorer.IsVisible = false;

        await _shell.OpenRecentCommand.ExecuteAsync(_shell.Recent.Items[0]);

        Assert.Single(_connections.Connections);
        Assert.True(_explorer.IsVisible);
        Assert.Equal("C:/data/employee.fdb", _dialogs.ConnectDialogPrefills.Single()?.Database);
    }

    private ObjectNode ConnectWithGenerator(string generator) => ConnectWithGenerator(generator, out _);

    private ObjectNode ConnectWithGenerator(string generator, out FakeSession session)
    {
        session = new FakeSession().WithObjects(DatabaseObjectType.Generator, generator);
        session.Definitions[generator] = new GeneratorDefinition { Name = generator, Description = string.Empty, Increment = 1 };
        _connections.Add(session);
        return new ObjectNode(_explorer.Databases.Single(), new DatabaseObjectInfo
        {
            Type = DatabaseObjectType.Generator,
            Name = generator,
            Parent = string.Empty,
            Description = string.Empty,
            Flags = [],
        });
    }

    // ORDER_NUMBERS is used by one trigger.
    private ObjectNode ConnectWithUsedGenerator(out FakeSession session)
    {
        var node = ConnectWithGenerator("ORDER_NUMBERS", out session);
        session.Dependencies[(DatabaseObjectType.Generator, "ORDER_NUMBERS")] = new DependencyList
        {
            Uses = [],
            UsedBy =
            [
                new DependencyInfo
                {
                    Type = DatabaseObjectType.Trigger, Name = "ORDERS_BI", Parent = "ORDERS", Kind = DependencyKind.Reference,
                    Via = string.Empty, Parts = [],
                },
            ],
        };
        return node;
    }

    [Fact]
    public void SelectingAnObjectInTheExplorer_ShowsItsDependencies()
    {
        var node = ConnectWithUsedGenerator(out _);

        _explorer.SelectedNode = node;

        Assert.Equal("ORDER_NUMBERS", _dependencies.Subject?.Name);
        Assert.Equal("ORDERS_BI (ORDERS)", Assert.Single(_dependencies.UsedBy).DisplayName);
    }

    [Fact]
    public void WhileTheDependenciesPanelIsHidden_ItReadsTheSelectionOnlyOnceShown()
    {
        var node = ConnectWithUsedGenerator(out var session);
        _dependencies.IsVisible = false;

        _explorer.SelectedNode = node;
        Assert.Equal(0, session.DependencyCalls);

        _commands["view.dependencies"].Execute(null);

        Assert.Equal(1, session.DependencyCalls);
        Assert.Equal("ORDER_NUMBERS", _dependencies.Subject?.Name);
    }

    [Fact]
    public void ShowDependenciesFromTheExplorer_OpensThePanelOnTheObject()
    {
        var node = ConnectWithUsedGenerator(out var session);
        _dependencies.IsVisible = false;
        _dependencies.IsActive = false;

        _explorer.ShowDependenciesCommand.Execute(node);

        Assert.True(_dependencies.IsVisible);
        Assert.True(_dependencies.IsActive);
        Assert.Equal("ORDER_NUMBERS", _dependencies.Subject?.Name);
        Assert.Equal(1, session.DependencyCalls); // Not once more for being shown.
    }

    [Fact]
    public void Disconnecting_ClearsTheDependenciesPanel()
    {
        _explorer.SelectedNode = ConnectWithUsedGenerator(out _);

        _connections.Disconnect(_connections.Connections.Single());

        Assert.Null(_dependencies.Subject);
        Assert.Empty(_dependencies.UsedBy);
    }

    [Fact]
    public void Properties_OpensATabForTheSelectedDatabase_AndReusesIt()
    {
        var session = new FakeSession();
        _connections.Add(session);

        _commands["database.properties"].Execute(null);
        _commands["database.properties"].Execute(null);

        var properties = Assert.Single(_shell.Documents.OfType<DatabasePropertiesViewModel>());
        Assert.Same(properties, _shell.ActiveDocument);
        Assert.Equal(4, properties.Sections.Count);
        Assert.Equal(2, session.PropertiesCalls); // Opening it again reads them again.
    }

    [Fact]
    public void Properties_FromTheExplorerMenu_OpensThatDatabasesTab()
    {
        _connections.Add(new FakeSession("C:/data/a.fdb"));
        _connections.Add(new FakeSession("C:/data/b.fdb"));
        var first = _explorer.Databases.First(d => d.Name == "a.fdb");

        _explorer.ShowPropertiesCommand.Execute(first);

        var properties = Assert.Single(_shell.Documents.OfType<DatabasePropertiesViewModel>());
        Assert.Same(first.Active, properties.Connection);
        Assert.Equal("a.fdb", properties.DatabaseName);
    }

    [Fact]
    public void Properties_NeedsAConnectedDatabase_AndHasAltEnter()
    {
        var command = _commands["database.properties"];
        Assert.False(command.CanExecute(null));
        Assert.Equal((System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.Alt), (command.Gesture!.Key, command.Gesture.Modifiers));

        _connections.Add(new FakeSession());
        Assert.True(command.CanExecute(null));
    }

    [Fact]
    public void Disconnecting_ClosesThatDatabasesPropertiesTab()
    {
        _connections.Add(new FakeSession());
        _commands["database.properties"].Execute(null);

        _connections.Disconnect(_connections.Connections.Single());

        Assert.Empty(_shell.Documents.OfType<DatabasePropertiesViewModel>());
    }

    [Fact]
    public void EditObject_OpensAnEditorAndReusesIt()
    {
        var node = ConnectWithGenerator("ORDER_NUMBERS");

        _explorer.EditObjectCommand.Execute(node);
        _explorer.EditObjectCommand.Execute(node);

        var editor = Assert.Single(_shell.Documents.OfType<GeneratorEditorViewModel>());
        Assert.Same(editor, _shell.ActiveDocument);
        Assert.Equal("ORDER_NUMBERS", editor.Name);
    }

    [Fact]
    public void NewObject_OpensANewEditorEachTime()
    {
        ConnectWithGenerator("ORDER_NUMBERS");
        var folder = _explorer.Databases.Single().Children.OfType<ObjectFolderNode>().Single(f => f.Type == DatabaseObjectType.Generator);

        _explorer.NewObjectCommand.Execute(folder);
        _explorer.NewObjectCommand.Execute(folder);

        Assert.Equal(2, _shell.Documents.OfType<GeneratorEditorViewModel>().Count(e => e.IsNew));
    }

    [Fact]
    public void ClosingAnEditorWithUnappliedChanges_AsksFirst()
    {
        _explorer.EditObjectCommand.Execute(ConnectWithGenerator("ORDER_NUMBERS"));
        var editor = _shell.Documents.OfType<GeneratorEditorViewModel>().Single();
        editor.Increment = 7;
        _dialogs.ConfirmAnswer = false;

        editor.CloseCommand.Execute(null);

        Assert.Contains(editor, _shell.Documents);
        Assert.Contains("ORDER_NUMBERS", Assert.Single(_dialogs.ConfirmMessages));
    }

    [Fact]
    public void Disconnecting_ClosesThatDatabasesEditors()
    {
        _explorer.EditObjectCommand.Execute(ConnectWithGenerator("ORDER_NUMBERS"));

        _connections.Disconnect(_connections.Connections.Single());

        Assert.Empty(_shell.Documents.OfType<GeneratorEditorViewModel>());
    }

    [Fact]
    public void DropFromTheExplorer_AsksNamingIt_ThenDropsAndClosesItsEditor()
    {
        var node = ConnectWithGenerator("ORDER_NUMBERS", out var session);
        _explorer.EditObjectCommand.Execute(node);
        _dialogs.ChooseAnswers.Enqueue("Drop");

        _explorer.DropObjectCommand.Execute(node);

        var choice = Assert.Single(_dialogs.Chosen);
        Assert.Equal("Drop the generator ORDER_NUMBERS? This cannot be undone.", choice.Message);
        Assert.Equal(["Copy DDL and Drop", "Drop"], choice.Choices);
        var transaction = Assert.IsType<FakeTransaction>(session.LastTransaction);
        Assert.Equal(["drop sequence \"ORDER_NUMBERS\""], transaction.ExecutedSql);
        Assert.True(transaction.Committed);
        Assert.Empty(_shell.Documents.OfType<GeneratorEditorViewModel>());
    }

    [Fact]
    public void DropDeclined_DoesNothing()
    {
        var node = ConnectWithGenerator("ORDER_NUMBERS", out var session);
        _dialogs.ChooseAnswers.Enqueue(null);

        _explorer.DropObjectCommand.Execute(node);

        Assert.Null(session.LastTransaction);
    }

    [Fact]
    public void DropFromTheEditor_ClosesIt()
    {
        _explorer.EditObjectCommand.Execute(ConnectWithGenerator("ORDER_NUMBERS"));
        var editor = _shell.Documents.OfType<GeneratorEditorViewModel>().Single();
        _dialogs.ChooseAnswers.Enqueue("Drop");

        editor.DropCommand.Execute(null);

        Assert.DoesNotContain(editor, _shell.Documents);
    }

    [Fact]
    public void DropRefused_ShowsWhyInTheObjectsEditor()
    {
        var node = ConnectWithGenerator("ORDER_NUMBERS", out var session);
        session.TransactionFailure = new CoreException("ORDER_NUMBERS is in use by SET_ORDER_NO", CoreErrorKind.Database);
        _dialogs.ChooseAnswers.Enqueue("Drop");

        _explorer.DropObjectCommand.Execute(node);

        var editor = Assert.Single(_shell.Documents.OfType<GeneratorEditorViewModel>());
        Assert.Same(editor, _shell.ActiveDocument);
        Assert.Equal("ORDER_NUMBERS is in use by SET_ORDER_NO", editor.ErrorMessage);
    }

    [Fact]
    public async Task DropWithCopy_PreservesOnlyThatObjectsDefinitionBeforeDropping()
    {
        var node = ConnectWithGenerator("ORDER_NUMBERS", out var session);
        session.ExtractMetadata = _ => Task.FromResult("CREATE SEQUENCE ORDER_NUMBERS;\nCREATE SEQUENCE OTHER_SEQUENCE;");
        _dialogs.ChooseAnswers.Enqueue("Copy DDL and Drop");
        _dialogs.CopyTextHandler = _ => Assert.Null(session.LastTransaction);

        await _shell.DropObjectAsync(node.Database, node.Type, node.Name);

        var copied = Assert.Single(_dialogs.CopiedText);
        Assert.Contains("CREATE SEQUENCE ORDER_NUMBERS;", copied);
        Assert.DoesNotContain("OTHER_SEQUENCE", copied);
        Assert.True(Assert.IsType<FakeTransaction>(session.LastTransaction).Committed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DropWithCopyFailure_LeavesObjectIntact(bool clipboardFails)
    {
        var node = ConnectWithGenerator("ORDER_NUMBERS", out var session);
        session.ExtractMetadata = _ => Task.FromResult(clipboardFails ? "CREATE SEQUENCE ORDER_NUMBERS;" : "CREATE SEQUENCE OTHER_SEQUENCE;");
        _dialogs.CopyTextHandler = _ => throw new System.Runtime.InteropServices.ExternalException("Clipboard busy");
        _dialogs.ChooseAnswers.Enqueue("Copy DDL and Drop");

        await _shell.DropObjectAsync(node.Database, node.Type, node.Name);

        Assert.Null(session.LastTransaction);
        Assert.Empty(_dialogs.CopiedText);
        var editor = Assert.Single(_shell.Documents.OfType<GeneratorEditorViewModel>());
        Assert.Contains("object was not dropped", editor.ErrorMessage);
    }

    [Fact]
    public async Task DropWithCopy_RejectsConcurrentDropOfTheSameObject()
    {
        var node = ConnectWithGenerator("ORDER_NUMBERS", out var session);
        var metadata = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.ExtractMetadata = _ => metadata.Task;
        _dialogs.ChooseAnswers.Enqueue("Copy DDL and Drop");
        var pending = _shell.DropObjectAsync(node.Database, node.Type, node.Name);
        await _shell.DropObjectAsync(node.Database, node.Type, node.Name);
        Assert.Single(_dialogs.Chosen);
        Assert.Null(session.LastTransaction);
        metadata.SetResult("CREATE SEQUENCE ORDER_NUMBERS;");
        await pending;
        Assert.True(Assert.IsType<FakeTransaction>(session.LastTransaction).Committed);
    }

    [Fact]
    public async Task DropWithCopy_DisconnectCancelsTheExtractionBeforeDrop()
    {
        var node = ConnectWithGenerator("ORDER_NUMBERS", out var session);
        session.ExtractMetadata = async token =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return "CREATE SEQUENCE ORDER_NUMBERS;";
        };
        _dialogs.ChooseAnswers.Enqueue("Copy DDL and Drop");
        var pending = _shell.DropObjectAsync(node.Database, node.Type, node.Name);
        _connections.Disconnect(node.Database.Active!);
        await pending;
        Assert.Null(session.LastTransaction);
        Assert.Empty(_dialogs.CopiedText);
    }

    [Fact]
    public void ANewObject_CannotBeDropped()
    {
        ConnectWithGenerator("ORDER_NUMBERS");
        var folder = _explorer.Databases.Single().Children.OfType<ObjectFolderNode>().Single(f => f.Type == DatabaseObjectType.Generator);

        _explorer.NewObjectCommand.Execute(folder);

        Assert.False(_shell.Documents.OfType<GeneratorEditorViewModel>().Single().DropCommand.CanExecute(null));
    }

    [Fact]
    public void ActiveConnectionName_IsNullWithoutConnections()
    {
        Assert.Null(_shell.ActiveConnectionName);
    }

    [Fact]
    public void ActiveConnectionName_ShowsTheOnlyOpenDatabase()
    {
        var changes = new List<string?>();
        _shell.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        _connections.Add(new FakeSession("C:/data/employee.fdb"));

        Assert.Equal("employee.fdb", _shell.ActiveConnectionName);
        Assert.Contains(nameof(ShellViewModel.ActiveConnectionName), changes);
    }

    [Fact]
    public void ActiveConnectionName_WithSeveralDatabases_FollowsTheActiveDocument()
    {
        _connections.Add(new FakeSession("C:/data/sales.fdb"));
        var node = ConnectWithTable(new FakeSession("C:/data/employee.fdb"), "CUSTOMERS", database: "employee.fdb");
        Assert.Null(_shell.ActiveConnectionName); // Welcome page active, two databases open.

        _explorer.OpenDataCommand.Execute(node);

        Assert.Equal("employee.fdb", _shell.ActiveConnectionName);
    }

    private ObjectNode ConnectWithTable(FakeSession session, string table, string? database)
    {
        _connections.Add(session);
        return new ObjectNode(_explorer.Databases.Single(d => d.Name == database), new DatabaseObjectInfo
        {
            Type = DatabaseObjectType.Table,
            Name = table,
            Parent = string.Empty,
            Description = string.Empty,
            Flags = [],
        });
    }

    private ObjectNode ConnectWithTable(FakeSession session, string table)
    {
        _connections.Add(session);
        var database = _explorer.Databases.Single();
        return new ObjectNode(database, new DatabaseObjectInfo
        {
            Type = DatabaseObjectType.Table,
            Name = table,
            Parent = string.Empty,
            Description = string.Empty,
            Flags = [],
        });
    }

    [Fact]
    public void OpenData_OpensATabForTheTableAndReusesIt()
    {
        var node = ConnectWithTable(new FakeSession(), "CUSTOMERS");

        _explorer.OpenDataCommand.Execute(node);
        _explorer.OpenDataCommand.Execute(node);

        var document = Assert.Single(_shell.Documents.OfType<TableDataViewModel>());
        Assert.Equal("CUSTOMERS", document.Table);
        Assert.Same(document, _shell.ActiveDocument);
    }

    [Fact]
    public async Task TableData_RemembersLayoutOnReopenAndRespectsPreferences()
    {
        var session = new FakeSession
        {
            Query = (_, _) => new QueryResultData
            {
                Columns = [new() { Name = "ID", Kind = ResultColumnKind.Integer }],
                Rows = [[1L]],
            },
        };
        var node = ConnectWithTable(session, "CUSTOMERS");
        _explorer.OpenDataCommand.Execute(node);
        var table = Assert.IsType<TableDataViewModel>(_shell.ActiveDocument);
        Assert.NotNull(table.ViewStateStore);
        table.ColumnChoices[0].IsVisible = false;
        await _shell.CloseDocumentAsync(table);

        _shell.ReopenClosedTabCommand.Execute(null);
        var reopened = Assert.IsType<TableDataViewModel>(_shell.ActiveDocument);
        Assert.False(reopened.ColumnChoices[0].IsVisible);

        _temp.Settings.Update(s => s with { RememberColumnLayout = false });
        Assert.False(reopened.RememberColumnLayout);
        await _shell.CloseDocumentAsync(reopened);
        _explorer.OpenDataCommand.Execute(node);
        var fresh = Assert.IsType<TableDataViewModel>(_shell.ActiveDocument);
        Assert.True(fresh.ColumnChoices[0].IsVisible);
    }

    [Fact]
    public async Task RevealActiveObjectSelectsTheTableInTheExplorer()
    {
        var session = new FakeSession().WithObjects(DatabaseObjectType.Table, "CUSTOMERS");
        var node = ConnectWithTable(session, "CUSTOMERS");
        _explorer.OpenDataCommand.Execute(node);
        await _shell.RevealActiveObjectCommand.ExecuteAsync(null);

        Assert.True(_explorer.IsVisible);
        var selected = Assert.IsType<ObjectNode>(_explorer.SelectedNode);
        Assert.Equal("CUSTOMERS", selected.Name);
        Assert.True(selected.IsSelected);
    }

    [Fact]
    public async Task CountingRowsDoesNotRunBeforeTheCommandAndWritesAnExactCount()
    {
        var session = new FakeSession
        {
            Query = (_, _) => new QueryResultData { Columns = [], Rows = [[4294967300L]] }
        };
        var node = ConnectWithTable(session, "Table \"One\"");
        Assert.Empty(session.ExecutedSql);
        await _explorer.CountRowsCommand.ExecuteAsync(node);

        Assert.Equal("select count(*) from \"Table \"\"One\"\"\"", Assert.Single(session.ExecutedSql));
        Assert.True(_output.IsVisible);
        Assert.Contains("Table \"One\"", Assert.Single(_output.Lines));
    }

    [Fact]
    public void MaintenanceCanOpenForRestoreInAnEmptyWorkspace()
    {
        _commands["database.maintenance"].Execute(null);
        _commands["database.maintenance"].Execute(null);

        var maintenance = Assert.IsType<MaintenanceViewModel>(Assert.Single(_shell.Documents));
        Assert.False(maintenance.HasDatabase);
        Assert.True(maintenance.IsLocal);
        Assert.Same(maintenance, _shell.ActiveDocument);
    }

    [Fact]
    public void ActiveTransactionsRoutesBothCommandsToOneTabAndClosesOnDisconnect()
    {
        var command = _commands["database.activeTransactions"];
        Assert.False(command.CanExecute(null));

        var observer = new FakeSession();
        var session = new FakeSession { Another = observer };
        _connections.Add(session);
        var database = Assert.Single(_explorer.Databases);
        _explorer.SelectedDatabase = database;
        Assert.True(command.CanExecute(null));
        command.Execute(null);
        _explorer.OpenActiveTransactionsCommand.Execute(database);

        var monitor = Assert.IsType<ActiveTransactionsViewModel>(Assert.Single(_shell.Documents));
        Assert.Same(monitor, _shell.ActiveDocument);
        Assert.NotNull(monitor.LastRefresh);
        Assert.Single(observer.Transactions);

        _connections.Disconnect(_connections.Connections.Single());

        Assert.Empty(_shell.Documents);
        Assert.False(command.CanExecute(null));
        Assert.Equal(1, observer.DisposeCount);
    }

    [Fact]
    public void SqlMonitorRoutesBothCommandsToOneTabAndClosesOnDisconnect()
    {
        var command = _commands["database.sqlMonitor"];
        Assert.False(command.CanExecute(null));

        var observer = new FakeSession();
        var session = new FakeSession { Another = observer };
        _connections.Add(session);
        var database = Assert.Single(_explorer.Databases);
        _explorer.SelectedDatabase = database;
        Assert.True(command.CanExecute(null));
        command.Execute(null);
        _explorer.OpenSqlMonitorCommand.Execute(database);

        var monitor = Assert.IsType<SqlMonitorViewModel>(Assert.Single(_shell.Documents));
        Assert.Same(monitor, _shell.ActiveDocument);
        Assert.NotNull(monitor.LastRefresh);
        Assert.Single(observer.Transactions);

        _connections.Disconnect(_connections.Connections.Single());

        Assert.Empty(_shell.Documents);
        Assert.False(command.CanExecute(null));
        Assert.Equal(1, observer.DisposeCount);
    }

    [Theory]
    [InlineData("database.statistics", typeof(DatabaseStatisticsViewModel))]
    [InlineData("database.indexStatistics", typeof(IndexStatisticsViewModel))]
    [InlineData("database.codeAnalyzer", typeof(CodeAnalyzerViewModel))]
    [InlineData("database.trace", typeof(TraceViewModel))]
    public void MonitoringToolsOpenOneTabPerConnectionAndCloseOnDisconnect(string commandId, Type tool)
    {
        var command = _commands[commandId];
        Assert.False(command.CanExecute(null));

        _connections.Add(new FakeSession { Another = new FakeSession() });
        var database = Assert.Single(_explorer.Databases);
        _explorer.SelectedDatabase = database;
        Assert.True(command.CanExecute(null));
        command.Execute(null);
        command.Execute(null);

        var document = Assert.Single(_shell.Documents);
        Assert.IsType(tool, document);
        Assert.Same(document, _shell.ActiveDocument);

        _connections.Disconnect(_connections.Connections.Single());

        Assert.Empty(_shell.Documents);
        Assert.False(command.CanExecute(null));
    }

    [Fact]
    public void Disconnecting_ClosesThatDatabasesTabs()
    {
        var node = ConnectWithTable(new FakeSession(), "CUSTOMERS");
        _explorer.OpenDataCommand.Execute(node);

        _connections.Disconnect(_connections.Connections.Single());

        Assert.Empty(_shell.Documents.OfType<TableDataViewModel>());
        Assert.Empty(_shell.Documents);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClosingATableWithUnsavedChanges_AsksFirst(bool discard)
    {
        _explorer.OpenDataCommand.Execute(ConnectWithTable(new FakeSession(), "CUSTOMERS"));
        var document = _shell.Documents.OfType<TableDataViewModel>().Single();
        document.AddRow();
        _dialogs.ConfirmAnswer = discard;

        document.CloseCommand.Execute(null);

        Assert.Contains("CUSTOMERS", Assert.Single(_dialogs.ConfirmMessages));
        Assert.Equal(!discard, _shell.Documents.Contains(document));
    }

    [Fact]
    public void ClosingATableWithoutChanges_DoesNotAsk()
    {
        _explorer.OpenDataCommand.Execute(ConnectWithTable(new FakeSession(), "CUSTOMERS"));
        var document = _shell.Documents.OfType<TableDataViewModel>().Single();

        document.CloseCommand.Execute(null);

        Assert.Empty(_dialogs.ConfirmMessages);
        Assert.DoesNotContain(document, _shell.Documents);
    }

    [Fact]
    public void NewSqlEditor_OpensNumberedTabsOnTheSelectedDatabase_WithCtrlN()
    {
        var command = _commands["sql.new"];
        Assert.False(command.CanExecute(null));
        Assert.Equal((System.Windows.Input.Key.N, System.Windows.Input.ModifierKeys.Control), (command.Gesture!.Key, command.Gesture.Modifiers));
        _connections.Add(new FakeSession("C:/data/a.fdb"));
        _connections.Add(new FakeSession("C:/data/b.fdb"));

        command.Execute(null); // b.fdb, the one connected last, is selected.
        _explorer.NewSqlEditorCommand.Execute(_explorer.Databases.First(d => d.Name == "a.fdb"));

        var editors = _shell.Documents.OfType<SqlEditorViewModel>().ToList();
        Assert.Equal(["SQL 1 (b.fdb)", "SQL 2 (a.fdb)"], editors.Select(e => e.Title));
        Assert.Same(editors[1], _shell.ActiveDocument);
    }

    // ---- Query builder ----

    private static FakeSession ShopSession(FakeSession? editorSession = null) => new("C:/data/shop.fdb")
    {
        Another = editorSession,
        Outline = new SchemaOutline
        {
            Relations = [Features.QueryBuilder.QueryModelTests.Customers, Features.QueryBuilder.QueryModelTests.Orders],
            Routines = [],
            Packages = [],
            ForeignKeys = Features.QueryBuilder.QueryModelTests.Keys,
        },
    };

    [Fact]
    public void NewQueryBuilder_OpensNumberedTabs_WithCtrlShiftN_AndIsOnTheFileMenu()
    {
        var command = _commands["query.newBuilder"];
        Assert.False(command.CanExecute(null));
        Assert.Equal((System.Windows.Input.Key.N, System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift),
            (command.Gesture!.Key, command.Gesture.Modifiers));
        _connections.Add(ShopSession());

        command.Execute(null);
        _explorer.NewQueryBuilderCommand.Execute(null);

        var builders = _shell.Documents.OfType<QueryBuilderViewModel>().ToList();
        Assert.Equal(["Query 1 (shop.fdb)", "Query 2 (shop.fdb)"], builders.Select(b => b.Title));
        Assert.Same(builders[1], _shell.ActiveDocument);
        Assert.Equal("shop.fdb", _shell.ActiveConnectionName);
    }

    [Fact]
    public async Task OpenInQueryBuilder_PutsTheTableOnANewBuilder()
    {
        var node = ConnectWithTable(ShopSession(), "ORDERS");

        _explorer.OpenInQueryBuilderCommand.Execute(node);
        var builder = (QueryBuilderViewModel)_shell.ActiveDocument!;
        await builder.LoadTablesAsync();

        Assert.Equal("ORDERS", Assert.Single(builder.Model.Tables).Name);
    }

    [Fact]
    public async Task BuilderRun_OpensTheQueryInASqlTab_AndRunsIt_WithCtrlEnter()
    {
        var editorSession = new FakeSession();
        _connections.Add(ShopSession(editorSession));
        _commands["query.newBuilder"].Execute(null);
        var builder = (QueryBuilderViewModel)_shell.ActiveDocument!;
        var run = _commands["sql.run"];
        Assert.False(run.CanExecute(null));

        await builder.AddTableAsync("CUSTOMERS");
        Assert.True(run.CanExecute(null));
        run.Execute(null);
        await Task.Yield();

        var editor = Assert.IsType<SqlEditorViewModel>(_shell.ActiveDocument);
        Assert.Equal(builder.Sql, editor.Text);
        Assert.Equal("SQL 1 (shop.fdb)", editor.Title);
        Assert.True(editor.HasUnsavedChanges);
        Assert.Equal([builder.Sql], editorSession.ExecutedSql);

        builder.OpenInSqlEditorCommand.Execute(null);
        var second = Assert.IsType<SqlEditorViewModel>(_shell.ActiveDocument);
        Assert.Equal(builder.Sql, second.Text);
        Assert.Single(editorSession.ExecutedSql);
    }

    [Fact]
    public async Task Builders_StayOpenWhenTheirDatabaseDisconnects_AndFollowTheKeywordCase()
    {
        var connection = _connections.Add(ShopSession());
        _commands["query.newBuilder"].Execute(null);
        var builder = (QueryBuilderViewModel)_shell.ActiveDocument!;
        await builder.AddTableAsync("CUSTOMERS");

        _temp.Settings.Update(settings => settings with { KeywordCase = KeywordCase.Lower });
        Assert.StartsWith("select", builder.Sql);

        _connections.Disconnect(connection);
        Assert.Contains(builder, _shell.Documents);
        Assert.False(builder.IsConnected);
    }

    [Fact]
    public async Task Builders_ComeBackAfterARestart_WithTheirQuery_AndAttachWhenTheirDatabaseConnects()
    {
        var connection = _connections.Add(ShopSession());
        _commands["query.newBuilder"].Execute(null);
        var builder = (QueryBuilderViewModel)_shell.ActiveDocument!;
        var customers = await builder.AddTableAsync("CUSTOMERS", 40, 60);
        await builder.AddTableAsync("ORDERS", 400, 80);
        builder.Model.SetKind(builder.Model.Joins[0], QueryJoinKind.Left);
        customers!.Column("NAME")!.IsSelected = true;
        builder.Model.Columns[0].Criteria = "like 'A%'";
        var sql = builder.Sql;
        _shell.SaveSession();
        _connections.Disconnect(connection);

        var restarted = NewShell(new CommandRegistry(), restoreSession: true);
        var restored = Assert.Single(restarted.Documents.OfType<QueryBuilderViewModel>());

        Assert.Same(restored, restarted.ActiveDocument);
        Assert.Equal("Query 1 (shop.fdb)", restored.Title);
        Assert.Equal(sql, restored.Sql);
        Assert.Equal((40d, 60d), (restored.Model.Tables[0].X, restored.Model.Tables[0].Y));
        Assert.False(restored.IsConnected);

        var again = _connections.Add(ShopSession());
        Assert.Same(again, restored.Connection);
        restarted.Commands["query.newBuilder"].Execute(null);
        Assert.Equal(2, ((QueryBuilderViewModel)restarted.ActiveDocument!).Number);
    }

    [Fact]
    public void ChangingABuilder_ChangesTheSession_AndAClosedOneIsNotRestored()
    {
        _connections.Add(ShopSession());
        _commands["query.newBuilder"].Execute(null);
        var builder = (QueryBuilderViewModel)_shell.ActiveDocument!;
        var changes = 0;
        _shell.SessionChanged += (_, _) => changes++;

        builder.Model.Distinct = true;
        Assert.Equal(1, changes);

        builder.CloseCommand.Execute(null);
        _shell.SaveSession();
        Assert.Empty(_temp.Builders.Load());
    }

    [Fact]
    public async Task Run_RunsTheActiveEditor_AndOnlyWhenThereIsOne()
    {
        // Editors run statements on the database's editor connection.
        var editorSession = new FakeSession();
        _connections.Add(new FakeSession { Another = editorSession });
        var run = _commands["sql.run"];
        Assert.False(run.CanExecute(null));
        Assert.Equal((System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.Control), (run.Gesture!.Key, run.Gesture.Modifiers));

        _commands["sql.new"].Execute(null);
        var editor = (SqlEditorViewModel)_shell.ActiveDocument!;
        editor.Text = "select 1 from rdb$database";
        Assert.True(run.CanExecute(null));
        run.Execute(null);
        await Task.Yield();

        Assert.Equal(["select 1 from rdb$database"], editorSession.ExecutedSql);

        _commands["view.welcome"].Execute(null);
        Assert.False(run.CanExecute(null));
    }

    [Fact]
    public void ExplainPlanMenu_FollowsTheActiveSqlEditor()
    {
        var checker = new FakeSession();
        var connection = _connections.Add(new FakeSession { Another = checker });
        var explain = _commands["sql.explainPlan"];
        Assert.False(explain.CanExecute(null));

        _commands["sql.new"].Execute(null);
        var editor = (SqlEditorViewModel)_shell.ActiveDocument!;
        editor.CheckAsYouType = false;
        editor.Text = "select 1 from rdb$database";

        Assert.True(explain.CanExecute(null));
        explain.Execute(null);
        Assert.Single(_dialogs.ExecutionPlans);

        _connections.Disconnect(connection);
        Assert.False(explain.CanExecute(null));
        _connections.Add(new FakeSession());
        Assert.True(explain.CanExecute(null));
        _commands["view.welcome"].Execute(null);
        Assert.False(explain.CanExecute(null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExplorerExtractMetadata_UsesTheTargetConnectionAndCancelsOnDisconnect(bool objectTarget)
    {
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken extractionToken = default;
        var session = new FakeSession
        {
            ExtractMetadata = token =>
            {
                extractionToken = token;
                return pending.Task;
            },
        };
        var active = _connections.Add(session);
        var database = Assert.Single(_explorer.Databases);
        var other = _connections.Add(new FakeSession("other.fdb"));
        var index = new ObjectNode(database, new DatabaseObjectInfo { Type = DatabaseObjectType.Index, Name = "PK", Flags = ["constraint"] });
        var table = new ObjectNode(database, new DatabaseObjectInfo { Type = DatabaseObjectType.Table, Name = "CUSTOMER", Flags = [] });
        ExplorerNode target = objectTarget ? table : database;
        var command = _explorer.ExtractMetadataCommand;
        Assert.False(command.CanExecute(index));
        Assert.True(command.CanExecute(target));

        var shown = false;
        _dialogs.MetadataHandler = preview =>
        {
            shown = true;
            Assert.EndsWith(objectTarget ? table.Name : database.Name, preview.Title);
            Assert.True(extractionToken.CanBeCanceled);
            Assert.False(extractionToken.IsCancellationRequested);
            _connections.Disconnect(other);
            Assert.False(extractionToken.IsCancellationRequested);
            _connections.Disconnect(active);
            Assert.True(extractionToken.IsCancellationRequested);
            Assert.False(preview.SaveAsCommand.CanExecute(null));
            pending.SetResult("CREATE TABLE CUSTOMER (ID INTEGER);");
        };

        command.Execute(target);

        Assert.True(shown);
        Assert.False(command.CanExecute(target));
    }

    [Fact]
    public void ExplorerSearchMetadata_RevealsTheExactObjectOnTheQueriedDatabase()
    {
        var browsing = new FakeSession("catalog.fdb").WithObjects(DatabaseObjectType.Table, "ORDERS", "Orders");
        browsing.Another = new FakeSession
        {
            SearchMetadata = (_, _, _) => Task.FromResult(new MetadataSearchData
            {
                Matches = [new MetadataMatchData { Type = DatabaseObjectType.Table, Name = "Orders", Field = MetadataField.Name }],
            }),
        };
        var active = _connections.Add(browsing);
        var target = Assert.Single(_explorer.Databases);
        _connections.Add(new FakeSession("another.fdb").WithObjects(DatabaseObjectType.Table, "Orders"));
        var command = _explorer.SearchMetadataCommand;
        Assert.True(command.CanExecute(target));

        var closed = false;
        _dialogs.MetadataSearchHandler = search =>
        {
            search.CloseRequested += (_, _) => closed = true;
            search.SearchText = "Orders";
            search.SearchCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            search.SelectedMatch = Assert.Single(search.Results);
            search.RevealCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        };
        command.Execute(target);

        Assert.True(closed);
        var selected = Assert.IsType<ObjectNode>(_explorer.SelectedNode);
        Assert.Same(target, selected.Database);
        Assert.Equal("Orders", selected.Name);
        Assert.True(selected.IsSelected);
        Assert.True(_explorer.IsVisible);
        Assert.Equal(1, browsing.OpenAnotherCalls);
        _connections.Disconnect(active);
        Assert.False(command.CanExecute(target));
    }

    [Fact]
    public void Disconnecting_KeepsSqlEditorsOpen_AndRunWaits()
    {
        _connections.Add(new FakeSession());
        _commands["sql.new"].Execute(null);
        var editor = (SqlEditorViewModel)_shell.ActiveDocument!;

        _connections.Disconnect(_connections.Connections.Single());

        Assert.Contains(editor, _shell.Documents);
        Assert.False(_commands["sql.run"].CanExecute(null));

        _connections.Add(new FakeSession());
        Assert.True(_commands["sql.run"].CanExecute(null));
    }

    [Fact]
    public void ClosingAChangedSqlEditor_Asks()
    {
        _connections.Add(new FakeSession());
        _commands["sql.new"].Execute(null);
        var editor = (SqlEditorViewModel)_shell.ActiveDocument!;
        editor.Text = "select 1";

        _dialogs.ConfirmAnswer = false;
        editor.CloseCommand.Execute(null);
        Assert.Contains(editor, _shell.Documents);
        Assert.Equal("Close SQL 1 and discard the changes that were not saved?", Assert.Single(_dialogs.ConfirmMessages));

        _dialogs.ConfirmAnswer = true;
        editor.CloseCommand.Execute(null);
        Assert.DoesNotContain(editor, _shell.Documents);
    }

    [Fact]
    public void OpenSqlFile_OpensItOnTheSelectedDatabase_AndReusesItsTab()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"firestudio-open-{Guid.NewGuid():N}.sql");
        System.IO.File.WriteAllText(path, "select 1 from rdb$database;");
        try
        {
            Assert.False(_commands["file.open"].CanExecute(null));
            _connections.Add(new FakeSession());
            _dialogs.FileToOpen = path;

            _commands["file.open"].Execute(null);
            _commands["view.welcome"].Execute(null);
            _commands["file.open"].Execute(null);

            var editor = Assert.Single(_shell.Documents.OfType<SqlEditorViewModel>());
            Assert.Same(editor, _shell.ActiveDocument);
            Assert.Equal("select 1 from rdb$database;", editor.Text);
            Assert.Equal($"{System.IO.Path.GetFileName(path)} (employee.fdb)", editor.Title);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Fact]
    public async Task RunScriptFileCommand_DetectsEncodingWithoutExecuting_AndStreamsOnRun()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"firestudio-run-{Guid.NewGuid():N}.sql");
        const string sql = "insert into t values ('café')";
        await System.IO.File.WriteAllTextAsync(path, sql + ";", System.Text.Encoding.Unicode, TestContext.Current.CancellationToken);
        try
        {
            var session = new FakeSession();
            _connections.Add(new FakeSession { Another = session });
            _dialogs.FileToOpen = path;
            Assert.True(_commands["sql.runScriptFile"].CanExecute(null));

            await _shell.RunScriptFileCommand.ExecuteAsync(null);

            var document = Assert.IsType<SqlEditorViewModel>(_shell.ActiveDocument);
            Assert.True(document.IsFileRun);
            Assert.Equal(path, document.RunFilePath);
            Assert.Equal("utf-16", document.RunFileEncoding);
            Assert.Equal(ScriptOnError.Stop, document.ScriptOnError);
            Assert.Empty(document.Text);
            Assert.Empty(session.ExecutedSql);
            Assert.False(_commands["file.save"].CanExecute(null));

            document.ScriptMode = ScriptMode.EachStatement;
            await document.RunScriptCommand.ExecuteAsync(null);
            Assert.Equal(new[] { sql }, session.ExecutedSql);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task RunScriptFile_ContinueAppendsOnlyToVerifiedOutput(bool changeOutput, bool changeSource)
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"firestudio-resume-{Guid.NewGuid():N}.sql");
        var output = System.IO.Path.ChangeExtension(path, ".csv");
        var token = TestContext.Current.CancellationToken;
        var source = $"output '{output.Replace("'", "''")}'; select 1; select 2;";
        await System.IO.File.WriteAllTextAsync(path, source, token);
        try
        {
            var canReadSecond = false;
            var session = new FakeSession
            {
                Query = (sql, _) => sql == "select 2" && !canReadSecond
                    ? throw new CoreException("Second result unavailable", CoreErrorKind.Database)
                    : new QueryResultData
                    {
                        Columns = [new ResultColumn { Name = "N" }],
                        Rows = [[sql == "select 1" ? 1 : 2]],
                    },
            };
            _connections.Add(new FakeSession { Another = session });
            _dialogs.FileToOpen = path;
            await _shell.RunScriptFileCommand.ExecuteAsync(null);
            var document = Assert.IsType<SqlEditorViewModel>(_shell.ActiveDocument);
            document.ScriptMode = ScriptMode.EachStatement;
            await document.RunScriptCommand.ExecuteAsync(null);

            Assert.True(document.CanContinue);
            Assert.Equal(new[] { "N", "1" }, await System.IO.File.ReadAllLinesAsync(output, token));
            if (changeOutput)
            {
                var oldOutput = await System.IO.File.ReadAllTextAsync(output, token);
                await System.IO.File.WriteAllTextAsync(output, oldOutput.Replace('1', '9'), token);
            }
            if (changeSource)
                await System.IO.File.WriteAllTextAsync(path, source.Replace("select 1", "select 9"), token);

            canReadSecond = true;
            await document.ContinueCommand.ExecuteAsync(null);

            if (changeOutput || changeSource)
            {
                Assert.Contains("changed", document.ErrorMessage);
                // The refused Continue must not leave the document stuck in a run.
                Assert.False(document.IsRunning);
                Assert.True(document.RunScriptCommand.CanExecute(null));
                Assert.Equal(new[] { "select 1", "select 2" }, session.ExecutedSql);
                Assert.Equal(new[] { "N", changeOutput ? "9" : "1" }, await System.IO.File.ReadAllLinesAsync(output, token));
            }
            else
            {
                Assert.Equal(new[] { "select 1", "select 2", "select 2" }, session.ExecutedSql);
                Assert.Equal(new[] { "N", "1", "N", "2" }, await System.IO.File.ReadAllLinesAsync(output, token));
            }
        }
        finally
        {
            System.IO.File.Delete(path);
            System.IO.File.Delete(output);
        }
    }

    [Fact]
    public void Save_SavesTheActiveSqlEditor()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"firestudio-save-{Guid.NewGuid():N}.sql");
        try
        {
            _connections.Add(new FakeSession());
            Assert.False(_commands["file.save"].CanExecute(null));
            _commands["sql.new"].Execute(null);
            var editor = (SqlEditorViewModel)_shell.ActiveDocument!;
            editor.Text = "select 2 from rdb$database";
            _dialogs.FileToSave = path;

            Assert.True(_commands["file.save"].CanExecute(null));
            _commands["file.save"].Execute(null);

            Assert.Equal("select 2 from rdb$database", System.IO.File.ReadAllText(path));
            Assert.False(editor.HasChanges);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Fact]
    public async Task ConfirmExit_DoesNotAskAboutSqlText_WhenTheSessionIsRestored()
    {
        _temp.Settings.Update(s => s with { StartupBehavior = StartupBehavior.RestoreLastSession });
        _connections.Add(new FakeSession());
        _commands["sql.new"].Execute(null);
        ((SqlEditorViewModel)_shell.ActiveDocument!).Text = "select 1";

        Assert.True(await _shell.ConfirmExitAsync());

        Assert.Empty(_dialogs.ConfirmMessages);
    }

    [Fact]
    public async Task ConfirmExit_WithShowLauncher_AsksAboutUnsavedSqlTab()
    {
        Assert.Equal(StartupBehavior.ShowLauncher, _temp.Settings.Current.StartupBehavior);
        _connections.Add(new FakeSession());
        _commands["sql.new"].Execute(null);
        ((SqlEditorViewModel)_shell.ActiveDocument!).Text = "select 1";

        _dialogs.ConfirmAnswer = false;
        Assert.False(await _shell.ConfirmExitAsync());
        Assert.Equal([FireStudio.App.Resources.Strings.Exit_UnsavedTabsPrompt], _dialogs.ConfirmMessages);

        _dialogs.ConfirmAnswer = true;
        Assert.True(await _shell.ConfirmExitAsync());
    }

    [Fact]
    public async Task ConfirmExit_WithShowLauncher_AsksAboutQueryBuilderWithTables()
    {
        Assert.Equal(StartupBehavior.ShowLauncher, _temp.Settings.Current.StartupBehavior);
        _connections.Add(ShopSession());
        _commands["query.newBuilder"].Execute(null);
        await ((QueryBuilderViewModel)_shell.ActiveDocument!).AddTableAsync("CUSTOMERS", 40, 60);

        _dialogs.ConfirmAnswer = false;
        Assert.False(await _shell.ConfirmExitAsync());
        Assert.Equal([FireStudio.App.Resources.Strings.Exit_UnsavedTabsPrompt], _dialogs.ConfirmMessages);

        _dialogs.ConfirmAnswer = true;
        Assert.True(await _shell.ConfirmExitAsync());
    }

    [Fact]
    public async Task ConfirmExit_WithShowLauncher_DoesNotAskAboutUnchangedSqlTabOrFileRun()
    {
        Assert.Equal(StartupBehavior.ShowLauncher, _temp.Settings.Current.StartupBehavior);
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"firestudio-exit-{Guid.NewGuid():N}.sql");
        await System.IO.File.WriteAllTextAsync(path, "select 1 from rdb$database;", TestContext.Current.CancellationToken);
        try
        {
            _connections.Add(new FakeSession { Another = new FakeSession() });
            _commands["sql.new"].Execute(null);
            _dialogs.FileToOpen = path;
            await _shell.RunScriptFileCommand.ExecuteAsync(null);
            var fileRun = Assert.IsType<SqlEditorViewModel>(_shell.ActiveDocument);
            Assert.True(fileRun.IsFileRun);

            Assert.True(await _shell.ConfirmExitAsync());
            Assert.Empty(_dialogs.ConfirmMessages);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    // A SQL tab on a new connection, with auto-commit off and a statement run in its transaction.
    private async Task<(SqlEditorViewModel Editor, FakeSession EditorSession, ActiveConnection Connection)> TabInATransactionAsync(string database = "employee.fdb")
    {
        var editorSession = new FakeSession(database);
        var connection = _connections.Add(new FakeSession(database) { Another = editorSession });
        _explorer.SelectedDatabase = _explorer.Databases.Single(node => node.Active == connection);
        _commands["sql.new"].Execute(null);
        var editor = (SqlEditorViewModel)_shell.ActiveDocument!;
        editor.AutoCommit = false;
        editor.Text = "insert into t values (1)";
        await editor.RunCommand.ExecuteAsync(null);
        Assert.True(editor.IsInTransaction);
        // The tab's text is not saved: that question comes after the transaction's, and is answered yes.
        _dialogs.ConfirmAnswer = true;
        return (editor, editorSession, connection);
    }

    [Fact]
    public async Task ClosingASqlTabWithAnOpenTransaction_AsksToCommitOrRollBack()
    {
        var (editor, editorSession, _) = await TabInATransactionAsync();

        editor.CloseCommand.Execute(null);
        Assert.Contains(editor, _shell.Documents);
        Assert.Equal(["Commit", "Roll Back"], _dialogs.Chosen.Single().Choices);
        Assert.False(editorSession.LastTransaction!.RolledBack);

        _dialogs.ChooseAnswers.Enqueue("Roll Back");
        await _shell.CloseDocumentAsync(editor);
        Assert.DoesNotContain(editor, _shell.Documents);
        Assert.True(editorSession.LastTransaction.RolledBack);
    }

    [Fact]
    public async Task ClosingASqlTabWithAnOpenTransaction_CanCommitIt()
    {
        var (editor, editorSession, _) = await TabInATransactionAsync();
        _dialogs.ChooseAnswers.Enqueue("Commit");

        await _shell.CloseDocumentAsync(editor);

        Assert.DoesNotContain(editor, _shell.Documents);
        Assert.True(editorSession.LastTransaction!.Committed);
    }

    [Fact]
    public async Task ConfirmExit_WithOpenTransactions_AsksOnceForAllOfThem()
    {
        var (first, firstSession, _) = await TabInATransactionAsync("a.fdb");
        var (second, secondSession, _) = await TabInATransactionAsync("b.fdb");

        Assert.False(await _shell.ConfirmExitAsync());
        var question = Assert.Single(_dialogs.Chosen);
        Assert.Equal(["Commit All", "Roll Back All"], question.Choices);
        Assert.Contains(first.Name, question.Message);

        _dialogs.ChooseAnswers.Enqueue("Commit All");
        Assert.True(await _shell.ConfirmExitAsync());
        Assert.True(firstSession.LastTransaction!.Committed);
        Assert.True(secondSession.LastTransaction!.Committed);
    }

    [Fact]
    public async Task ConfirmExit_ACommitThatFails_StaysOpenOnThatTab()
    {
        var (editor, editorSession, _) = await TabInATransactionAsync();
        editorSession.LastTransaction!.CommitFailure = new CoreException("deadlock", CoreErrorKind.Database);
        _shell.ActiveDocument = _shell.Documents.First();
        _dialogs.ChooseAnswers.Enqueue("Commit All");

        Assert.False(await _shell.ConfirmExitAsync());

        Assert.Same(editor, _shell.ActiveDocument);
        Assert.Equal("deadlock", editor.ErrorMessage);
    }

    [Fact]
    public async Task Disconnecting_ADatabaseWithAnOpenTransaction_AsksFirst()
    {
        var (editor, editorSession, connection) = await TabInATransactionAsync();
        var node = _explorer.Databases.Single(n => n.Active == connection);

        await _explorer.DisconnectCommand.ExecuteAsync(node);
        Assert.Contains(connection, _connections.Connections);

        _dialogs.ChooseAnswers.Enqueue("Roll Back All");
        await _explorer.DisconnectCommand.ExecuteAsync(node);
        Assert.DoesNotContain(connection, _connections.Connections);
        Assert.True(editorSession.LastTransaction!.RolledBack);
        Assert.False(editor.IsInTransaction);
    }

    private async Task<(TableDataViewModel Table, ActiveConnection Connection)> OpenEditableTableAsync(bool edit = true)
    {
        var session = new FakeSession();
        session.PrimaryKeys["CUSTOMERS"] = ["ID"];
        session.Query = (_, _) => new QueryResultData
        {
            Columns =
            [
                new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer },
                new ResultColumn { Name = "NAME", TypeName = "VARCHAR", Kind = ResultColumnKind.Text },
            ],
            Rows = [[1L, "Ann"]],
            Truncated = false,
        };
        var connection = _connections.Add(session);
        var table = new TableDataViewModel(connection, "employee.fdb", "CUSTOMERS", _dialogs);
        await table.LoadAsync();
        if (edit)
            table.Rows[0][1] = "Anna";
        _shell.OpenDocument(table);
        return (table, connection);
    }

    [Fact]
    public async Task Disconnecting_WithUnsavedTableEdits_AsksFirst_AndRespectsChoice()
    {
        var (table, connection) = await OpenEditableTableAsync(edit: true);
        var node = _explorer.Databases.Single(n => n.Active == connection);

        _dialogs.ConfirmAnswer = false;
        await _explorer.DisconnectCommand.ExecuteAsync(node);
        Assert.Contains(connection, _connections.Connections);
        Assert.Contains(table, _shell.Documents);
        Assert.Equal("Anna", table.Rows[0][1]);
        Assert.Equal([FireStudio.App.Resources.Strings.Disconnect_DiscardPrompt], _dialogs.ConfirmMessages);

        _dialogs.ConfirmAnswer = true;
        await _explorer.DisconnectCommand.ExecuteAsync(node);
        Assert.DoesNotContain(connection, _connections.Connections);
        Assert.DoesNotContain(table, _shell.Documents);
    }

    [Theory]
    [InlineData("drop table CUSTOMERS", true)]
    [InlineData("alter table CUSTOMERS drop CITY", true)]
    [InlineData("alter table CUSTOMERS alter column NAME type varchar(100)", true)]
    [InlineData("alter table CUSTOMERS add NOTE varchar(50)", false)]
    [InlineData("comment on table CUSTOMERS is 'Customers'", false)]
    public void HasDestructiveObjectStatement_MatchesDropAndAlterType(string sql, bool expected) =>
        Assert.Equal(expected, ShellViewModel.HasDestructiveObjectStatement([sql]));

    [Fact]
    public async Task ObjectEditor_OnProduction_AsksBeforeApplying_AndRequiresTypedNameForDestructiveDdl()
    {
        var session = new FakeSession();
        session.Definitions["SEQ_ORDER"] = new GeneratorDefinition
        {
            Name = "SEQ_ORDER",
            InitialValue = 0,
            Increment = 1,
            Description = "",
            CurrentValue = 10,
        };
        var connection = _connections.Add(session, savedConnectionId: null, isProduction: true);
        var node = _explorer.Databases.Single(n => n.Active == connection);
        var editor = (GeneratorEditorViewModel)(await _shell.ShowEditorAsync(node, DatabaseObjectType.Generator, "SEQ_ORDER"))!;
        Assert.NotNull(editor.ConfirmApply);

        editor.Description = "Order sequence";
        _dialogs.ConfirmAnswer = false;
        await editor.ApplyCommand.ExecuteAsync(null);
        Assert.Single(_dialogs.ConfirmMessages);
        Assert.Empty(session.Transactions);

        _dialogs.ConfirmAnswer = true;
        await editor.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(2, _dialogs.ConfirmMessages.Count);
        Assert.True(session.LastTransaction!.Committed);

        // Destructive DDL triggers ConfirmTyped expecting the object name.
        Assert.False(editor.ConfirmApply!(["alter table ORDERS drop NOTES"]));
        var typed = Assert.Single(_dialogs.ConfirmedTyped);
        Assert.Equal("SEQ_ORDER", typed.Expected);

        _dialogs.ConfirmTypedInputs.Enqueue("SEQ_ORDER");
        Assert.True(editor.ConfirmApply!(["alter table ORDERS drop NOTES"]));
    }

    [Fact]
    public async Task DropTable_OnProduction_RequiresTypedTableName()
    {
        var session = new FakeSession();
        var connection = _connections.Add(session, savedConnectionId: null, isProduction: true);
        var node = _explorer.Databases.Single(n => n.Active == connection);

        // Cancelled typed prompt: nothing is dropped and Choose is never reached.
        _dialogs.ConfirmTypedInputs.Enqueue("wrong");
        await _shell.DropObjectAsync(node, DatabaseObjectType.Table, "CUSTOMERS");
        Assert.Single(_dialogs.ConfirmedTyped);
        Assert.Equal("CUSTOMERS", _dialogs.ConfirmedTyped[0].Expected);
        Assert.Empty(_dialogs.Chosen);
        Assert.Empty(session.ExecutedSql);

        // Matching typed name + Drop choice: executes drop.
        _dialogs.ConfirmTypedInputs.Enqueue("CUSTOMERS");
        _dialogs.ChooseAnswers.Enqueue("Drop");
        await _shell.DropObjectAsync(node, DatabaseObjectType.Table, "CUSTOMERS");
        Assert.Equal(2, _dialogs.ConfirmedTyped.Count);
        Assert.Contains(session.LastTransaction!.ExecutedSql, sql => sql.Contains("drop table \"CUSTOMERS\"", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task DropTable_OnNonProduction_DoesNotRequireTypedTableName()
    {
        var session = new FakeSession();
        var connection = _connections.Add(session, savedConnectionId: null, isProduction: false);
        var node = _explorer.Databases.Single(n => n.Active == connection);
        _dialogs.ChooseAnswers.Enqueue("Drop");

        await _shell.DropObjectAsync(node, DatabaseObjectType.Table, "CUSTOMERS");

        Assert.Empty(_dialogs.ConfirmedTyped);
        Assert.Contains(session.LastTransaction!.ExecutedSql, sql => sql.Contains("drop table \"CUSTOMERS\"", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CloseDocument_WhileSqlTabIsRunning_AsksBeforeStopping()
    {
        var editorSession = new FakeSession();
        var pending = new TaskCompletionSource<QueryResultData>(TaskCreationOptions.RunContinuationsAsynchronously);
        editorSession.Pending = pending;
        editorSession.TransactionPending = pending;
        _connections.Add(new FakeSession { Another = editorSession });
        _commands["sql.new"].Execute(null);
        var editor = (SqlEditorViewModel)_shell.ActiveDocument!;
        editor.Text = "select 1 from rdb$database";
        var runTask = editor.RunCommand.ExecuteAsync(null);
        await Task.Delay(30, TestContext.Current.CancellationToken);
        Assert.True(editor.IsRunning);

        _dialogs.ConfirmAnswer = false;
        await _shell.CloseDocumentAsync(editor);
        Assert.True(editor.IsRunning);
        Assert.Contains(editor, _shell.Documents);
        Assert.Equal(0, editorSession.CancelledCount + (editorSession.LastTransaction?.CancelledCount ?? 0));

        _dialogs.ConfirmAnswer = true;
        await _shell.CloseDocumentAsync(editor);
        await runTask;
        Assert.False(editor.IsRunning);
        Assert.DoesNotContain(editor, _shell.Documents);
        Assert.Equal(1, editorSession.CancelledCount + (editorSession.LastTransaction?.CancelledCount ?? 0));
    }

    [Fact]
    public async Task ConfirmExit_WhileSqlTabIsRunning_AsksBeforeStopping()
    {
        _temp.Settings.Update(s => s with { StartupBehavior = StartupBehavior.RestoreLastSession });
        var editorSession = new FakeSession();
        var pending = new TaskCompletionSource<QueryResultData>(TaskCreationOptions.RunContinuationsAsynchronously);
        editorSession.Pending = pending;
        editorSession.TransactionPending = pending;
        _connections.Add(new FakeSession { Another = editorSession });
        _commands["sql.new"].Execute(null);
        var editor = (SqlEditorViewModel)_shell.ActiveDocument!;
        editor.Text = "select 1 from rdb$database";
        var runTask = editor.RunCommand.ExecuteAsync(null);
        await Task.Delay(30, TestContext.Current.CancellationToken);
        Assert.True(editor.IsRunning);

        _dialogs.ConfirmAnswer = false;
        Assert.False(await _shell.ConfirmExitAsync());
        Assert.True(editor.IsRunning);
        Assert.Equal(0, editorSession.CancelledCount + (editorSession.LastTransaction?.CancelledCount ?? 0));

        _dialogs.ConfirmAnswer = true;
        Assert.True(await _shell.ConfirmExitAsync());
        await runTask;
        Assert.False(editor.IsRunning);
        Assert.Equal(1, editorSession.CancelledCount + (editorSession.LastTransaction?.CancelledCount ?? 0));
    }

    [Fact]
    public async Task Disconnecting_WithNoUnsavedWork_DoesNotAsk()
    {
        var (table, connection) = await OpenEditableTableAsync(edit: false);
        var node = _explorer.Databases.Single(n => n.Active == connection);

        await _explorer.DisconnectCommand.ExecuteAsync(node);

        Assert.DoesNotContain(connection, _connections.Connections);
        Assert.DoesNotContain(table, _shell.Documents);
        Assert.Empty(_dialogs.ConfirmMessages);
    }

    [Fact]
    public async Task DisconnectForMaintenance_WithUnsavedTableEdits_AsksOnceAndRespectsChoice()
    {
        var (table, connection) = await OpenEditableTableAsync(edit: true);

        _dialogs.ConfirmAnswer = false;
        Assert.False(await _shell.DisconnectForMaintenanceAsync(connection));
        Assert.Single(_dialogs.ConfirmMessages);
        Assert.Equal(FireStudio.App.Resources.Strings.Disconnect_DiscardPrompt, _dialogs.ConfirmMessages[0]);
        Assert.Contains(connection, _connections.Connections);
        Assert.Contains(table, _shell.Documents);
        Assert.Equal("Anna", table.Rows[0][1]);

        _dialogs.ConfirmMessages.Clear();
        _dialogs.ConfirmAnswer = true;
        Assert.True(await _shell.DisconnectForMaintenanceAsync(connection));
        Assert.Single(_dialogs.ConfirmMessages);
        Assert.DoesNotContain(connection, _connections.Connections);
        Assert.DoesNotContain(table, _shell.Documents);
    }

    // ---- Session ----

    [Fact]
    public void SqlTabs_ComeBackAfterARestart_WithTheirTextAndTheActiveTab()
    {
        var connection = _connections.Add(new FakeSession());
        _explorer.SelectedDatabase = _explorer.Databases.Single(node => node.Active == connection);
        _commands["sql.new"].Execute(null);
        ((SqlEditorViewModel)_shell.ActiveDocument!).Text = "select 1";
        _commands["sql.new"].Execute(null);
        var second = (SqlEditorViewModel)_shell.ActiveDocument!;
        second.Text = "select 2";
        _shell.ActiveDocument = _shell.Documents.OfType<SqlEditorViewModel>().First();

        _shell.SaveSession();
        var restarted = NewShell(new CommandRegistry(), restoreSession: true);

        var tabs = restarted.Documents.OfType<SqlEditorViewModel>().ToList();
        Assert.Equal(["select 1", "select 2"], tabs.Select(tab => tab.Text));
        Assert.Equal(["SQL 1", "SQL 2"], tabs.Select(tab => tab.Name));
        Assert.Same(tabs[0], restarted.ActiveDocument);
        Assert.All(tabs, tab => Assert.NotNull(tab.DatabaseChoices));
    }

    [Fact]
    public void ARestartedSession_NumbersNewTabsAfterTheRestoredOnes()
    {
        var state = new SqlTabState { Number = 7, Target = new SqlEditorTarget(null, "localhost", 3050, "C:/data/employee.fdb", "SYSDBA", "employee.fdb") };
        _temp.Session.Save([state]);
        var commands = new CommandRegistry();
        var restarted = NewShell(commands, restoreSession: true);
        var connection = _connections.Add(new FakeSession());
        _explorer.SelectedDatabase = _explorer.Databases.Single(node => node.Active == connection);

        commands["sql.new"].Execute(null);

        Assert.Equal(8, ((SqlEditorViewModel)restarted.ActiveDocument!).Number);
        Assert.Same(connection, restarted.Documents.OfType<SqlEditorViewModel>().First().Connection);
    }

    [Fact]
    public async Task AClosedTab_IsNotRestored()
    {
        _connections.Add(new FakeSession());
        _commands["sql.new"].Execute(null);
        var editor = (SqlEditorViewModel)_shell.ActiveDocument!;

        await _shell.CloseDocumentAsync(editor);
        _shell.SaveSession();

        Assert.Empty(_temp.Session.Load());
    }

    [Fact]
    public void SessionChanged_IsRaised_WhenTabsOrTheirTextChange()
    {
        _connections.Add(new FakeSession());
        var changes = 0;
        _shell.SessionChanged += (_, _) => changes++;

        _commands["sql.new"].Execute(null);
        var afterOpen = changes;
        ((SqlEditorViewModel)_shell.ActiveDocument!).Text = "select 1";

        Assert.True(afterOpen > 0);
        Assert.True(changes > afterOpen);
    }

    [Fact]
    public async Task ADatabaseChoice_ListsTheExplorersDatabases_AndConnectsASavedOne()
    {
        var saved = new SavedConnection { Name = "Sales", Database = "C:/data/sales.fdb", ProtectedPassword = "protected:masterkey" };
        _temp.Saved.Add(saved);
        var connection = _connections.Add(new FakeSession());
        _explorer.SelectedDatabase = _explorer.Databases.Single(node => node.Active == connection);
        _commands["sql.new"].Execute(null);
        var editor = (SqlEditorViewModel)_shell.ActiveDocument!;

        var choices = editor.DatabaseChoices!();
        Assert.Equal(["Sales", "employee.fdb"], choices.Select(choice => choice.Name).Order(StringComparer.Ordinal));
        Assert.True(choices.Single(choice => choice.Name == "employee.fdb").IsCurrent);
        Assert.False(choices.Single(choice => choice.Name == "Sales").IsConnected);

        await editor.MoveToCommand.ExecuteAsync(choices.Single(choice => choice.Name == "Sales"));

        Assert.Equal("Sales", editor.DatabaseName);
        Assert.Equal(saved.Id, editor.Connection!.SavedConnectionId);
    }

    // ---- Query history ----

    private async Task<SqlEditorViewModel> RunInNewTabAsync(string sql)
    {
        var connection = _connections.Add(new FakeSession());
        _explorer.SelectedDatabase = _explorer.Databases.Single(node => node.Active == connection);
        _commands["sql.new"].Execute(null);
        var editor = (SqlEditorViewModel)_shell.ActiveDocument!;
        editor.Text = sql;
        await editor.RunCommand.ExecuteAsync(null);
        return editor;
    }

    [Fact]
    public async Task RunningAStatement_AddsItToTheQueryHistory()
    {
        await RunInNewTabAsync("select 1 from rdb$database");

        var entry = Assert.Single(_temp.History.Shown);
        Assert.Equal("select 1 from rdb$database", entry.Sql);
        Assert.Contains(_temp.History, _shell.Tools);
    }

    [Fact]
    public void ViewHistory_ShowsThePanel_WithCtrlAltH()
    {
        var command = _commands["view.history"];
        Assert.Equal("Ctrl+Alt+H", command.GestureText);
        Assert.False(_temp.History.IsVisible);

        command.Execute(null);

        Assert.True(_temp.History.IsVisible);
    }

    [Fact]
    public async Task TheHistory_FollowsTheActiveTabsDatabase()
    {
        var editor = await RunInNewTabAsync("select 1 from rdb$database");

        Assert.Equal(editor.Target, _temp.History.CurrentTarget);
        _shell.ActiveDocument = null;
        Assert.Null(_temp.History.CurrentTarget);
    }

    [Fact]
    public async Task InsertFromHistory_PutsTheSqlAtTheActiveTabsCaret()
    {
        var editor = await RunInNewTabAsync("select 1 from rdb$database");
        editor.Text = "-- before\n";
        editor.CaretOffset = editor.Text.Length;

        _temp.History.InsertCommand.Execute(_temp.History.Shown[0]);

        Assert.Equal("-- before\nselect 1 from rdb$database", editor.Text);
        Assert.Equal(editor.Text.Length, editor.CaretOffset);
    }

    [Fact]
    public async Task OpenFromHistory_OpensANewTabOnItsDatabase()
    {
        var editor = await RunInNewTabAsync("select 1 from rdb$database");

        _temp.History.OpenCommand.Execute(_temp.History.Shown[0]);

        var opened = (SqlEditorViewModel)_shell.ActiveDocument!;
        Assert.NotSame(editor, opened);
        Assert.Equal("select 1 from rdb$database", opened.Text);
        Assert.Same(editor.Connection, opened.Connection);
        Assert.Equal(2, opened.Number);
    }

    [Fact]
    public void SqlTabs_CheckAsYouType_AsPreferencesSay_IncludingTabsAlreadyOpen()
    {
        _connections.Add(new FakeSession("C:/data/a.fdb"));
        _commands["sql.new"].Execute(null);
        var first = (SqlEditorViewModel)_shell.ActiveDocument!;
        Assert.True(first.CheckAsYouType);

        _temp.Settings.Update(settings => settings with { CheckSqlAsYouType = false });
        _commands["sql.new"].Execute(null);
        var second = (SqlEditorViewModel)_shell.ActiveDocument!;

        Assert.False(first.CheckAsYouType);
        Assert.False(second.CheckAsYouType);
    }

    [Fact]
    public void SqlTabs_SuggestCompletions_AsPreferencesSay_IncludingTabsAlreadyOpen()
    {
        _connections.Add(new FakeSession("C:/data/a.fdb"));
        _commands["sql.new"].Execute(null);
        var first = (SqlEditorViewModel)_shell.ActiveDocument!;
        Assert.True(first.SuggestCompletions);

        _temp.Settings.Update(settings => settings with { SuggestCompletions = false });
        _commands["sql.new"].Execute(null);
        var second = (SqlEditorViewModel)_shell.ActiveDocument!;

        Assert.False(first.SuggestCompletions);
        Assert.False(second.SuggestCompletions);
    }

    [Fact]
    public void SqlTabs_LineNumbersAndWrapping_AsPreferencesSay_IncludingTabsAlreadyOpen()
    {
        _connections.Add(new FakeSession("C:/data/a.fdb"));
        _commands["sql.new"].Execute(null);
        var first = (SqlEditorViewModel)_shell.ActiveDocument!;
        Assert.True(first.ShowLineNumbers);
        Assert.False(first.WordWrap);

        _temp.Settings.Update(settings => settings with { EditorShowLineNumbers = false, EditorWordWrap = true });
        _commands["sql.new"].Execute(null);
        var second = (SqlEditorViewModel)_shell.ActiveDocument!;

        Assert.False(first.ShowLineNumbers);
        Assert.True(first.WordWrap);
        Assert.False(second.ShowLineNumbers);
        Assert.True(second.WordWrap);
    }

    [Fact]
    public void SqlTabs_UseTheFontSizeFromPreferences_EachZoomingFromIt()
    {
        _connections.Add(new FakeSession("C:/data/a.fdb"));
        _commands["sql.new"].Execute(null);
        var first = (SqlEditorViewModel)_shell.ActiveDocument!;
        first.Zoom = 1.5;

        _temp.Settings.Update(settings => settings with { EditorFontSize = 16 });
        _commands["sql.new"].Execute(null);
        var second = (SqlEditorViewModel)_shell.ActiveDocument!;

        Assert.Equal(24, first.EditorFontSize);
        Assert.Equal(16, second.EditorFontSize);
    }

    [Fact]
    public void ATabsZoom_ComesBackAfterARestart()
    {
        _connections.Add(new FakeSession("C:/data/a.fdb"));
        _commands["sql.new"].Execute(null);
        ((SqlEditorViewModel)_shell.ActiveDocument!).Zoom = 1.3;

        _shell.SaveSession();
        var restarted = NewShell(new CommandRegistry(), restoreSession: true);

        Assert.Equal(1.3, restarted.Documents.OfType<SqlEditorViewModel>().Single().Zoom);
    }

    [Fact]
    public void Format_IsOnTheQueryMenu_WithCtrlShiftF_AndFormatsTheActiveTab()
    {
        var command = _commands["sql.format"];
        Assert.Equal((System.Windows.Input.Key.F, System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift),
            (command.Gesture!.Key, command.Gesture.Modifiers));
        Assert.False(command.CanExecute(null));

        _connections.Add(new FakeSession("C:/data/a.fdb"));
        _commands["sql.new"].Execute(null);
        var editor = (SqlEditorViewModel)_shell.ActiveDocument!;
        editor.Text = "select a from t";
        command.Execute(null);

        Assert.Equal("SELECT a\nFROM t", editor.Text);
    }

    [Fact]
    public void Preferences_OpenWithCtrlComma_OnTheToolsMenu()
    {
        var command = _commands["tools.preferences"];
        Assert.Equal((System.Windows.Input.Key.OemComma, System.Windows.Input.ModifierKeys.Control), (command.Gesture!.Key, command.Gesture.Modifiers));

        command.Execute(null);

        Assert.Single(_dialogs.PreferencesShown);
    }

    [Fact]
    public async Task ClosingTheLastSqlTabOnADatabase_ClosesItsCheckerConnection()
    {
        var checkerSession = new FakeSession();
        var connection = _connections.Add(new FakeSession("C:/data/a.fdb") { Another = checkerSession });
        _commands["sql.new"].Execute(null);
        var first = (SqlEditorViewModel)_shell.ActiveDocument!;
        _commands["sql.new"].Execute(null);
        var second = (SqlEditorViewModel)_shell.ActiveDocument!;
        await connection.Checker.CheckAsync("select 1 from rdb$database", TestContext.Current.CancellationToken);

        await _shell.CloseDocumentAsync(first);
        await connection.Checker.WhenClosed;
        Assert.Equal(0, checkerSession.DisposeCount);

        await _shell.CloseDocumentAsync(second);
        await connection.Checker.WhenClosed;
        Assert.Equal(1, checkerSession.DisposeCount);
    }

    [Fact]
    public async Task StatusBar_ReflectsActiveConnectionAndOpenTransaction()
    {
        Assert.False(_shell.HasActiveConnection);
        Assert.Equal("Ready", _shell.StatusText);
        Assert.False(_shell.IsActiveTransactionOpen);

        var connection = _connections.Add(new FakeSession("C:/data/a.fdb"));

        Assert.True(_shell.HasActiveConnection);
        Assert.Contains("a.fdb", _shell.StatusText);
        Assert.Contains("ODS 13.1", _shell.StatusText);

        _commands["sql.new"].Execute(null);
        var editor = (SqlEditorViewModel)_shell.ActiveDocument!;
        editor.AutoCommit = false;
        Assert.False(_shell.IsActiveTransactionOpen);

        editor.Text = "select 1 from rdb$database";
        await editor.RunCommand.ExecuteAsync(null);
        Assert.True(_shell.IsActiveTransactionOpen);

        await editor.CommitCommand.ExecuteAsync(null);
        Assert.False(_shell.IsActiveTransactionOpen);

        _connections.Disconnect(connection);
        Assert.False(_shell.HasActiveConnection);
        Assert.Equal("Ready", _shell.StatusText);
    }

    [Fact]
    public void Welcome_OpenLocalFile_PrefillsLocalDialogAndOpensConnection()
    {
        _dialogs.FileToOpen = @"C:\Data\sample.fdb";
        _dialogs.ConnectResult = new ConnectResult(new FakeSession(@"C:\Data\sample.fdb"), SavedAs: null);
        var welcome = _shell.Welcome;

        welcome.OpenLocalFileCommand.Execute(null);

        var prefill = Assert.Single(_dialogs.ConnectDialogPrefills);
        Assert.True(prefill?.IsLocal);
        Assert.Equal(@"C:\Data\sample.fdb", prefill?.Database);
        Assert.Single(_connections.Connections);
        Assert.True(_explorer.IsVisible);
    }

    [Fact]
    public async Task Welcome_OpenSaved_ConnectsAndShowsExplorer()
    {
        var saved = TestData.Saved() with { ProtectedPassword = "protected:secret" };
        _temp.Saved.Add(saved);
        var welcome = _shell.Welcome;

        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)welcome.OpenSavedCommand).ExecuteAsync(saved);

        Assert.Single(_connections.Connections);
        Assert.Equal(saved.Id, _connections.Connections[0].SavedConnectionId);
        Assert.True(_explorer.IsVisible);
    }

    // ---- Script executive shell integration ----

    [Fact]
    public void ScriptCommands_AreRegisteredWithExpectedGestures_AndFollowActiveSqlTab()
    {
        var runScript = _commands["sql.runScript"];
        var runFromCaret = _commands["sql.runFromCaret"];
        var continueScript = _commands["sql.continueScript"];

        Assert.Equal((System.Windows.Input.Key.F5, System.Windows.Input.ModifierKeys.None), (runScript.Gesture!.Key, runScript.Gesture.Modifiers));
        Assert.Equal((System.Windows.Input.Key.F5, System.Windows.Input.ModifierKeys.Shift), (runFromCaret.Gesture!.Key, runFromCaret.Gesture.Modifiers));
        Assert.Equal((System.Windows.Input.Key.F5, System.Windows.Input.ModifierKeys.Control), (continueScript.Gesture!.Key, continueScript.Gesture.Modifiers));

        Assert.False(runScript.CanExecute(null));
        Assert.False(runFromCaret.CanExecute(null));
        Assert.False(continueScript.CanExecute(null));

        _connections.Add(new FakeSession());
        _commands["sql.new"].Execute(null);
        var editor = (SqlEditorViewModel)_shell.ActiveDocument!;
        Assert.True(runScript.CanExecute(null));
        Assert.True(runFromCaret.CanExecute(null));
        Assert.False(continueScript.CanExecute(null));

        _commands["view.welcome"].Execute(null);
        Assert.False(runScript.CanExecute(null));
        Assert.False(runFromCaret.CanExecute(null));
        Assert.False(continueScript.CanExecute(null));

        _shell.ActiveDocument = editor;
        Assert.True(runScript.CanExecute(null));
    }

    [Fact]
    public async Task ScriptRun_UpdatesWindowProgressAcrossActiveAndBackgroundTabs_AndRaisesAttention()
    {
        var ct = TestContext.Current.CancellationToken;
        var editorSession = new FakeSession
        {
            Query = (sql, _) => sql.Contains("bad", StringComparison.Ordinal)
                ? throw new CoreException("Table unknown", CoreErrorKind.Database, [335544580L], -204, "42S02")
                : new QueryResultData { Columns = [], Rows = [] },
        };
        _connections.Add(new FakeSession { Another = editorSession });
        _commands["sql.new"].Execute(null);
        var first = (SqlEditorViewModel)_shell.ActiveDocument!;
        first.ScriptMode = ScriptMode.EachStatement;
        first.ScriptOnError = ScriptOnError.Pause;
        first.Text = "select 1;\nselect * from bad;\nselect 2;";

        var attentionCount = 0;
        _shell.AttentionRequested += (_, _) => attentionCount++;

        var run = first.RunScriptCommand.ExecuteAsync(null);
        while (!first.IsPaused)
            await Task.Delay(10, ct);

        Assert.Equal(WindowProgressState.Paused, _shell.WindowProgressState);
        Assert.Equal(1, attentionCount);

        // Switching to another tab that is not running still shows the background running/paused tab's progress.
        _commands["sql.new"].Execute(null);
        var second = (SqlEditorViewModel)_shell.ActiveDocument!;
        Assert.Equal(WindowProgressState.Paused, _shell.WindowProgressState);

        _shell.ActiveDocument = first;
        first.SkipCommand.Execute(null);
        await run.WaitAsync(ct);

        Assert.Equal(WindowProgressState.None, _shell.WindowProgressState);
        Assert.Equal(0, _shell.WindowProgressValue);
        Assert.Equal(2, attentionCount);
        Assert.Contains(second, _shell.Documents);
    }

    [Fact]
    public async Task OpenFileAtLineRequested_OpensIncludedFileAtLine_AndReusesExistingTab()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"firestudio-inc-{Guid.NewGuid():N}.sql");
        System.IO.File.WriteAllText(path, "select 1;\nselect 2;\nselect 3;\n");
        try
        {
            var editorSession = new FakeSession
            {
                Query = (_, _) => new QueryResultData { Columns = [], Rows = [] },
            };
            _connections.Add(new FakeSession { Another = editorSession });
            _commands["sql.new"].Execute(null);
            var mainEditor = (SqlEditorViewModel)_shell.ActiveDocument!;
            mainEditor.ScriptMode = ScriptMode.EachStatement;
            mainEditor.Text = $"input '{path}';";
            await mainEditor.RunScriptCommand.ExecuteAsync(null);

            var includedRow = new ScriptLogRow(
                new ScriptLogEntry(2, new ScriptStatement("select 2", 10, 18, 2, 1, path), new ScriptCommand.Sql(),
                    ScriptEntryStatus.Succeeded, ScriptEntryOutcome.Rows, 1, null, TimeSpan.FromMilliseconds(1), null, null, null),
                editorOffset: null);

            mainEditor.ActivateLogRow(includedRow);
            var opened = Assert.IsType<SqlEditorViewModel>(_shell.ActiveDocument);
            Assert.NotSame(mainEditor, opened);
            Assert.Equal(path, opened.FilePath);
            Assert.Equal("select 1;\n".Length, opened.CaretOffset);

            // Reuses the already open tab and jumps to line 3.
            _shell.ActiveDocument = mainEditor;
            var line3Row = new ScriptLogRow(
                new ScriptLogEntry(3, new ScriptStatement("select 3", 20, 28, 3, 1, path), new ScriptCommand.Sql(),
                    ScriptEntryStatus.Succeeded, ScriptEntryOutcome.Rows, 1, null, TimeSpan.FromMilliseconds(1), null, null, null),
                editorOffset: null);
            mainEditor.ActivateLogRow(line3Row);
            Assert.Same(opened, _shell.ActiveDocument);
            Assert.Equal("select 1;\nselect 2;\n".Length, opened.CaretOffset);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    private static string TempScript(string content)
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"firestudio-file-{Guid.NewGuid():N}.sql");
        System.IO.File.WriteAllText(path, content);
        return path;
    }

    private async Task<SqlEditorViewModel> OpenFileRunAsync(string path, FakeSession? session = null)
    {
        _connections.Add(new FakeSession { Another = session ?? new FakeSession() });
        _dialogs.FileToOpen = path;
        await _shell.RunScriptFileCommand.ExecuteAsync(null);
        return Assert.IsType<SqlEditorViewModel>(_shell.ActiveDocument);
    }

    private static ScriptLogRow IncludeRow(string file) => new(
        new ScriptLogEntry(2, new ScriptStatement("select 1", 0, 8, 1, 1, file), new ScriptCommand.Sql(),
            ScriptEntryStatus.Succeeded, ScriptEntryOutcome.Rows, 1, null, TimeSpan.FromMilliseconds(1), null, null, null),
        editorOffset: null);

    [Fact]
    public async Task FileRunDocument_DisablesSaveAndFormat_AndIsLeftOutOfTheSavedSession()
    {
        var path = TempScript("select 1;");
        try
        {
            var document = await OpenFileRunAsync(path);
            Assert.True(document.IsFileRun);
            Assert.False(_commands["file.save"].CanExecute(null));
            Assert.False(_commands["file.saveAs"].CanExecute(null));
            Assert.False(_commands["sql.format"].CanExecute(null));
            _shell.SaveSession();
            Assert.Empty(_temp.Session.Load());

            _commands["sql.new"].Execute(null);
            Assert.False(((SqlEditorViewModel)_shell.ActiveDocument!).IsFileRun);
            Assert.True(_commands["file.save"].CanExecute(null));
            Assert.True(_commands["file.saveAs"].CanExecute(null));
            Assert.True(_commands["sql.format"].CanExecute(null));
            _shell.SaveSession();
            Assert.Single(_temp.Session.Load());
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Fact]
    public async Task OpenIncludeFromFileRun_WithBytesTheEncodingCannotRead_ShowsTheErrorInsteadOfThrowing()
    {
        var root = TempScript("select 1;");
        var include = System.IO.Path.ChangeExtension(root, ".inc.sql");
        await System.IO.File.WriteAllBytesAsync(include,
            [.. "set names utf8;\nselect '"u8.ToArray(), 0xE9, .. "';"u8.ToArray()], TestContext.Current.CancellationToken);
        try
        {
            var document = await OpenFileRunAsync(root);

            document.ActivateLogRow(IncludeRow(include));

            var opened = Assert.IsType<SqlEditorViewModel>(_shell.ActiveDocument);
            Assert.NotSame(document, opened);
            Assert.Empty(opened.Text);
            Assert.Contains("utf-8", opened.ErrorMessage);
        }
        finally
        {
            System.IO.File.Delete(root);
            System.IO.File.Delete(include);
        }
    }

    [Fact]
    public async Task OpenIncludeFromFileRun_TooLargeForTheEditor_ShowsTheErrorOnTheRun()
    {
        var root = TempScript("select 1;");
        var include = System.IO.Path.ChangeExtension(root, ".big.sql");
        await using (var stream = new System.IO.FileStream(include, System.IO.FileMode.Create))
            stream.SetLength(16L * 1024 * 1024 + 1);
        try
        {
            var document = await OpenFileRunAsync(root);

            document.ActivateLogRow(IncludeRow(include));

            Assert.Equal(FireStudio.App.Resources.Strings.Script_EditorFileTooLarge, document.ErrorMessage);
            Assert.Same(document, _shell.ActiveDocument);
            Assert.Single(_shell.Documents.OfType<SqlEditorViewModel>());
        }
        finally
        {
            System.IO.File.Delete(root);
            System.IO.File.Delete(include);
        }
    }

    [Fact]
    public async Task OpenIncludeFromFileRun_ChangedSinceTheRun_RefusesToOpenIt()
    {
        var include = TempScript("select 2;");
        var root = TempScript($"input '{include}';");
        try
        {
            var document = await OpenFileRunAsync(root, new FakeSession { Query = (_, _) => new QueryResultData { Columns = [], Rows = [] } });
            document.ScriptMode = ScriptMode.EachStatement;
            await document.RunScriptCommand.ExecuteAsync(null);
            Assert.True(document.ExecutedInputs!.ContainsKey(include));
            await System.IO.File.WriteAllTextAsync(include, "select 3;", TestContext.Current.CancellationToken);

            document.ActivateLogRow(IncludeRow(include));

            // The check reads the file on a pool thread, so the error arrives a moment later.
            Assert.True(SpinWait.SpinUntil(() => !string.IsNullOrEmpty(document.ErrorMessage), TimeSpan.FromSeconds(10)));
            Assert.Contains("changed", document.ErrorMessage);
            Assert.Single(_shell.Documents.OfType<SqlEditorViewModel>());
        }
        finally
        {
            System.IO.File.Delete(root);
            System.IO.File.Delete(include);
        }
    }

    [Fact]
    public async Task ClosingAPausedSqlTab_StopsTheRunCleanlyAndResetsWindowProgress()
    {
        var ct = TestContext.Current.CancellationToken;
        var editorSession = new FakeSession
        {
            Query = (sql, _) => sql.Contains("bad", StringComparison.Ordinal)
                ? throw new CoreException("Table unknown", CoreErrorKind.Database, [335544580L], -204, "42S02")
                : new QueryResultData { Columns = [], Rows = [] },
        };
        _connections.Add(new FakeSession { Another = editorSession });
        _commands["sql.new"].Execute(null);
        var editor = (SqlEditorViewModel)_shell.ActiveDocument!;
        editor.ScriptMode = ScriptMode.EachStatement;
        editor.ScriptOnError = ScriptOnError.Pause;
        editor.Text = "select 1;\nselect * from bad;";

        var run = editor.RunScriptCommand.ExecuteAsync(null);
        while (!editor.IsPaused)
            await Task.Delay(10, ct);

        Assert.Equal(WindowProgressState.Paused, _shell.WindowProgressState);

        _dialogs.ConfirmAnswer = true;
        await _shell.CloseDocumentAsync(editor);
        await run.WaitAsync(ct);

        Assert.DoesNotContain(editor, _shell.Documents);
        Assert.Equal(WindowProgressState.None, _shell.WindowProgressState);
    }

    [Fact]
    public async Task ClosingAFileRunTab_WhileItRunsWithOutputOpen_StopsTheRunAndReleasesTheOutputFile()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = TempScript("select 1; select 2;");
        var output = System.IO.Path.ChangeExtension(root, ".csv");
        await System.IO.File.WriteAllTextAsync(root, $"output '{output.Replace("'", "''")}'; select 1; select 2;", ct);
        try
        {
            var session = new FakeSession
            {
                Pending = new TaskCompletionSource<QueryResultData>(),
                PendingSql = "select 2",
                Query = (_, _) => new QueryResultData { Columns = [new ResultColumn { Name = "N" }], Rows = [[1]] },
            };
            var document = await OpenFileRunAsync(root, session);
            document.ScriptMode = ScriptMode.EachStatement;

            var run = document.RunScriptCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => session.ExecutedSql.Contains("select 2"), ct);
            Assert.True(System.IO.File.Exists(output));

            _dialogs.ConfirmAnswer = true;
            await _shell.CloseDocumentAsync(document);
            await run.WaitAsync(ct);

            Assert.DoesNotContain(document, _shell.Documents);
            Assert.Equal(WindowProgressState.None, _shell.WindowProgressState);
            using (new System.IO.FileStream(output, System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
            {
            }
        }
        finally
        {
            System.IO.File.Delete(root);
            System.IO.File.Delete(output);
        }
    }

    [Theory]
    [InlineData("sql.runScript")]
    [InlineData("sql.runFromCaret")]
    public async Task RunCommands_OnAFileRunDocument_RunTheFile(string commandId)
    {
        var ct = TestContext.Current.CancellationToken;
        var path = TempScript("select 1; select 2;");
        try
        {
            var session = new FakeSession();
            var document = await OpenFileRunAsync(path, session);
            document.ScriptMode = ScriptMode.EachStatement;
            Assert.True(_commands[commandId].CanExecute(null));

            var inputReleased = false;
            document.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SqlEditorViewModel.IsRunning) && !document.IsRunning)
                {
                    inputReleased = Record.Exception(() =>
                    {
                        using var input = System.IO.File.Open(path, System.IO.FileMode.Open, System.IO.FileAccess.Read,
                            System.IO.FileShare.None);
                    }) is null;
                }
            };

            _commands[commandId].Execute(null);
            var run = commandId == "sql.runScript" ? document.RunScriptCommand : document.RunFromCaretCommand;
            await Assert.IsAssignableFrom<Task>(run.ExecutionTask).WaitAsync(ct);

            Assert.Equal(new[] { "select 1", "select 2" }, session.ExecutedSql);
            Assert.True(inputReleased, "The script input was still open when the editor stopped running.");
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Fact]
    public async Task StatusTelemetry_FollowsActiveDocument_AndActiveConnectionIncludesObjectEditors()
    {
        var one = new FakeSession("C:/data/one.fdb")
        {
            Another = new FakeSession("C:/data/one.fdb")
            {
                Query = (_, _) => new QueryResultData
                {
                    Columns = [new() { Name = "ID", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" }],
                    Rows = [[1L], [2L]],
                },
            },
            Query = (_, _) => new QueryResultData
            {
                Columns = [new() { Name = "ID", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" }],
                Rows = [[1L]],
            },
        };
        var two = new FakeSession("C:/data/two.fdb");
        var connOne = _connections.Add(one);

        // SQL editor on connOne.
        _commands["sql.new"].Execute(null);
        var sql = Assert.IsType<SqlEditorViewModel>(_shell.ActiveDocument);

        // No active document with 2 open databases: ambiguous.
        _connections.Add(two);
        _shell.ActiveDocument = null;
        Assert.Null(_shell.ActiveConnectionName);
        Assert.Null(_shell.StatusCursorText);
        Assert.Null(_shell.StatusQueryText);

        // SQL editor cursor and query telemetry.
        _shell.ActiveDocument = sql;
        Assert.Equal("Ln 1, Col 1", _shell.StatusCursorText);
        sql.UpdateCursor(5, 4, 9, 2, 3);
        Assert.Equal("Ln 4, Col 9 (3 sel)", _shell.StatusCursorText);
        sql.UpdateCursor(0, 1, 1, 0, 0);
        sql.Text = "select 1";
        await sql.RunCommand.ExecuteAsync(null);
        Assert.NotNull(_shell.StatusQueryText);
        Assert.Contains("2 rows", _shell.StatusQueryText);

        // TableData query telemetry.
        var table = new TableDataViewModel(connOne, "one.fdb", "CUSTOMERS", _dialogs);
        _shell.Documents.Add(table);
        _shell.ActiveDocument = table;
        Assert.Null(_shell.StatusCursorText);
        await table.LoadAsync();
        Assert.NotNull(_shell.StatusQueryText);
        Assert.Contains("1 rows", _shell.StatusQueryText);

        // ObjectEditor active connection and cursor telemetry.
        var proc = new ProcedureEditorViewModel(connOne, "one.fdb", null);
        _shell.Documents.Add(proc);
        _shell.ActiveDocument = proc;
        Assert.Equal("one.fdb", _shell.ActiveConnectionName);
        proc.UpdateCursor(2, 5, 0);
        Assert.Equal("Ln 2, Col 5", _shell.StatusCursorText);
        Assert.Null(_shell.StatusQueryText);

        // DatabaseProperties active connection.
        var props = new DatabasePropertiesViewModel(connOne, "one.fdb");
        _shell.Documents.Add(props);
        _shell.ActiveDocument = props;
        Assert.Equal("one.fdb", _shell.ActiveConnectionName);
    }

    [Fact]
    public async Task ConfirmExit_CancellingSqlTransactionPrompt_DoesNotStopActiveDebugRun()
    {
        var (_, _, connection) = await TabInATransactionAsync();
        var session = (FakeSession)connection.Session;
        var debugRun = new FakeDebugRun(
        [
            [1, 0, 0, 0, null, null, null, null],
            [2, 0, 1, 0, null, null, null, null],
            [4, 0, 2, 0, null, null, null, null],
        ]);
        session.DebugRuns.Enqueue(debugRun);
        session.Definitions["SP"] = new ProcedureDefinition
        {
            Name = "SP", Description = string.Empty, Inputs = [], Outputs = [],
            Source = "begin\n  exit;\nend", EngineName = string.Empty, Entrypoint = string.Empty, SqlSecurity = string.Empty,
        };
        var proc = new ProcedureEditorViewModel(connection, "employee.fdb", "SP");
        await proc.LoadAsync();
        _shell.OpenDocument(proc);
        _shell.Debugger.Attach(proc);
        await _shell.Debugger.StepIntoCommand.ExecuteAsync(null);
        Assert.True(_shell.Debugger.IsSessionActive);

        // User confirms stopping the debug run, then cancels the SQL transaction prompt -> debug run stays active.
        _dialogs.ConfirmAnswer = true;
        Assert.False(await _shell.ConfirmExitAsync());
        Assert.True(_shell.Debugger.IsSessionActive);
        Assert.Equal(0, debugRun.StopCount);

        // Now confirm both -> debug run stops and exits.
        _dialogs.ChooseAnswers.Enqueue("Roll Back All");
        Assert.True(await _shell.ConfirmExitAsync());
        Assert.False(_shell.Debugger.IsSessionActive);
    }

    [Fact]
    public async Task Disconnect_CancellingSqlTransactionPrompt_DoesNotStopActiveDebugRun()
    {
        var (_, _, connection) = await TabInATransactionAsync();
        var session = (FakeSession)connection.Session;
        var debugRun = new FakeDebugRun(
        [
            [1, 0, 0, 0, null, null, null, null],
            [2, 0, 1, 0, null, null, null, null],
            [4, 0, 2, 0, null, null, null, null],
        ]);
        session.DebugRuns.Enqueue(debugRun);
        session.Definitions["SP"] = new ProcedureDefinition
        {
            Name = "SP", Description = string.Empty, Inputs = [], Outputs = [],
            Source = "begin\n  exit;\nend", EngineName = string.Empty, Entrypoint = string.Empty, SqlSecurity = string.Empty,
        };
        var proc = new ProcedureEditorViewModel(connection, "employee.fdb", "SP");
        await proc.LoadAsync();
        _shell.OpenDocument(proc);
        _shell.Debugger.Attach(proc);
        await _shell.Debugger.StepIntoCommand.ExecuteAsync(null);
        Assert.True(_shell.Debugger.IsSessionActive);

        var node = _explorer.Databases.Single(n => n.Active == connection);
        _dialogs.ConfirmAnswer = true;
        await _explorer.DisconnectCommand.ExecuteAsync(node);
        Assert.Contains(connection, _connections.Connections);
        Assert.True(_shell.Debugger.IsSessionActive);
        Assert.Equal(0, debugRun.StopCount);

        _dialogs.ChooseAnswers.Enqueue("Roll Back All");
        await _explorer.DisconnectCommand.ExecuteAsync(node);
        Assert.DoesNotContain(connection, _connections.Connections);
        Assert.False(_shell.Debugger.IsSessionActive);
    }

    [Fact]
    public void FocusMode_HidesAllTools_AndRestoresExactPreviousVisibility()
    {
        _explorer.IsVisible = true;
        _output.IsVisible = false;
        _dependencies.IsVisible = true;
        _temp.History.IsVisible = false;
        _shell.Debugger.IsVisible = false;

        _commands["view.focusMode"].Execute(null);
        Assert.True(_shell.IsFocusMode);
        Assert.All(_shell.Tools, tool => Assert.False(tool.IsVisible));

        _commands["view.focusMode"].Execute(null);
        Assert.False(_shell.IsFocusMode);
        Assert.True(_explorer.IsVisible);
        Assert.False(_output.IsVisible);
        Assert.True(_dependencies.IsVisible);
        Assert.False(_temp.History.IsVisible);
        Assert.False(_shell.Debugger.IsVisible);

        _commands["view.focusMode"].Execute(null);
        Assert.True(_shell.IsFocusMode);
        _shell.ExitFocusModeCommand.Execute(null);
        Assert.False(_shell.IsFocusMode);
        Assert.True(_explorer.IsVisible);
        Assert.False(_output.IsVisible);
        Assert.True(_dependencies.IsVisible);
    }

    [Fact]
    public void OpenWelcomePage_OpensAndFocusesWelcomeTab()
    {
        _shell.OpenWelcomePage();

        Assert.Same(_shell.Welcome, Assert.Single(_shell.Documents));
        Assert.Same(_shell.Welcome, _shell.ActiveDocument);
    }

    [Fact]
    public async Task AutoReconnectAsync_ConnectsSelectedSavedConnections_AndSkipsMissingOrCancelled()
    {
        var first = TestData.Saved("First", "C:/db/first.fdb") with { ProtectedPassword = "protected:secret" };
        var second = TestData.Saved("Second", "C:/db/second.fdb") with { ProtectedPassword = null };
        _temp.Saved.Add(first);
        _temp.Saved.Add(second);
        _explorer.IsVisible = false;

        // First connects automatically with saved password; second prompts and is cancelled; missing GUID is skipped.
        await _shell.AutoReconnectAsync([first.Id, Guid.NewGuid(), second.Id]);

        var active = Assert.Single(_connections.Connections);
        Assert.Equal(first.Id, active.SavedConnectionId);
        Assert.True(_explorer.IsVisible);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting for the run");
            await Task.Delay(10, ct);
        }
    }
}
