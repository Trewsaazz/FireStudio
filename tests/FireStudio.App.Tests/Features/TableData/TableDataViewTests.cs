using System.Windows;
using System.Windows.Controls;
using FireStudio.App.Connections;
using FireStudio.App.Features.TableData;
using FireStudio.App.Tests.Support;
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
}
