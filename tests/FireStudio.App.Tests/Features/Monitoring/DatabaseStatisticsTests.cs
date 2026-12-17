using System.IO;
using System.Windows.Controls;
using FireStudio.App.Connections;
using FireStudio.App.Features.Monitoring;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.App.Tests.Snapshots;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Monitoring;

public sealed class GstatReportTests
{
    private const string Sample = """
        Analyzing database pages ...
        T (128)
            Average record length: 14.00, total records: 295
            Average version length: 9.00, total versions: 12, max versions: 3
            Average fragment length: 0.00, total fragments: 4, max fragments: 1
            Data pages: 3, average fill: 37%
            Fill distribution:
        	 0 - 19% = 1

            Index IXV (1)
        	Root page: 229, depth: 2, leaf buckets: 7, nodes: 295
        	Average node length: 3.00, total dup: 294, max dup: 290
        	Clustering factor: 3, ratio: 0.01
        	Fill distribution:

            Index RDB$PRIMARY1 (0)
        	Root page: 228, depth: 1, leaf buckets: 1, nodes: 295
        	Average node length: 4.01, total dup: 0, max dup: 0
        	Clustering factor: 3, ratio: 0.50

        "My Table" (130)
            Average record length: 0.00, total records: 0
            Data pages: 1, average fill: 0%
        Gstat completion time Thu Dec 17 12:10:58 2026
        """;

    [Fact]
    public void ParseReadsTablesAndTheirIndexes()
    {
        var (tables, indexes) = GstatReport.Parse(Sample.Split('\n'));

        Assert.Equal(["T", "\"My Table\""], tables.Select(table => table.Name));
        var t = tables[0];
        Assert.Equal((295L, 12L, 3L, 4L, 3L, 37L), (t.Records, t.Versions, t.MaxVersions, t.Fragments, t.DataPages, t.AverageFill));
        Assert.Equal(["IXV", "RDB$PRIMARY1"], indexes.Select(index => index.Name));
        var ixv = indexes[0];
        Assert.Equal("T", ixv.Table);
        Assert.Equal((2L, 7L, 295L, 294L, 290L), (ixv.Depth, ixv.LeafBuckets, ixv.Nodes, ixv.Duplicates, ixv.MaxDuplicates));
        Assert.Equal(0.01, ixv.ClusteringRatio);
        Assert.Equal(0.50, indexes[1].ClusteringRatio);
    }

    [Fact]
    public void ParseOfNothingIsEmpty()
    {
        var (tables, indexes) = GstatReport.Parse(["Database \"x.fdb\"", "Gstat completion time"]);
        Assert.Empty(tables);
        Assert.Empty(indexes);
    }
}

[Collection(nameof(MotionSettings))]
public sealed class DatabaseStatisticsTests
{
    // Page size, pages, oldest transaction, oldest active, oldest snapshot, next transaction, buffers,
    // sweep interval, then four I/O and eight record counters.
    private static QueryResultData Sample() => new()
    {
        Columns = [],
        Rows = [[8192L, 240L, 12L, 13L, 14L, 20L, 256L, 20000L, 5L, 6L, 7L, 8L, 1L, 2L, 3L, 4L, 5L, 6L, 7L, 8L]],
    };

    private static DatabaseStatisticsViewModel Create(FakeSession session) =>
        new(new ActiveConnection(session, null), "Database");

    [Fact]
    public async Task RefreshShowsTheCountersAndTheTransactionGaps()
    {
        var observer = new FakeSession { TransactionQuery = (_, _) => Sample() };
        using var vm = Create(new FakeSession { Another = observer });

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        Assert.Equal(22, vm.Counters.Count);
        long Value(string label) => vm.Counters.Single(counter => counter.Label == label).Value;
        Assert.Equal(240, Value(Strings.Stat_AllocatedPages));
        Assert.Equal(7, Value(Strings.Stat_ActiveGap));
        Assert.Equal(2, Value(Strings.Stat_SweepGap));
        Assert.Equal(8, Value(Strings.Stat_Expunges));
        Assert.Contains("mon$database", Assert.Single(Assert.Single(observer.Transactions).ExecutedSql));
        Assert.False(vm.ShowEmpty);
    }

