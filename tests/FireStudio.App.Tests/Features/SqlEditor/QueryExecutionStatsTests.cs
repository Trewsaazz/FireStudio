using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.Bridge;
using Xunit;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class QueryExecutionStatsTests
{
    [Fact]
    public void ComputeDelta_SubtractsCountersAndFiltersZeroAndMonTables()
    {
        var before = new ExecutionStatsSnapshot(
            10, 1, 100, 2, 1000, 2000,
            new Dictionary<string, TableExecutionStat>(StringComparer.OrdinalIgnoreCase)
            {
                ["CUSTOMERS"] = new("CUSTOMERS", 5, 0, 0, 0, 0, 0, 0, 0),
                ["UNUSED"] = new("UNUSED", 3, 0, 0, 0, 0, 0, 0, 0),
            });

        var after = new ExecutionStatsSnapshot(
            14, 2, 150, 5, 4096, 8192,
            new Dictionary<string, TableExecutionStat>(StringComparer.OrdinalIgnoreCase)
            {
                ["CUSTOMERS"] = new("CUSTOMERS", 25, 0, 0, 0, 0, 0, 0, 0),
                ["ORDERS"] = new("ORDERS", 0, 120, 1, 0, 0, 0, 0, 0),
                ["UNUSED"] = new("UNUSED", 3, 0, 0, 0, 0, 0, 0, 0),
            });

        var delta = QueryExecutionStats.ComputeDelta(before, after, TimeSpan.FromMilliseconds(42));
        Assert.Equal(4, delta.PageReads);
        Assert.Equal(1, delta.PageWrites);
        Assert.Equal(50, delta.PageFetches);
        Assert.Equal(3, delta.PageMarks);
        Assert.Equal(3096, delta.MemoryUsedDelta);
        Assert.Equal(20, delta.TotalIndexedReads);
        Assert.Equal(120, delta.TotalNaturalReads);
        Assert.Equal(1, delta.TotalInserts);

        Assert.Equal(2, delta.Tables.Count);
        Assert.Equal("ORDERS", delta.Tables[0].TableName);
        Assert.True(delta.Tables[0].HasNaturalReads);
        Assert.Equal("CUSTOMERS", delta.Tables[1].TableName);
    }
}

[Collection(nameof(CoreRuntimeTests))]
public sealed class QueryExecutionStatsDatabaseTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("firestudio-exec-stats-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public QueryExecutionStatsDatabaseTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        _root.Delete(recursive: true);
    }

    [Fact]
    public async Task TryCaptureSnapshot_AndProfiler_WorkOnEmbeddedFirebird5()
    {
        var path = Path.Combine(_root.FullName, "stats.fdb");
        var settings = new ConnectionSettings { Database = path, User = "SYSDBA" };
        var connector = new FirebirdConnector();
        using var session = await connector.CreateDatabaseAsync(settings, 8192, "UTF8", Token);
        using var editorConn = new EditorConnection(session);

        await editorConn.ExecuteAsync("create table items (id int not null primary key, name varchar(50))", 0, Token);
        for (var i = 1; i <= 5; i++)
            await editorConn.ExecuteAsync($"insert into items (id, name) values ({i}, 'Item {i}')", 0, Token);

        var before = await QueryExecutionStats.TryCaptureSnapshotAsync(editorConn, Token);
        Assert.NotNull(before);

        var query = await editorConn.ExecuteAsync("select * from items", 100, Token);
        Assert.Equal(5, query.Rows.Count);

        var after = await QueryExecutionStats.TryCaptureSnapshotAsync(editorConn, Token);
        Assert.NotNull(after);

        var stats = QueryExecutionStats.ComputeDelta(before!, after!, TimeSpan.FromMilliseconds(5));
        Assert.True(stats.PageFetches > 0);
        var itemStat = Assert.Single(stats.Tables, t => t.TableName == "ITEMS");
        Assert.True(itemStat.NaturalReads >= 5);

        await editorConn.ExecuteAsync("""
            create procedure p_count_items returns (cnt int) as
            begin
                select count(*) from items into :cnt;
                suspend;
            end
            """, 0, Token);

        var profiled = await QueryExecutionStats.RunFirebird5ProfilerAsync(
            editorConn, "select cnt from p_count_items", 10, Token);
        Assert.Single(profiled.Result.Rows);
        Assert.True(profiled.Report.ProfileId > 0);
        Assert.NotEmpty(profiled.Report.Lines);
        Assert.Contains(profiled.Report.Lines, l => l.RoutineName.Equals("P_COUNT_ITEMS", StringComparison.OrdinalIgnoreCase));
    }
}
