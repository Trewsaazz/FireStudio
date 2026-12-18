using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FireStudio.App.Connections;
using FireStudio.App.Features.TableData;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.TableData;

// Builds the real WPF view, so XAML and binding mistakes fail here instead of in the app.
public class TableDataViewTests
{
    private static TableDataViewModel LoadedTable(bool withPrimaryKey)
    {
        var session = new FakeSession
        {
            Query = (_, _) => new QueryResultData
            {
                Columns =
                [
                    new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer },
                    new ResultColumn { Name = "PHOTO", TypeName = "BLOB SUB_TYPE 0", Kind = ResultColumnKind.Binary, IsNullable = true },
                ],
                Rows = [[1L, null]],
                Truncated = false,
            },
        };
        if (withPrimaryKey)
            session.PrimaryKeys["CUSTOMERS"] = ["ID"];

        var table = new TableDataViewModel(new ActiveConnection(session, null), "employee.fdb", "CUSTOMERS", new FakeDialogService());
        table.LoadAsync().GetAwaiter().GetResult(); // The fake completes synchronously.
        return table;
    }

    private static DataGrid Show(TableDataViewModel table)
    {
        var view = new TableDataView { DataContext = table };
        view.Measure(new Size(800, 600));
        view.Arrange(new Rect(0, 0, 800, 600));
        return (DataGrid)view.FindName("Grid");
    }

    [Fact]
    public void EditableTable_MakesItsCellsEditable_ExceptBinaryOnes() => Sta.Run(() =>
    {
        var grid = Show(LoadedTable(withPrimaryKey: true));

        Assert.False(grid.IsReadOnly);
        Assert.Equal(2, grid.Columns.Count);
        Assert.False(grid.Columns[0].IsReadOnly);
        Assert.True(grid.Columns[1].IsReadOnly);
    });

    [Fact]
    public void TableWithoutPrimaryKey_IsReadOnly() => Sta.Run(() =>
    {
        var grid = Show(LoadedTable(withPrimaryKey: false));

        Assert.True(grid.IsReadOnly);
        Assert.All(grid.Columns, column => Assert.True(column.IsReadOnly));
    });

    [Fact]
    public void TextCellEdit_DistinguishesEmptyStringFromNull_AndSetNullMenuClearsCell() => Sta.Run(() =>
    {
        var session = new FakeSession
        {
            Query = (_, _) => new QueryResultData
            {
                Columns =
                [
                    new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer },
                    new ResultColumn { Name = "NAME", TypeName = "VARCHAR(40)", Kind = ResultColumnKind.Text, IsNullable = true },
                ],
                Rows =
                [
                    [1L, string.Empty],
                    [2L, null],
                    [3L, "Alice"],
                ],
                Truncated = false,
            },
        };
        session.PrimaryKeys["CUSTOMERS"] = ["ID"];
        var table = new TableDataViewModel(new ActiveConnection(session, null), "employee.fdb", "CUSTOMERS", new FakeDialogService());
        table.LoadAsync().GetAwaiter().GetResult();

        var view = new TableDataView { DataContext = table };
        var window = new Window
        {
            Content = view,
            Width = 800,
            Height = 600,
            ShowActivated = false,
            Left = -10000,
            Top = -10000,
        };
        try
        {
            window.Show();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            window.UpdateLayout();

            var grid = (DataGrid)view.FindName("Grid");
            var nameColumn = grid.Columns[1];

            TextBox BeginEdit(TableRow row)
            {
                grid.CurrentCell = new DataGridCellInfo(row, nameColumn);
                grid.SelectedCells.Clear();
                grid.SelectedCells.Add(grid.CurrentCell);
                Assert.True(grid.BeginEdit());
                grid.UpdateLayout();
                var cell = nameColumn.GetCellContent(row);
                return Assert.IsType<TextBox>(cell);
            }

            // 1. Entering and leaving '' without typing keeps '' and stays clean.
            BeginEdit(table.Rows[0]);
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Cell, exitEditingMode: true));
            Assert.Equal(string.Empty, table.Rows[0][1]);
            Assert.False(table.Rows[0].IsDirty);

            // 2. Entering and leaving NULL without typing keeps NULL and stays clean.
            BeginEdit(table.Rows[1]);
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Cell, exitEditingMode: true));
            Assert.Null(table.Rows[1][1]);
            Assert.False(table.Rows[1].IsDirty);

            // 3. Clearing "Alice" stores '' (not NULL) and marks dirty.
            var aliceBox = BeginEdit(table.Rows[2]);
            aliceBox.Text = string.Empty;
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Cell, exitEditingMode: true));
            Assert.Equal(string.Empty, table.Rows[2][1]);
            Assert.True(table.Rows[2].IsDirty);

            // 4. Editing a NULL cell then clearing back to '' stores '' (not NULL).
            var nullBox = BeginEdit(table.Rows[1]);
            nullBox.Text = "x";
            nullBox.Text = string.Empty;
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Cell, exitEditingMode: true));
            Assert.Equal(string.Empty, table.Rows[1][1]);
            Assert.True(table.Rows[1].IsDirty);

            // 5. Set NULL menu item sets the selected cell to NULL.
            grid.CurrentCell = new DataGridCellInfo(table.Rows[0], nameColumn);
            grid.SelectedCells.Clear();
            grid.SelectedCells.Add(grid.CurrentCell);
            var setNull = (MenuItem)view.FindName("SetNullMenuItem");
            setNull.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Null(table.Rows[0][1]);
            Assert.True(table.Rows[0].IsDirty);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void ForeignKeyContextMenuAndF12_ShowAndNavigateTargets() => Sta.Run(() =>
    {
        var session = new FakeSession
        {
            Outline = new SchemaOutline
            {
                Relations = [],
                Routines = [],
                Packages = [],
                ForeignKeys =
                [
                    new()
                    {
                        Name = "FK_ORDER_CUST",
                        Table = "ORDERS",
                        Columns = ["CUST_ID"],
                        ReferencedTable = "CUSTOMERS",
                        ReferencedColumns = ["ID"],
                    },
                    new()
                    {
                        Name = "FK_ITEM_ORDER",
                        Table = "ORDER_ITEMS",
                        Columns = ["ORDER_ID"],
                        ReferencedTable = "ORDERS",
                        ReferencedColumns = ["ID"],
                    },
                ],
            },
            Query = (_, _) => new QueryResultData
            {
                Columns =
                [
                    new() { Name = "ID", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" },
                    new() { Name = "CUST_ID", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" },
                ],
                Rows = [[100L, 5L]],
            },
        };

        var active = new ActiveConnection(session, null);
        var table = new TableDataViewModel(active, "employee.fdb", "ORDERS", new FakeDialogService());
        table.LoadAsync().GetAwaiter().GetResult();

        ForeignKeyTarget? navigated = null;
        table.NavigateForeignKeyRequested += (_, target) => navigated = target;

        var view = new TableDataView { DataContext = table };
        var window = new Window { Content = view, Width = 600, Height = 300, ShowActivated = false, Left = -10000, Top = -10000 };
        ControlGalleryTests.ApplyTheme(window.Resources, AppTheme.Merlot);
        window.Show();
        try
        {
            var grid = (DataGrid)view.FindName("Grid");
            grid.UpdateLayout();

            // Select CUST_ID cell (index 1) -> outgoing + incoming FK items appear.
            grid.CurrentCell = new DataGridCellInfo(table.Rows[0], grid.Columns[1]);
            grid.ContextMenu!.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));

            var separator = (Separator)view.FindName("ForeignKeySeparator");
            var referencing = (MenuItem)view.FindName("ReferencingRowsMenuItem");
            Assert.Equal(Visibility.Visible, separator.Visibility);
            Assert.Equal(Visibility.Visible, referencing.Visibility);

            var goToItem = Assert.Single(grid.ContextMenu.Items.OfType<MenuItem>(), m => m.Header is string s && s.Contains("CUSTOMERS"));
            Assert.Equal("F12", goToItem.InputGestureText);
            Assert.Single(referencing.Items.OfType<MenuItem>(), m => m.Header is string s && s.Contains("ORDER_ITEMS"));

            goToItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.NotNull(navigated);
            Assert.Equal("CUSTOMERS", navigated!.TargetTable);
            Assert.Equal("\"ID\" = 5", navigated.Filter);

            // Pressing F12 on the FK cell also navigates.
            navigated = null;
            var source = PresentationSource.FromVisual(grid)!;
            grid.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.F12)
            {
                RoutedEvent = UIElement.PreviewKeyDownEvent,
            });
            Assert.NotNull(navigated);
            Assert.Equal("CUSTOMERS", navigated!.TargetTable);

            // Selecting non-FK ID cell (index 0) shows incoming referencing rows, no outgoing Go to item.
            grid.CurrentCell = new DataGridCellInfo(table.Rows[0], grid.Columns[0]);
            grid.ContextMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
            Assert.DoesNotContain(grid.ContextMenu.Items.OfType<MenuItem>(), m => m.Header is string s && s.Contains("CUSTOMERS"));
            Assert.Equal(Visibility.Visible, referencing.Visibility);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void FindBarFilterByValueAndSelectionAggregates_WorkInRealGrid() => Sta.Run(() =>
    {
        using var errors = new FireStudio.App.Tests.Support.BindingErrors();
        var session = new FakeSession
        {
            Query = (sql, _) => sql.Contains("where", StringComparison.OrdinalIgnoreCase)
                ? new QueryResultData
                {
                    Columns =
                    [
                        new() { Name = "ID", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" },
                        new() { Name = "AMOUNT", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" },
                    ],
                    Rows = [[2L, 30L]],
                }
                : new QueryResultData
                {
                    Columns =
                    [
                        new() { Name = "ID", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" },
                        new() { Name = "AMOUNT", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" },
                    ],
                    Rows = [[1L, 10L], [2L, 30L]],
                },
        };

        using var table = new TableDataViewModel(new ActiveConnection(session, null), "employee.fdb", "ORDERS", new FakeDialogService());
        table.LoadAsync().GetAwaiter().GetResult();

        var view = new TableDataView { DataContext = table };
        var window = new Window { Content = view, Width = 700, Height = 360, ShowActivated = false, Left = -10000, Top = -10000 };
        ControlGalleryTests.ApplyTheme(window.Resources, AppTheme.Merlot);
        window.Show();
        try
        {
            var grid = (DataGrid)view.FindName("Grid");
            var findBar = (DockPanel)view.FindName("FindBar");
            var findBox = (TextBox)view.FindName("FindBox");
            grid.UpdateLayout();

            Assert.Equal(Visibility.Collapsed, findBar.Visibility);

            table.OpenFindCommand.Execute(null);
            findBox.Text = "30";
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal(Visibility.Visible, findBar.Visibility);
            Assert.Equal(table.Rows[1], grid.CurrentCell.Item);

            // Selecting two numeric cells updates SelectionAggregatesText.
            grid.SelectedCells.Clear();
            grid.SelectedCells.Add(new DataGridCellInfo(table.Rows[0], grid.Columns[1]));
            grid.SelectedCells.Add(new DataGridCellInfo(table.Rows[1], grid.Columns[1]));
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.NotNull(table.SelectionAggregatesText);
            Assert.Contains("40", table.SelectionAggregatesText);

            // FilterByValueMenuItem filters by the current cell's value.
            grid.CurrentCell = new DataGridCellInfo(table.Rows[1], grid.Columns[1]);
            grid.ContextMenu!.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
            var filterItem = (MenuItem)view.FindName("FilterByValueMenuItem");
            Assert.True(filterItem.IsEnabled);
            filterItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

            Assert.Equal("\"AMOUNT\" = 30", table.AppliedFilter);
            Assert.Single(table.Rows);
            Assert.Empty(errors.Messages);
        }
        finally
        {
            window.Close();
        }
    });
}
