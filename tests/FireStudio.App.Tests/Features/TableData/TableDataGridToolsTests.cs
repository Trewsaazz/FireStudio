using FireStudio.App.Connections;
using FireStudio.App.Features.TableData;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.TableData;

public sealed class TableDataGridToolsTests
{
    [Fact]
    public void Summarize_HandlesSingleCellNonNumericAndNumericSelections()
    {
        // Single cell returns null.
        Assert.Null(SelectionAggregates.Summarize([(10L, ResultColumnKind.Integer)]));

        // Non-numeric multi-cell selection shows Count only.
        var textOnly = SelectionAggregates.Summarize([
            ("Alice", ResultColumnKind.Text),
            (null, ResultColumnKind.Text),
        ]);
        Assert.NotNull(textOnly);
        Assert.Contains("2", textOnly);
        Assert.DoesNotContain("Sum", textOnly);

        // Mixed numeric + NULLs computes exact Sum/Avg/Min/Max over numeric values, Count over all selected cells.
        var numeric = SelectionAggregates.Summarize([
            (10L, ResultColumnKind.Integer),
            (20.5m, ResultColumnKind.Decimal),
            ("9.5", ResultColumnKind.Decimal),
            (null, ResultColumnKind.Integer),
            (double.NaN, ResultColumnKind.Float),
        ]);
        Assert.NotNull(numeric);
        Assert.Contains("5", numeric);
        Assert.Contains("40", numeric);
        Assert.Contains("13.3333", numeric);
        Assert.Contains("Min: 9.5", numeric);
        Assert.Contains("20.5", numeric);
    }

    [Fact]
    public async Task FilterByValue_AndFindInGrid_WorkEndToEndOnViewModel()
    {
        var session = new FakeSession
        {
            Query = (sql, _) => sql.Contains("where", StringComparison.OrdinalIgnoreCase)
                ? new QueryResultData
                {
                    Columns =
                    [
                        new() { Name = "ID", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" },
                        new() { Name = "NAME", Kind = ResultColumnKind.Text, TypeName = "VARCHAR(40)" },
                        new() { Name = "PHOTO", Kind = ResultColumnKind.Binary, TypeName = "BLOB" },
                    ],
                    Rows = [[2L, "O'Brien", null]],
                }
                : new QueryResultData
                {
                    Columns =
                    [
                        new() { Name = "ID", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" },
                        new() { Name = "NAME", Kind = ResultColumnKind.Text, TypeName = "VARCHAR(40)" },
                        new() { Name = "PHOTO", Kind = ResultColumnKind.Binary, TypeName = "BLOB" },
                    ],
                    Rows =
                    [
                        [1L, "Ada", new byte[] { 1, 2 }],
                        [2L, "O'Brien", null],
                        [3L, "Ada Lovelace", null],
                    ],
                },
        };

        using var vm = new TableDataViewModel(new ActiveConnection(session, null), "employee.fdb", "CUSTOMERS", new FakeDialogService());
        await vm.LoadAsync();

        // BuildValueFilter: string escaping, null -> is null, non-null binary -> null.
        Assert.Equal("\"NAME\" = 'O''Brien'", vm.BuildValueFilter(vm.Rows[1], 1));
        Assert.Equal("\"PHOTO\" is null", vm.BuildValueFilter(vm.Rows[1], 2));
        Assert.Null(vm.BuildValueFilter(vm.Rows[0], 2));
        Assert.False(vm.CanFilterByValue(vm.Rows[0], 2));

        // Find in grid: cycles forward/backward and raises RevealCellRequested.
        var revealed = new List<GridCellPosition>();
        vm.RevealCellRequested += (_, pos) => revealed.Add(pos);

        vm.OpenFindCommand.Execute(null);
        vm.FindQuery = "ada";
        Assert.Equal(2, vm.FindMatches.Count);
        Assert.Equal(new GridCellPosition(0, 1), revealed[^1]);
        Assert.Equal("1 of 2", vm.FindStatusText);

        vm.FindNextCommand.Execute(null);
        Assert.Equal(new GridCellPosition(2, 1), revealed[^1]);
        Assert.Equal("2 of 2", vm.FindStatusText);

        vm.FindNextCommand.Execute(null);
        Assert.Equal(new GridCellPosition(0, 1), revealed[^1]);

        vm.FindPreviousCommand.Execute(null);
        Assert.Equal(new GridCellPosition(2, 1), revealed[^1]);

        vm.FindQuery = "missing";
        Assert.Empty(vm.FindMatches);
        Assert.Equal("No matches", vm.FindStatusText);

        vm.CloseFindCommand.Execute(null);
        Assert.False(vm.IsFindOpen);
        Assert.Empty(vm.FindStatusText);

        // Selection aggregates mirror to StatusCursorText.
        vm.UpdateSelectionAggregates([(10L, ResultColumnKind.Integer), (20L, ResultColumnKind.Integer)]);
        Assert.Equal(vm.SelectionAggregatesText, vm.StatusCursorText);
        Assert.Contains("30", vm.StatusCursorText);

        // FilterByValueAsync applies escaped filter and reloads.
        await vm.FilterByValueAsync(vm.Rows[1], 1);
        Assert.Equal("\"NAME\" = 'O''Brien'", vm.AppliedFilter);
        Assert.Single(vm.Rows);
        Assert.Null(vm.SelectionAggregatesText);
    }
}
