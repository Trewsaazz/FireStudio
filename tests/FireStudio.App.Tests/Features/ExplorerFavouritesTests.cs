using System.IO;
using System.Windows;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.Output;
using FireStudio.App.Features.SavedQueries;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features;

public sealed class ExplorerFavouritesTests : IDisposable
{
    private readonly TempSavedConnections _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Store_PinsUnpinsDeduplicates_PersistsAndQuarantinesCorruptJson()
    {
        var path = Path.Combine(Path.GetTempPath(), $"firestudio-fav-{Guid.NewGuid():N}.json");
        try
        {
            var store = new ExplorerFavouritesStore(path, NullLogger<ExplorerFavouritesStore>.Instance);

            Assert.True(store.PinObject("saved:1", DatabaseObjectType.Table, "CUSTOMERS"));
            Assert.False(store.PinObject("saved:1", DatabaseObjectType.Table, "CUSTOMERS"));
            Assert.True(store.PinQuery("saved:1", "local:q1"));
            Assert.False(store.PinQuery("saved:1", "local:q1"));

            var reloaded = new ExplorerFavouritesStore(path, NullLogger<ExplorerFavouritesStore>.Instance);
            Assert.True(reloaded.IsObjectPinned("saved:1", DatabaseObjectType.Table, "CUSTOMERS"));
            Assert.True(reloaded.IsQueryPinned("saved:1", "local:q1"));
            Assert.Equal(2, reloaded.Get("saved:1").Count);

            Assert.True(reloaded.UnpinObject("saved:1", DatabaseObjectType.Table, "CUSTOMERS"));
            Assert.True(reloaded.UnpinQuery("saved:1", "local:q1"));
            Assert.Empty(reloaded.Get("saved:1"));

            File.WriteAllText(path, "{ invalid json");
            var recovered = new ExplorerFavouritesStore(path, NullLogger<ExplorerFavouritesStore>.Instance);
            Assert.Empty(recovered.Get("saved:1"));
            Assert.True(File.Exists(path + ".bad"));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bad")) File.Delete(path + ".bad");
        }
    }

    [Fact]
    public async Task Explorer_FavouritesFolderAppearsAtTop_SyncsObjectPinState_AndFilters()
    {
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var store = new ExplorerFavouritesStore(null, NullLogger<ExplorerFavouritesStore>.Instance);
        var coordinator = TestData.Coordinator(new FakeDialogService(), connections, _temp.Saved);
        var explorer = new ExplorerViewModel(connections, _temp.Saved, coordinator, store);

        var session1 = new FakeSession("one.fdb").WithObjects(DatabaseObjectType.Table, "CUSTOMERS");
        var session2 = new FakeSession("two.fdb");
        connections.Add(session1);
        connections.Add(session2);

        var db1 = explorer.Databases[0];
        var db2 = explorer.Databases[1];
        var tablesFolder = db1.Children.OfType<ObjectFolderNode>().Single(f => f.Type == DatabaseObjectType.Table);
        await tablesFolder.LoadCommand.ExecuteAsync(null);

        var customerNode = tablesFolder.Children.OfType<ObjectNode>().Single();
        Assert.False(customerNode.IsPinnedFavourite);

        // Pin object: Favourites folder appears at index 0 of db1 only.
        explorer.ToggleFavouriteObjectCommand.Execute(customerNode);
        Assert.True(customerNode.IsPinnedFavourite);
        Assert.Equal(Strings.Explorer_RemoveFromFavourites, customerNode.ToggleFavouriteHeader);

        var favFolder = Assert.IsType<FavouritesFolderNode>(db1.Children[0]);
        Assert.Single(favFolder.Children);
        Assert.DoesNotContain(db2.Children, c => c is FavouritesFolderNode);

        // Pin a saved query and verify refresh on store change.
        var queryStore = new SavedQueryStore(null, NullLogger<SavedQueryStore>.Instance);
        var added = queryStore.Add(new SavedQuery { Id = Guid.NewGuid(), Title = "Active Orders", Sql = "SELECT 1 FROM RDB$DATABASE" });
        explorer.SetSavedQueriesProvider(() => queryStore.Queries
            .Select(q => new SavedQueryEntry($"local:{q.Id:N}", q, SavedQuerySourceKind.Local))
            .ToList());
        Assert.True(explorer.PinSavedQuery(db1, $"local:{added.Id:N}"));
        Assert.Equal(2, favFolder.Children.Count);

        // Filter narrows both favourites and object folders.
        explorer.FilterText = "Active";
        Assert.True(favFolder.IsVisible);
        Assert.False(favFolder.Children[0].IsVisible);
        Assert.True(favFolder.Children[1].IsVisible);

        explorer.FilterText = string.Empty;
        Assert.True(favFolder.Children[0].IsVisible);

        // Updating saved query title refreshes favourite node.
        queryStore.Update(added with { Title = "Open Orders" });
        explorer.RefreshAllFavourites();
        var favQuery = Assert.IsType<FavouriteQueryNode>(favFolder.Children[1]);
        Assert.Equal("Open Orders", favQuery.Title);

        // Unpinning all removes the Favourites folder.
        explorer.ToggleFavouriteObjectCommand.Execute(customerNode);
        explorer.UnpinFavouriteQueryCommand.Execute(favQuery);
        Assert.DoesNotContain(db1.Children, c => c is FavouritesFolderNode);
    }