    [Fact]
    public async Task ReportOnAnUnreachableDatabaseShowsTheErrorAndKeepsTheCounters()
    {
        var observer = new FakeSession { TransactionQuery = (_, _) => Sample() };
        using var vm = Create(new FakeSession("C:/no/such/folder/missing.fdb", "") { Another = observer });
        await vm.RefreshCommand.ExecuteAsync(null);

        await vm.RunReportCommand.ExecuteAsync(null);

        Assert.False(string.IsNullOrWhiteSpace(vm.ReportError));
        Assert.Empty(vm.Tables);
        Assert.False(vm.IsReportRunning);
        Assert.True(vm.RunReportCommand.CanExecute(null));
        Assert.Equal(22, vm.Counters.Count);
    }

    [Fact]
    public async Task CancellingTheReportEndsItQuietly()
    {
        using var vm = Create(new FakeSession("C:/no/such/folder/missing.fdb", ""));

        var run = vm.RunReportCommand.ExecuteAsync(null);
        Assert.True(vm.IsReportRunning);
        Assert.True(vm.CancelReportCommand.CanExecute(null));
        vm.CancelReportCommand.Execute(null);
        await run;

        Assert.False(vm.IsReportRunning);
        Assert.Null(vm.ReportError);
        Assert.Null(vm.ReportStatus);
    }

    [Theory]
    [InlineData(AppTheme.Forge)]
    [InlineData(AppTheme.Ignition)]
    [Trait("Category", "Snapshots")]
    public void ThemedViewResolvesBindings(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var observer = new FakeSession { TransactionQuery = (_, _) => Sample() };
        using var vm = Create(new FakeSession("C:/no/such/folder/missing.fdb", "") { Another = observer });
        vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        vm.RunReportCommand.ExecuteAsync(null).GetAwaiter().GetResult();

        var view = new DatabaseStatisticsView { DataContext = vm };
        Assert.True(File.Exists(Snapshot.Render(view, theme, "database-statistics")));
        foreach (var name in new[] { "RefreshButton", "AutoRefreshCheckBox", "RunReportButton" })
            Assert.True(view.FindName(name) is Control { Focusable: true, IsTabStop: true, IsEnabled: true }, name);
        Assert.Empty(errors.Messages);
    });
}

[Collection(nameof(CoreRuntimeTests))]
public sealed class DatabaseStatisticsDatabaseTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("firestudio-stats-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public DatabaseStatisticsDatabaseTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        _root.Delete(recursive: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CountersAndThePhysicalReportReadARealDatabase(bool legacy)
    {
        var path = Path.Combine(_root.FullName, "stats.fdb");
        var settings = new ConnectionSettings { Database = path, User = "SYSDBA" };
        var connector = new FirebirdConnector();
        if (legacy)
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), path);
        using var session = legacy ? await connector.ConnectAsync(settings, Token)
            : await connector.CreateDatabaseAsync(settings, 8192, "UTF8", Token);
        using (var work = await session.BeginTransactionAsync(TransactionIsolation.ReadCommitted, Token))
        {
            await work.ExecuteAsync("create table stat_probe (id integer not null primary key, note varchar(40))", cancellationToken: Token);
            await work.CommitAsync(Token);
        }
        using (var work = await session.BeginTransactionAsync(TransactionIsolation.ReadCommitted, Token))
        {
            await work.ExecuteAsync("insert into stat_probe select row_number() over (), 'x' from rdb$types", cancellationToken: Token);
            await work.ExecuteAsync("update stat_probe set note = 'y'", cancellationToken: Token);
            await work.CommitAsync(Token);
        }
        var rows = Convert.ToInt64((await session.ExecuteAsync("select count(*) from stat_probe", cancellationToken: Token)).Rows[0][0]);
        using var vm = new DatabaseStatisticsViewModel(new ActiveConnection(session, null), "Database");

        await vm.RefreshCommand.ExecuteAsync(null);
        await vm.RunReportCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        Assert.Null(vm.ReportError);
        long Value(string label) => vm.Counters.Single(counter => counter.Label == label).Value;
        Assert.Equal(8192, Value(Strings.Stat_PageSize));
        Assert.True(Value(Strings.Stat_AllocatedPages) > 0);
        Assert.True(Value(Strings.Stat_NextTransaction) > Value(Strings.Stat_OldestTransaction));
        var table = Assert.Single(vm.Tables, candidate => candidate.Name == "STAT_PROBE");
        Assert.Equal(rows, table.Records);
        Assert.True(table.DataPages >= 1);
        Assert.Contains(vm.Indexes, index => index.Table == "STAT_PROBE" && index.Name.StartsWith("RDB$PRIMARY", StringComparison.Ordinal));
        Assert.Contains("STAT_PROBE", vm.ReportText);
        Assert.NotNull(vm.ReportStatus);
    }
}
