using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using FireStudio.App.Connections;
using FireStudio.App.Features.TableData;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.TableData;

public sealed class TableColumnLayoutTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"firestudio-layout-{Guid.NewGuid():N}");
    private string FilePath => Path.Combine(_directory, "table-view-state.json");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private TableDataViewModel OpenTable(FakeSession session, bool remember = true)
    {
        var table = new TableDataViewModel(new ActiveConnection(session, null), "test.fdb", "ITEMS", new FakeDialogService())
        {
            ViewStateStore = new TableViewStateStore(FilePath),
            RememberColumnLayout = remember,
        };
        table.LoadAsync().GetAwaiter().GetResult();
        return table;
    }

    [Fact]
    public void Grid_RestoresCustomizedColumnsWithCorrectCellBindings_AndResets() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var session = new FakeSession
        {
            Query = (_, _) => new QueryResultData
            {
                Columns =
                [
                    new() { Name = "ID", Kind = ResultColumnKind.Integer },
                    new() { Name = "NAME", Kind = ResultColumnKind.Text },
                    new() { Name = "AMOUNT", Kind = ResultColumnKind.Integer },
                    new() { Name = "CODE", Kind = ResultColumnKind.Text },
                ],
                Rows = [[1L, "Ada", 500L, "ABC"]],
            },
        };
        using var table = OpenTable(session);
        var view = new TableDataView { DataContext = table };
        var window = new Window { Content = view, Width = 900, Height = 400, ShowActivated = false, Left = -10000, Top = -10000 };
        ControlGalleryTests.ApplyTheme(window.Resources, AppTheme.Merlot);
        window.Show();
        try
        {
            var grid = (DataGrid)view.FindName("Grid");
            grid.UpdateLayout();
            grid.Columns[2].DisplayIndex = 0;
            grid.Columns[2].Width = new DataGridLength(180);
            grid.Columns[1].Width = new DataGridLength(240);
            table.ColumnChoices[2].IsVisible = false;

            var button = (Button)view.FindName("ColumnsButton");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(((Popup)view.FindName("ColumnsPopup")).IsOpen);
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            var freeze = (ComboBox)view.FindName("FrozenColumnsBox");
            freeze.SelectedItem = 2;
            Assert.Equal(2, table.FrozenColumnCount);
            Assert.Equal(3, grid.FrozenColumnCount);
            Assert.True(grid.Columns[0].IsFrozen);
            Assert.True(grid.Columns[1].IsFrozen);
            Assert.False(grid.Columns[3].IsFrozen);

            table.ColumnChoices[0].IsVisible = false;
            Assert.Equal(2, (int)freeze.SelectedItem);
            Assert.Equal(4, grid.FrozenColumnCount);
            table.ColumnChoices[0].IsVisible = true;
            Assert.Equal(3, grid.FrozenColumnCount);

            table.OpenFindCommand.Execute(null);
            table.FindQuery = "500";
            Assert.Empty(table.FindMatches);

            grid.Columns[1].Width = new DataGridLength(250);
            table.Dispose(); // A pending resize is saved even if the application is closing immediately.
            Assert.Equal(250d, new TableViewStateStore(FilePath).Get(session.Settings, "ITEMS")!.Columns.Single(c => c.Name == "NAME").Width);
            view.DataContext = null;
            using var reopened = OpenTable(session);
            var restoredView = new TableDataView { DataContext = reopened };
            window.Content = restoredView;
            var restored = (DataGrid)restoredView.FindName("Grid");
            restored.UpdateLayout();
            Assert.Equal("AMOUNT", restored.Columns[2].SortMemberPath);
            Assert.Equal(0, restored.Columns[2].DisplayIndex);
            Assert.Equal(Visibility.Collapsed, restored.Columns[2].Visibility);
            Assert.Equal(180d, restored.Columns[2].Width.Value);
            Assert.Equal(250d, restored.Columns[1].Width.Value);
            Assert.Equal(3, restored.FrozenColumnCount);
            Assert.Equal(500L, reopened.Rows[0][restored.Columns.IndexOf(restored.Columns[2])]);

            // A disabled preference opens the default layout and leaves the saved one alone.
            using var disabled = OpenTable(session, remember: false);
            Assert.All(disabled.ColumnChoices, c => Assert.True(c.IsVisible));
            disabled.ColumnChoices[0].IsVisible = false;
            Assert.False(new TableViewStateStore(FilePath).Get(session.Settings, "ITEMS")!.Columns.Single(c => c.Name == "ID").IsHidden);

            restored.Columns[1].Width = new DataGridLength(300);
            reopened.ResetColumnLayoutCommand.Execute(null);
            Assert.All(restored.Columns, c => Assert.Equal(Visibility.Visible, c.Visibility));
            Assert.Equal([0, 1, 2, 3], restored.Columns.Select(c => c.DisplayIndex));
            Assert.Equal(0, restored.FrozenColumnCount);
            Assert.False(restored.Columns[1].Width.IsAbsolute);
            restoredView.DataContext = null;
            Assert.Null(new TableViewStateStore(FilePath).Get(session.Settings, "ITEMS"));
            Assert.Empty(errors.Messages);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void SavedLayout_IsScopedToServerDatabaseAndExactTable_AndAdaptsToSchemaChanges()
    {
        var session = new FakeSession("items", "server-a");
        var store = new TableViewStateStore(FilePath);
        store.Save(session.Settings, "ITEMS", new TableViewState
        {
            FrozenColumnCount = 99,
            Columns =
            [
                new() { Name = "OLD", DisplayIndex = 0, IsHidden = true },
                new() { Name = "NAME", DisplayIndex = 1, Width = 190 },
                new() { Name = "ID", DisplayIndex = 2, IsHidden = true },
            ],
        });
        Assert.Null(store.Get(new FakeSession("items", "server-b").Settings, "ITEMS"));
        Assert.Null(store.Get(new FakeSession("other", "server-a").Settings, "ITEMS"));
        Assert.Null(store.Get(session.Settings, "Items"));

        session.Query = (_, _) => new QueryResultData
        {
            Columns = [new() { Name = "ID" }, new() { Name = "NAME" }, new() { Name = "NEW" }],
            Rows = [],
        };
        using var table = OpenTable(session);
        Assert.Equal(0, table.SavedColumnStates["NAME"].DisplayIndex);
        Assert.Equal(190d, table.SavedColumnStates["NAME"].Width);
        Assert.Equal(1, table.SavedColumnStates["ID"].DisplayIndex);
        Assert.False(table.ColumnChoices[0].IsVisible);
        Assert.Equal(2, table.SavedColumnStates["NEW"].DisplayIndex);
        Assert.True(table.ColumnChoices[2].IsVisible);
        Assert.Equal(2, table.FrozenColumnCount);
        table.ColumnChoices[1].IsVisible = false;
        Assert.Equal(1, table.FrozenColumnCount);
        table.ColumnChoices[2].IsVisible = false;
        Assert.Equal(0, table.FrozenColumnCount);
    }

    [Fact]
    public void MalformedStateFile_DoesNotPreventOpeningTables()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath, "[{\"Key\":\"invalid\",\"State\":{\"Columns\":null}},null]");
        var store = new TableViewStateStore(FilePath);
        var settings = new FakeSession().Settings;
        Assert.Null(store.Get(settings, "ITEMS"));
        store.Save(settings, "ITEMS", new TableViewState());
        Assert.NotNull(new TableViewStateStore(FilePath).Get(settings, "ITEMS"));
    }
}