    [Fact]
    public void Shell_PinsAndOpensOrRunsFavouriteQueriesOnTargetDatabase()
    {
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var dialogs = new FakeDialogService();
        dialogs.ChooseAnswers.Enqueue("Count Rows");
        var coordinator = TestData.Coordinator(dialogs, connections, _temp.Saved);
        var favStore = new ExplorerFavouritesStore(null, NullLogger<ExplorerFavouritesStore>.Instance);
        var explorer = new ExplorerViewModel(connections, _temp.Saved, coordinator, favStore);
        var queryStore = new SavedQueryStore(null, NullLogger<SavedQueryStore>.Instance);
        var query = queryStore.Add(new SavedQuery { Id = Guid.NewGuid(), Title = "Count Rows", Sql = "SELECT 1 FROM RDB$DATABASE" });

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
            savedQueries: queryStore);

        connections.Add(new FakeSession("app.fdb"));
        var db = explorer.Databases[0];

        explorer.PinSavedQueryCommand.Execute(db);
        var favFolder = Assert.IsType<FavouritesFolderNode>(db.Children[0]);
        var favNode = Assert.IsType<FavouriteQueryNode>(favFolder.Children[0]);

        explorer.OpenFavouriteQueryCommand.Execute(favNode);
        var editor = Assert.IsType<SqlEditorViewModel>(shell.ActiveDocument);
        Assert.Equal("SELECT 1 FROM RDB$DATABASE", editor.Text);

        explorer.RunFavouriteQueryCommand.Execute(favNode);
        Assert.Equal(2, shell.Documents.OfType<SqlEditorViewModel>().Count());
    }

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void ExplorerView_RendersFavouritesFolderWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var store = new ExplorerFavouritesStore(null, NullLogger<ExplorerFavouritesStore>.Instance);
        var coordinator = TestData.Coordinator(new FakeDialogService(), connections, _temp.Saved);
        var explorer = new ExplorerViewModel(connections, _temp.Saved, coordinator, store);
        var query = new SavedQuery { Id = Guid.NewGuid(), Title = "Pinned SQL", Sql = "SELECT 1 FROM RDB$DATABASE" };
        explorer.SetSavedQueriesProvider(() => [new SavedQueryEntry($"local:{query.Id:N}", query, SavedQuerySourceKind.Local)]);

        connections.Add(new FakeSession("fav.fdb"));
        var db = explorer.Databases[0];
        store.PinObject(ExplorerFavouritesStore.KeyFor(db), DatabaseObjectType.Table, "ORDERS");
        explorer.PinSavedQuery(db, $"local:{query.Id:N}");

        var view = new ExplorerView { DataContext = explorer, Width = 320, Height = 480 };
        var host = new Window
        {
            Width = 320,
            Height = 480,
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
            var favFolder = Assert.IsType<FavouritesFolderNode>(db.Children[0]);
            Assert.Equal(2, favFolder.Children.Count);
        }
        finally
        {
            host.Close();
        }
    });
}
