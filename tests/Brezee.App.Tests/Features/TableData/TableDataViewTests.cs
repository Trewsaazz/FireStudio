using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using Brezee.App.Connections;
using Brezee.App.Features.TableData;
using Brezee.App.Tests.Support;
using Brezee.Bridge;

namespace Brezee.App.Tests.Features.TableData;

// Builds the real WPF view, so XAML and binding mistakes fail here instead of in the app.
public class TableDataViewTests
{
    private static void OnStaThread(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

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
    public void EditableTable_MakesItsCellsEditable_ExceptBinaryOnes() => OnStaThread(() =>
    {
        var grid = Show(LoadedTable(withPrimaryKey: true));

        Assert.False(grid.IsReadOnly);
        Assert.Equal(2, grid.Columns.Count);
        Assert.False(grid.Columns[0].IsReadOnly);
        Assert.True(grid.Columns[1].IsReadOnly);
    });

    [Fact]
    public void TableWithoutPrimaryKey_IsReadOnly() => OnStaThread(() =>
    {
        var grid = Show(LoadedTable(withPrimaryKey: false));

        Assert.True(grid.IsReadOnly);
        Assert.All(grid.Columns, column => Assert.True(column.IsReadOnly));
    });
}
