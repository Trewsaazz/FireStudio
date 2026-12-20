using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.SavedQueries;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SavedQueries;

public sealed class MultiDbQueryResultViewModelTests : IDisposable
{
    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);
    private readonly FakeDialogService _dialogs = new();

    public void Dispose() => _connections.Dispose();

    [Fact]
    public void RejectsWriteOrDestructiveSql()
    {
        var c1 = _connections.Add(new FakeSession("C:/db/a.fdb"));
        Assert.Throws<InvalidOperationException>(() =>
            new MultiDbQueryResultViewModel("Bad", "delete from users", [c1], _connections, _dialogs, "m-1"));
    }

    [Fact]
    public async Task RunsAcrossMultipleConnectionsHandlesCancellationAndExportsCsv()
    {
        var s1 = new FakeSession("C:/db/one.fdb");
        s1.Another = new FakeSession("C:/db/one.fdb")
        {
            TransactionQuery = (_, _) => new QueryResultData
            {
                Columns = [new ResultColumn { Name = "CNT", Kind = ResultColumnKind.Integer }],
                Rows = [[42L]],
            },
        };
        var gate = new TaskCompletionSource<QueryResultData>();
        var s2 = new FakeSession("C:/db/two.fdb");
        s2.Another = new FakeSession("C:/db/two.fdb") { TransactionPending = gate };

        var c1 = _connections.Add(s1);
        var c2 = _connections.Add(s2);

        using var vm = new MultiDbQueryResultViewModel("Count", "select count(*) as cnt from rdb$relations;", [c1, c2], _connections, _dialogs, "m-2");
        var runTask = vm.StartAsync();

        // Wait until first target finishes, then cancel second.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (vm.Targets[0].Status != MultiDbTargetStatus.Succeeded && DateTime.UtcNow < deadline)
            await Task.Delay(20, TestContext.Current.CancellationToken);

        Assert.Equal(MultiDbTargetStatus.Succeeded, vm.Targets[0].Status);
        Assert.Equal(1, vm.Targets[0].RowCount);

        vm.Targets[1].CancelCommand.Execute(null);
        await runTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(MultiDbTargetStatus.Cancelled, vm.Targets[1].Status);

        var tempCsv = Path.Combine(Path.GetTempPath(), $"firestudio-multidb-{Guid.NewGuid():N}.csv");
        try
        {
            _dialogs.FileToSave = tempCsv;
            vm.Targets[0].ExportCsvCommand.Execute(null);
            Assert.True(File.Exists(tempCsv));
            var csv = File.ReadAllText(tempCsv);
            Assert.Contains("CNT", csv);
            Assert.Contains("42", csv);
        }
        finally
        {
            if (File.Exists(tempCsv))
                File.Delete(tempCsv);
        }
    }
}
