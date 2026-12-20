using System.IO;
using System.Windows;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.Output;
using FireStudio.App.Features.TableData;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Shell;

public sealed class WorkspaceSessionRestoreTests : IDisposable
{
    private readonly TempSavedConnections _temp = new();

    public void Dispose() => _temp.Dispose();

    private (ShellViewModel Shell, ConnectionManager Connections, ExplorerViewModel Explorer, WorkspaceSessionStore Store)
        CreateShell(WorkspaceSessionStore? store = null)
    {
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var dialogs = new FakeDialogService();
        var coordinator = TestData.Coordinator(dialogs, connections, _temp.Saved);
        var explorer = new ExplorerViewModel(connections, _temp.Saved, coordinator);
        var workspaceStore = store ?? new WorkspaceSessionStore(
            Path.Combine(Path.GetDirectoryName(_temp.Session.FilePath)!, "workspace-tabs.json"),
            NullLogger<WorkspaceSessionStore>.Instance);

        var shell = new ShellViewModel(
            new CommandRegistry(),
            coordinator,
            connections,
            _temp.CreateRecent(connections),
            explorer,
            new OutputViewModel(),
            new DependenciesViewModel(connections),
            new DebuggerViewModel(new DebuggerService(), dialogs, new BreakpointStore(null), _temp.Settings),
            dialogs,
            _temp.History,
            _temp.Session,
            _temp.Builders,
            _temp.Settings,
            _temp.Saved,
            _temp.License(),
            TimeProvider.System,
            NullLogger<ShellViewModel>.Instance,
            workspaceSession: workspaceStore);

        return (shell, connections, explorer, workspaceStore);
    }

    [Fact]
    public async Task SaveAndRestore_PreservesTableDataFilterSortPin_AndNamedObjectEditors_SkippingUnsavedNewEditors()
    {
        var (shell1, connections1, explorer1, store1) = CreateShell();
        var session = new FakeSession("C:/data/sales.fdb")
        {
            Query = (_, _) => new QueryResultData
            {
                Columns = [new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer }],
                Rows = [[1]],
            },
        };
        connections1.Add(session);
        var db = explorer1.Databases[0];

        // Open a table data grid with filter, sort, and pin.
        var tableNode = new ObjectNode(db, new DatabaseObjectInfo { Type = DatabaseObjectType.Table, Name = "ORDERS" });
        explorer1.OpenDataCommand.Execute(tableNode);
        var tableDoc = Assert.IsType<TableDataViewModel>(shell1.ActiveDocument);
        await tableDoc.LoadAsync();
        tableDoc.Filter = "ID > 0";
        await tableDoc.ApplyFilterCommand.ExecuteAsync(null);
        await tableDoc.SortByCommand.ExecuteAsync("ID");
        shell1.TogglePinDocumentCommand.Execute(tableDoc);

        // Open a named object editor and an unsaved "New" editor.
        var genNode = new ObjectNode(db, new DatabaseObjectInfo { Type = DatabaseObjectType.Generator, Name = "GEN_ORDER" });
        explorer1.EditObjectCommand.Execute(genNode);
        var namedEditor = Assert.IsType<GeneratorEditorViewModel>(shell1.ActiveDocument);

        var genFolder = db.Children.OfType<ObjectFolderNode>().Single(f => f.Type == DatabaseObjectType.Generator);
        explorer1.NewObjectCommand.Execute(genFolder);
        Assert.Contains(shell1.Documents, d => d is GeneratorEditorViewModel { Name: null });

        shell1.ActiveDocument = namedEditor;
        shell1.SaveSession();

        // Restart disconnected: creates PendingWorkspaceTabViewModel placeholders in order, excluding the unsaved new editor.
        var (shell2, connections2, _, _) = CreateShell(store1);
        shell2.RestoreSession();

        Assert.Equal(2, shell2.Documents.Count);
        var pendingTable = Assert.IsType<PendingWorkspaceTabViewModel>(shell2.Documents[0]);
        var pendingEditor = Assert.IsType<PendingWorkspaceTabViewModel>(shell2.Documents[1]);
        Assert.True(pendingTable.IsPinned);
        Assert.Equal("ID > 0", pendingTable.State.Filter);
        Assert.Equal("ID", pendingTable.State.SortColumn);
        Assert.False(pendingTable.State.SortDescending);
        Assert.Same(pendingEditor, shell2.ActiveDocument);

        // Saving while still disconnected preserves pending tabs.
        shell2.SaveSession();
        Assert.Equal(2, store1.Load().Count);

        // Connecting the matching database replaces pending tabs in-place.
        connections2.Add(new FakeSession("C:/data/sales.fdb"));
        await Task.Delay(50, TestContext.Current.CancellationToken);

        Assert.Equal(2, shell2.Documents.Count);
        var restoredTable = Assert.IsType<TableDataViewModel>(shell2.Documents[0]);
        var restoredEditor = Assert.IsType<GeneratorEditorViewModel>(shell2.Documents[1]);
        Assert.True(restoredTable.IsPinned);
        Assert.Equal("ID > 0", restoredTable.AppliedFilter);
        Assert.Equal("ID", restoredTable.SortColumn);
        Assert.Equal("GEN_ORDER", restoredEditor.Name);
        Assert.Same(restoredEditor, shell2.ActiveDocument);
    }

    [Fact]
    public void SafeMode_SkipsWorkspaceRestoreAndDoesNotOverwriteSavedTabs()
    {
        var (shell1, connections1, explorer1, store) = CreateShell();
        connections1.Add(new FakeSession("C:/data/sales.fdb"));
        var db = explorer1.Databases[0];
        explorer1.OpenDataCommand.Execute(new ObjectNode(db, new DatabaseObjectInfo { Type = DatabaseObjectType.Table, Name = "ORDERS" }));
        shell1.SaveSession();
        Assert.Single(store.Load());

        var (safeShell, _, _, _) = CreateShell(store);
        safeShell.EnterSafeMode();
        safeShell.RestoreSession();
        Assert.Empty(safeShell.Documents);

        safeShell.SaveSession();
        Assert.Single(store.Load());
    }

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void PendingWorkspaceTabView_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var state = new WorkspaceTabState
        {
            Kind = WorkspaceTabKind.TableData,
            Target = new FireStudio.App.Features.SqlEditor.SqlEditorTarget(null, "localhost", 3050, "sales.fdb", "SYSDBA", "sales"),
            ObjectType = DatabaseObjectType.Table,
            ObjectName = "ORDERS",
            IsPinned = true,
        };
        var vm = new PendingWorkspaceTabViewModel(state, () => Task.CompletedTask);
        var view = new PendingWorkspaceTabView { DataContext = vm };
        var host = new Window
        {
            Width = 500,
            Height = 360,
            Content = view,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Left = -10000,
            Top = -10000,
        };
        ControlGalleryTests.ApplyTheme(host.Resources, theme);

        try
        {
            host.Show();
            host.UpdateLayout();
        }
        finally
        {
            host.Close();
        }
    });
}
