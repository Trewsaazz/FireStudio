using FireStudio.App.Connections;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FireStudio.App.Tests.Features.SqlEditor;

[Collection(nameof(MotionSettings))]
public sealed class ResultPinAndCompareTests
{
    private static QueryResultData MakeResult(string[] columns, object?[][] rows) => new()
    {
        Columns = columns.Select(name => new ResultColumn { Name = name, TypeName = "VARCHAR" }).ToArray(),
        Rows = rows,
    };

    [Fact]
    public void ResultSetDiff_DetectsMatchingModifiedAddedRemoved_AndStatsDelta()
    {
        var left = new ScriptResultTab(1, "Results", null, MakeResult(
            ["ID", "NAME", "RAW"],
            [
                [1, "Alice", new byte[] { 1, 2 }],
                [2, "Bob", null],
                [3, "RemovedRow", new byte[] { 9 }],
            ]))
        {
            ExecutionStats = new QueryExecutionStatsData(TimeSpan.FromMilliseconds(50), 10, 0, 200, 0, 0, 0,
                [new TableExecutionStat("USERS", 0, 50, 0, 0, 0, 0, 0, 0)]),
        };

        var right = new ScriptResultTab(2, "Results 2", null, MakeResult(
            ["ID", "NAME", "RAW"],
            [
                [1, "Alice", new byte[] { 1, 2 }],
                [2, "Bobby", ""],
                [4, "AddedRow", null],
            ]))
        {
            ExecutionStats = new QueryExecutionStatsData(TimeSpan.FromMilliseconds(12), 2, 0, 40, 0, 0, 0,
                [new TableExecutionStat("USERS", 10, 0, 0, 0, 0, 0, 0, 0)]),
        };

        // Right has fewer rows? No, both have 3 rows; let's add a 4th row to right to test Added too.
        right.Append([[5, "Extra", null]]);

        var report = ResultSetDiff.Compare(left, right);
        Assert.True(report.SchemaMatches);
        Assert.Equal(1, report.MatchingRows);
        Assert.Equal(2, report.ModifiedRows);
        Assert.Equal(1, report.AddedRows);
        Assert.Equal(0, report.RemovedRows);
        Assert.NotNull(report.StatsDeltaSummary);
        Assert.Contains("200", report.StatsDeltaSummary, StringComparison.Ordinal);
        Assert.Contains("40", report.StatsDeltaSummary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PinResult_PreservesPinnedTabAcrossSubsequentRuns()
    {
        var call = 0;
        var editorSession = new FakeSession
        {
            Query = (_, _) => ++call == 1
                ? MakeResult(["N"], [[1]])
                : MakeResult(["N"], [[2]]),
        };
        var session = new FakeSession { Another = editorSession };
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var active = connections.Add(session);
        using var vm = new SqlEditorViewModel(connections, active, "employee.fdb", 1, new FakeDialogService())
        {
            Text = "select 1 from rdb$database",
        };

        await vm.RunCommand.ExecuteAsync(null);
        Assert.Single(vm.OutputTabs.OfType<ResultOutputTab>());

        // Pin the first result tab.
        vm.TogglePinResultCommand.Execute(null);
        Assert.True(vm.IsSelectedResultPinned);

        // Run a second time; pinned tab stays and a second result tab is added.
        await vm.RunCommand.ExecuteAsync(null);
        var resultTabs = vm.OutputTabs.OfType<ResultOutputTab>().ToList();
        Assert.Equal(2, resultTabs.Count);
        Assert.True(resultTabs[0].IsPinned);
        Assert.False(resultTabs[1].IsPinned);
        Assert.True(vm.CanCompareResults);

        // Close the pinned tab.
        vm.CloseResultTabCommand.Execute(resultTabs[0]);
        Assert.Single(vm.OutputTabs.OfType<ResultOutputTab>());
        Assert.False(vm.CanCompareResults);
    }

    [Fact]
    public void ResultSetCompareDialog_RendersWithoutBindingErrors() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(false);
        using var errors = new BindingErrors();

        var left = new ScriptResultTab(1, "Baseline", null, MakeResult(["ID"], [[1], [2]]));
        var right = new ScriptResultTab(2, "Current", null, MakeResult(["ID"], [[1], [3]]));
        var dialog = new ResultSetCompareDialog(new ResultSetCompareViewModel([left, right], left, right))
        {
            ShowActivated = false,
            Left = -10000,
            Top = -10000,
        };
        ControlGalleryTests.ApplyTheme(dialog.Resources, AppTheme.Forge);
        dialog.Show();
        try
        {
            Assert.DoesNotContain(errors.Messages, m => !m.Contains("(theming:GridRow.State)", StringComparison.Ordinal));
        }
        finally
        {
            dialog.Close();
        }
    });
}
