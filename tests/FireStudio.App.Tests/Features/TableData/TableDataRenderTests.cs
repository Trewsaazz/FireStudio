using System.Windows;
using System.Windows.Controls;
using FireStudio.App.Connections;
using FireStudio.App.Features.TableData;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.TableData;

// Builds the real table view over fake data with NULLs, a BLOB and every staged-edit state, in each
// theme. Fails on binding errors; the images go to gallery/<theme>-table.png for review.
public class TableDataRenderTests
{
    private static TableDataViewModel StagedTable()
    {
        var session = new FakeSession
        {
            Query = (_, _) => new QueryResultData
            {
                Columns =
                [
                    new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer },
                    new ResultColumn { Name = "NAME", TypeName = "VARCHAR(40)", Kind = ResultColumnKind.Text, IsNullable = true },
                    new ResultColumn { Name = "SALARY", TypeName = "NUMERIC(10,2)", Kind = ResultColumnKind.Decimal, IsNullable = true },
                    new ResultColumn { Name = "HIRED", TypeName = "DATE", Kind = ResultColumnKind.Date, IsNullable = true },
                    new ResultColumn { Name = "NOTES", TypeName = "VARCHAR(80)", Kind = ResultColumnKind.Text, IsNullable = true },
                    new ResultColumn { Name = "PHOTO", TypeName = "BLOB SUB_TYPE BINARY", Kind = ResultColumnKind.Binary, IsNullable = true },
                ],
                Rows =
                [
                    [1L, "Robert Nelson", 105900.00m, new DateOnly(1988, 12, 28), "Founder", new byte[12_288]],
                    [2L, "Bruce Young", 97500.00m, new DateOnly(1988, 12, 28), null, null],
                    [4L, "Kim Lambert", 102750.00m, new DateOnly(1989, 2, 6), "", null],
                    [5L, "Leslie Johnson", 64635.00m, new DateOnly(1989, 4, 5), null, new byte[900]],
                    [8L, "Phil Forest", 75060.00m, new DateOnly(1989, 4, 17), "Remote", null],
                ],
                Truncated = false,
            },
        };
        session.PrimaryKeys["EMPLOYEE"] = ["ID"];

        var table = new TableDataViewModel(new ActiveConnection(session, null), "employee.fdb", "EMPLOYEE", new FakeDialogService());
        table.LoadAsync().GetAwaiter().GetResult(); // The fake completes synchronously.

        table.Rows[1][1] = "Bruce W. Young";                 // modified
        table.DeleteRowsCommand.Execute(new List<TableRow> { table.Rows[3] }); // deleted
        table.AddNewRowCommand.Execute(null);                // added
        table.Rows[^1][0] = 9L;
        table.Rows[^1][1] = "New hire";
        return table;
    }

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void Table_RendersStagedEditsWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var view = new TableDataView { Width = 900, Height = 360 };
        var panel = new Border { Child = view, Padding = new Thickness(4) };
        panel.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
        panel.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "Font.UI");
        panel.SetResourceReference(System.Windows.Documents.TextElement.FontSizeProperty, "FontSize.Body");
        panel.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Text.Primary");
        ControlGalleryTests.ApplyTheme(panel.Resources, theme);

        // The view's row style is BasedOn the theme's, resolved when the view is built; the app has
        // the theme by then, this test only now, so rebase it to render what the app shows.
        var grid = (DataGrid)view.FindName("Grid");
        var rebased = new Style(typeof(DataGridRow), (Style)panel.FindResource(typeof(DataGridRow)));
        foreach (var setter in grid.RowStyle.Setters)
            rebased.Setters.Add(setter);
        foreach (var trigger in grid.RowStyle.Triggers)
            rebased.Triggers.Add(trigger);
        grid.RowStyle = rebased;

        // Columns are built when the data arrives, with the theme now in reach.
        var table = StagedTable();
        view.DataContext = table;
        panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        panel.Arrange(new Rect(panel.DesiredSize));

        // The grid lines its headers up with the cells in a deferred dispatcher operation; let it run.
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });
        grid.SelectedCells.Add(new DataGridCellInfo(table.Rows[0], grid.Columns[2]));

        ControlGalleryTests.Save(panel, $"{theme}-table.png");

        Assert.Empty(errors.Messages);
    });
}
