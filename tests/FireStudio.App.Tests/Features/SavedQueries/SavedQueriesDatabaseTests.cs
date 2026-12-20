using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.SavedQueries;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SavedQueries;

[Collection(nameof(CoreRuntimeTests))]
public sealed class SavedQueriesDatabaseTests : IDisposable
{
    private readonly string _fb3Path = Path.Combine(Path.GetTempPath(), $"firestudio-sq-fb3-{Guid.NewGuid():N}.fdb");
    private readonly string _fb5Path = Path.Combine(Path.GetTempPath(), $"firestudio-sq-fb5-{Guid.NewGuid():N}.fdb");

    public SavedQueriesDatabaseTests()
    {
        CoreRuntime.Initialize((_, _, _) => { });
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), _fb3Path);
        DatabaseConnection.Create(new ConnectionSettings { Database = _fb5Path, User = "SYSDBA" }).Dispose();
    }

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        if (File.Exists(_fb3Path))
            File.Delete(_fb3Path);
        if (File.Exists(_fb5Path))
            File.Delete(_fb5Path);
    }

    [Fact]
    public async Task AllBuiltInStarterQueries_ExecuteCleanlyOnEmbeddedFirebird3And5()
    {
        var connector = new FirebirdConnector();
        using var fb3 = await connector.ConnectAsync(new ConnectionSettings { Database = _fb3Path, User = "SYSDBA" }, TestContext.Current.CancellationToken);
        using var fb5 = await connector.ConnectAsync(new ConnectionSettings { Database = _fb5Path, User = "SYSDBA" }, TestContext.Current.CancellationToken);

        foreach (var starter in BuiltInStarterQueries.All)
        {
            var r3 = await fb3.ExecuteAsync(starter.Query.Sql, maxRows: 50, cancellationToken: TestContext.Current.CancellationToken);
            Assert.NotNull(r3.Columns);
            Assert.NotEmpty(r3.Columns);

            var r5 = await fb5.ExecuteAsync(starter.Query.Sql, maxRows: 50, cancellationToken: TestContext.Current.CancellationToken);
            Assert.NotNull(r5.Columns);
            Assert.NotEmpty(r5.Columns);
        }
    }

    [Fact]
    public async Task MultiDbQueryResultViewModel_RunsAcrossEmbeddedFirebird3And5Simultaneously()
    {
        var connector = new FirebirdConnector();
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var dialogs = new FakeDialogService();

        var s3 = await connector.ConnectAsync(new ConnectionSettings { Database = _fb3Path, User = "SYSDBA" }, TestContext.Current.CancellationToken);
        var s5 = await connector.ConnectAsync(new ConnectionSettings { Database = _fb5Path, User = "SYSDBA" }, TestContext.Current.CancellationToken);
        var c3 = connections.Add(s3);
        var c5 = connections.Add(s5);

        using var vm = new MultiDbQueryResultViewModel(
            "Horizon",
            BuiltInStarterQueries.All[0].Query.Sql,
            [c3, c5],
            connections,
            dialogs,
            "multi-db-test");

        await vm.StartAsync().WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

        Assert.All(vm.Targets, t =>
        {
            Assert.Equal(MultiDbTargetStatus.Succeeded, t.Status);
            Assert.Equal(1, t.RowCount);
        });
    }
}
