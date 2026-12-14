using System.Windows;
using System.Windows.Controls;
using FireStudio.App.Connections;
using FireStudio.App.Features.TableDataCompare;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.TableDataCompare;

public sealed class TableDataCompareViewModelTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static FakeSession Database(string database, params string[] tables)
    {
        var attachment = new FakeSession(database).WithObjects(DatabaseObjectType.Table, tables);
        var metadata = new ResultColumn[]
        {
            new() { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer },
            new() { Name = "NOTE", TypeName = "VARCHAR(20)", Kind = ResultColumnKind.Text },
        };
        foreach (var table in tables)
        {
            var columns = metadata.Select(column => new FireStudio.Bridge.ColumnDefinition { Name = column.Name, DataType = column.TypeName }).ToList();
            if (table == "A")
                columns.Add(new() { Name = "COMPUTED", ComputedBy = "1" });
            attachment.Definitions[table] = new TableDefinition { Name = table, Columns = columns, PrimaryKey = ["ID"] };
        }
        attachment.Query = (_, _) => new QueryResultData { Columns = metadata, Rows = [] };
        attachment.TransactionQuery = (sql, _) => new QueryResultData
        {
            Columns = metadata,
            Rows = sql.Contains("where", StringComparison.Ordinal) ? []
                : sql.Contains("\"A\"", StringComparison.Ordinal) ? [[1L, null]] : [[1L, string.Empty]],
        };
        return new FakeSession(database) { Another = attachment };
    }

    [Fact]
    public async Task SelectionAndKeysInvalidateOldResults()
    {
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var active = connections.Add(Database("one.fdb", "A", "B"));
        using var vm = new TableDataCompareViewModel(connections, 1, active, "A");
        await Task.WhenAll(vm.Left.Loading, vm.Right.Loading);
        Assert.Equal("A", vm.Left.Table);
        Assert.Same(vm.Left.Connection, vm.Right.Connection);
        Assert.False(vm.CompareCommand.CanExecute(null));

        vm.Right.Table = "B";
        await vm.Preparing;
        Assert.Equal("ID", Assert.Single(vm.KeyColumns, column => column.IsSelected).Name);
        await vm.CompareCommand.ExecuteAsync(null);
        Assert.Equal(Strings.DataCompare_Changed, Assert.Single(vm.Rows).Status);
        var note = Assert.Single(vm.Cells, cell => cell.Name == "NOTE");
        Assert.True(note.LeftIsNull);
        Assert.Equal(string.Empty, note.Right);
        Assert.Equal(Strings.DataCompare_Changed, note.Status);

        vm.KeyColumns[0].IsSelected = false;
        Assert.Empty(vm.Rows);
        Assert.Empty(vm.Cells);
        Assert.Null(vm.Summary);
        Assert.False(vm.CompareCommand.CanExecute(null));
        vm.KeyColumns.Single(column => column.Name == "NOTE").IsSelected = true;
        await vm.CompareCommand.ExecuteAsync(null);
        Assert.Contains("NULL in the match key", vm.Error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellingOrDisconnectingDuringAReadDiscardsResults(bool disconnect)
    {
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var a = connections.Add(Database("one.fdb", "A"));
        var b = connections.Add(Database("two.fdb", "B"));
        using var vm = new TableDataCompareViewModel(connections, 1, a, "A");
        await Task.WhenAll(vm.Left.Loading, vm.Right.Loading);
        vm.Right.Table = "B";
        await vm.Preparing;

        var attachment = ((FakeSession)a.Session).Another!;
        var originalQuery = attachment.TransactionQuery!;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        attachment.TransactionQuery = (sql, maxRows) =>
        {
            entered.TrySetResult();
            release.Task.WaitAsync(Token).GetAwaiter().GetResult();
            return originalQuery(sql, maxRows);
        };

        var comparing = vm.CompareCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
            Assert.True(vm.CancelCommand.CanExecute(null));
            if (disconnect)
                connections.Disconnect(b);
            else
                vm.CancelCommand.Execute(null);
        }
        finally
        {
            release.TrySetResult();
            await comparing;
        }

        Assert.Empty(vm.Rows);
        Assert.Null(vm.Error);
        Assert.False(vm.IsComparing);
        Assert.Equal(disconnect ? Strings.DataCompare_SelectTables : Strings.DataCompare_Cancelled, vm.Status);
        Assert.Equal(!disconnect, vm.CompareCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(AppTheme.Merlot)]
    [InlineData(AppTheme.Linen)]
    public void ViewBindsResultsAndCoverageInBothThemes(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var active = connections.Add(Database("one.fdb", "A", "B"));
        using var vm = new TableDataCompareViewModel(connections, 1, active, "A");
        vm.Right.Table = "B";
        vm.CompareCommand.ExecuteAsync(null).GetAwaiter().GetResult();

        var view = new TableDataCompareView { DataContext = vm };
        var host = new Border { Width = 900, Height = 650, Child = view };
        host.Resources.MergedDictionaries.Add(ThemePalettes.Load(theme));
        host.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/FireStudio;component/Theming/Theme.xaml", UriKind.Relative) });
        host.Measure(new Size(900, 650));
        host.Arrange(new Rect(0, 0, 900, 650));
        host.UpdateLayout();

        var results = (DataGrid)view.FindName("DifferenceGrid");
        var details = (DataGrid)view.FindName("DetailGrid");
        Assert.Same(vm.SelectedRow, results.SelectedItem);
        Assert.Equal("A", ((ComboBox)view.FindName("LeftTable")).SelectedItem);
        Assert.Equal("B", ((ComboBox)view.FindName("RightTable")).SelectedItem);
        var note = Assert.IsType<TableCompareCell>(details.Items[1]);
        Assert.Equal("NULL", note.Left);
        Assert.Equal(string.Empty, note.Right);
        Assert.Equal("Changed", note.Status);
        Assert.IsType<TextBlock>(details.Columns[1].GetCellContent(note));
        var omissions = (Expander)view.FindName("OmissionsExpander");
        Assert.Equal(Visibility.Visible, omissions.Visibility);
        Assert.Equal("Omitted columns (1)", Assert.IsType<string>(omissions.Header));
        Assert.Empty(errors.Messages);
    });

    [Fact]
    public async Task Swap_ExchangesLeftAndRightConnectionsAndTables_AndClearsResults()
    {
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var a = connections.Add(Database("one.fdb", "A", "B"));
        var b = connections.Add(Database("two.fdb", "C", "D"));
        using var vm = new TableDataCompareViewModel(connections, 1, a, "A");
        await Task.WhenAll(vm.Left.Loading, vm.Right.Loading);
        vm.Right.Set(vm.Connections.Single(c => c.Active == b), "D");
        await Task.WhenAll(vm.Left.Loading, vm.Right.Loading);
        await vm.Preparing;

        Assert.Equal("one.fdb", vm.Left.Connection!.Name);
        Assert.Equal("A", vm.Left.Table);
        Assert.Equal("two.fdb", vm.Right.Connection!.Name);
        Assert.Equal("D", vm.Right.Table);

        vm.SwapCommand.Execute(null);
        await Task.WhenAll(vm.Left.Loading, vm.Right.Loading);
        await vm.Preparing;

        Assert.Equal("two.fdb", vm.Left.Connection!.Name);
        Assert.Equal("D", vm.Left.Table);
        Assert.Equal("one.fdb", vm.Right.Connection!.Name);
        Assert.Equal("A", vm.Right.Table);
        Assert.False(vm.HasResults);
    }

    [Fact]
    public async Task CountsMatchKeyLabelAndFilterChips_UpdateAndFilterDifferences()
    {
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var active = connections.Add(PeopleDatabase(
            leftRows: [[1L, "A"], [2L, "B"], [3L, "C"]],
            rightRows: [[1L, "A"], [2L, "B2"], [4L, "D"]]));
        using var vm = new TableDataCompareViewModel(connections, 1, active, "L");
        await Task.WhenAll(vm.Left.Loading, vm.Right.Loading);
        vm.Right.Table = "R";
        await vm.Preparing;

        Assert.Equal("Match key: ID", vm.MatchKeyLabel);

        await vm.CompareCommand.ExecuteAsync(null);
        Assert.True(vm.HasResults);
        Assert.Equal(1, vm.ChangedCount);
        Assert.Equal(1, vm.LeftOnlyCount);
        Assert.Equal(1, vm.RightOnlyCount);
        Assert.Equal(1, vm.EqualCount);
        Assert.Equal(3, vm.FilteredRows.Count);

        vm.ToggleFilterCommand.Execute(TableCompareFilter.LeftOnly);
        Assert.True(vm.IsFilterLeftOnly);
        var onlyLeft = Assert.Single(vm.FilteredRows);
        Assert.Equal(RowDifferenceKind.LeftOnly, onlyLeft.Difference.Kind);
        Assert.Same(onlyLeft, vm.SelectedRow);

        // Clicking the active chip again clears the filter back to All.
        vm.ToggleFilterCommand.Execute(TableCompareFilter.LeftOnly);
        Assert.Equal(TableCompareFilter.All, vm.ActiveFilter);
        Assert.Equal(3, vm.FilteredRows.Count);
    }

    private static FakeSession PeopleDatabase(object?[][] leftRows, object?[][] rightRows)
    {
        var columns = new ResultColumn[]
        {
            new() { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer },
            new() { Name = "VAL", TypeName = "VARCHAR(20)", Kind = ResultColumnKind.Text },
        };
        var defs = columns.Select(c => new FireStudio.Bridge.ColumnDefinition { Name = c.Name, DataType = c.TypeName }).ToList();
        var attachment = new FakeSession("people.fdb").WithObjects(DatabaseObjectType.Table, "L", "R");
        attachment.Definitions["L"] = new TableDefinition { Name = "L", Columns = defs, PrimaryKey = ["ID"] };
        attachment.Definitions["R"] = new TableDefinition { Name = "R", Columns = defs, PrimaryKey = ["ID"] };
        attachment.Query = (_, _) => new QueryResultData { Columns = columns, Rows = [] };
        attachment.TransactionQuery = (sql, _) => new QueryResultData
        {
            Columns = columns,
            Rows = sql.Contains("\"L\"", StringComparison.Ordinal) ? leftRows : rightRows,
        };
        return new FakeSession("people.fdb") { Another = attachment };
    }
}
