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

public sealed class IndexUsageEvidenceTests
{
    [Theory]
    [InlineData("PLAN (T INDEX (IXV))", "IXV")]
    [InlineData("PLAN JOIN (A ORDER IX_A, B INDEX (IX_B1, \"Mixed Case\"))", "IX_A,IX_B1,Mixed Case")]
    [InlineData("Select Expression\n    -> Table \"T\" Access By ID\n        -> Bitmap\n            -> Index \"IXV\" Range Scan (full match)", "IXV")]
    [InlineData("PLAN (T NATURAL)", "")]
    [InlineData("", "")]
    public void IndexesInReadsCompactAndDetailedPlans(string plan, string expected) =>
        Assert.Equal(expected.Length == 0 ? Array.Empty<string>() : expected.Split(','), IndexUsageEvidence.IndexesIn(plan));

    [Fact]
    public void EvidenceIsPerConnectionAndCaseInsensitive()
    {
        var one = Guid.NewGuid();
        IndexUsageEvidence.Record(one, "PLAN (T INDEX (IXV))");

        Assert.True(IndexUsageEvidence.WasSeen(one, "ixv"));
        Assert.False(IndexUsageEvidence.WasSeen(Guid.NewGuid(), "IXV"));
        IndexUsageEvidence.Clear(one);
        Assert.False(IndexUsageEvidence.WasSeen(one, "IXV"));
    }
}

[Collection(nameof(MotionSettings))]
public sealed class IndexStatisticsTests
{
    // Table, index, unique, inactive, statistics.
    private static QueryResultData Indexes() => new()
    {
        Columns = [],
        Rows =
        [
            ["ORDERS", "IX_ORDERS_CUSTOMER", 0L, 0L, 0.02],
            ["ORDERS", "IX_ORDERS_OLD", 0L, 1L, null],
            ["ORDERS", "RDB$PRIMARY7", 1L, 0L, 0.001],
            ["ORDERS", "IX_ORDERS_EXPR", 0L, 0L, 0.5],
        ],
    };

    private static QueryResultData Segments() => new()
    {
        Columns = [],
        Rows = [["IX_ORDERS_CUSTOMER", "CUSTOMER_ID"], ["IX_ORDERS_CUSTOMER", "ORDER_DATE"], ["IX_ORDERS_OLD", "NOTE"], ["RDB$PRIMARY7", "ID"]],
    };

    private static FakeSession MainSession(FakeSession? checker = null) => new()
    {
        Query = (sql, _) => sql.Contains("rdb$index_segments", StringComparison.Ordinal) ? Segments() : Indexes(),
        Another = checker,
    };

    private static IndexStatisticsViewModel Create(FakeSession session) => new(new ActiveConnection(session, null), "Database");

    [Fact]
    public async Task RefreshListsIndexesWithColumnsAndSelectivity()
    {
        var vm = Create(MainSession());

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        Assert.Equal(4, vm.Indexes.Count);
        var customer = vm.Indexes[0];
        Assert.Equal("CUSTOMER_ID, ORDER_DATE", customer.Columns);
        Assert.Equal(50, customer.DistinctKeys);
        Assert.Equal(Strings.Idx_UsageNone, customer.Usage);
        Assert.Equal(Strings.Idx_Inactive, vm.Indexes[1].State);
        Assert.Null(vm.Indexes[1].DistinctKeys);
        Assert.Equal(Strings.Idx_UsageInactive, vm.Indexes[1].Usage);
        Assert.Equal(Strings.Idx_Unique, vm.Indexes[2].Kind);
        Assert.Equal(Strings.Idx_Expression, vm.Indexes[3].Columns);
        Assert.False(vm.ShowEmpty);
    }

    [Fact]
    public async Task RecomputeSelectedQuotesTheNameCommitsAndReloads()
    {
        var session = MainSession();
        var vm = Create(session);
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.False(vm.RecomputeSelectedCommand.CanExecute(null));

        vm.SelectedIndex = vm.Indexes[0];
        Assert.True(vm.RecomputeSelectedCommand.CanExecute(null));
        await vm.RecomputeSelectedCommand.ExecuteAsync(null);

        var transaction = Assert.Single(session.Transactions);
        Assert.Equal(["set statistics index \"IX_ORDERS_CUSTOMER\""], transaction.ExecutedSql);
        Assert.True(transaction.Committed);
        Assert.Equal("IX_ORDERS_CUSTOMER", vm.SelectedIndex?.Name);
        Assert.Contains("1", vm.Status);

        vm.SelectedIndex = vm.Indexes[1];
        Assert.False(vm.RecomputeSelectedCommand.CanExecute(null));
    }

    [Fact]
    public async Task RecomputeAllSkipsInactiveIndexesAndAFailureShowsInline()
    {
        var session = MainSession();
        var vm = Create(session);
        await vm.RefreshCommand.ExecuteAsync(null);

        await vm.RecomputeAllCommand.ExecuteAsync(null);

        Assert.Equal(3, Assert.Single(session.Transactions).ExecutedSql.Count);
        Assert.DoesNotContain(session.Transactions[0].ExecutedSql, sql => sql.Contains("IX_ORDERS_OLD", StringComparison.Ordinal));

        session.TransactionFailure = new CoreException("no permission", CoreErrorKind.Database);
        await vm.RecomputeAllCommand.ExecuteAsync(null);
        Assert.Equal("no permission", vm.Error);
        Assert.True(vm.RecomputeAllCommand.CanExecute(null));
    }

    [Fact]
    public async Task CheckUsageMarksTheIndexesInThePlanAndClearForgetsThem()
    {
        var checker = new FakeSession
        {
            EstimatePlan = (_, _) => Task.FromResult(new ExecutionPlanData { Detailed = "", Compact = "PLAN (ORDERS INDEX (IX_ORDERS_CUSTOMER))" }),
        };
        var session = MainSession(checker);
        var vm = Create(session);
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.False(vm.CheckUsageCommand.CanExecute(null));

        vm.UsageSql = "select * from orders where customer_id = 1";
        await vm.CheckUsageCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        Assert.Contains("IX_ORDERS_CUSTOMER", vm.Status);
        Assert.Equal(Strings.Idx_UsageSeen, vm.Indexes[0].Usage);
        Assert.Equal(Strings.Idx_UsageNone, vm.Indexes[3].Usage);

        vm.ClearUsageCommand.Execute(null);
        Assert.Equal(Strings.Idx_UsageNone, vm.Indexes[0].Usage);
    }

    [Fact]
    public async Task CheckUsageWithNoPlanReportsItInsteadOfClaimingNoUsage()
    {
        var vm = Create(MainSession(new FakeSession()));
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.UsageSql = "create table x (i int)";

        await vm.CheckUsageCommand.ExecuteAsync(null);

        Assert.Equal(Strings.Idx_NoPlan, vm.Error);
        Assert.All(vm.Indexes.Where(index => !index.Inactive), index => Assert.Equal(Strings.Idx_UsageNone, index.Usage));
    }

    [Theory]
    [InlineData(AppTheme.Forge)]
    [InlineData(AppTheme.Ignition)]
    [Trait("Category", "Snapshots")]
    public void ThemedViewResolvesBindings(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var vm = Create(MainSession());
        vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        vm.SelectedIndex = vm.Indexes[0];
        vm.UsageSql = "select * from orders where customer_id = 1";

        var view = new IndexStatisticsView { DataContext = vm };
        Assert.True(File.Exists(Snapshot.Render(view, theme, "index-statistics")));
        foreach (var name in new[] { "RefreshButton", "RecomputeSelectedButton", "RecomputeAllButton", "CheckUsageButton", "UsageBox" })
            Assert.True(view.FindName(name) is Control { Focusable: true, IsTabStop: true, IsEnabled: true }, name);
        Assert.Empty(errors.Messages);
    });
}

[Collection(nameof(CoreRuntimeTests))]
public sealed class IndexStatisticsDatabaseTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("firestudio-index-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public IndexStatisticsDatabaseTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        _root.Delete(recursive: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RecomputeChangesAStaleSelectivityAndAPlanMarksTheIndexUsed(bool legacy)
    {
        var path = Path.Combine(_root.FullName, "index.fdb");
        var settings = new ConnectionSettings { Database = path, User = "SYSDBA" };
        var connector = new FirebirdConnector();
        if (legacy)
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), path);
        using var session = legacy ? await connector.ConnectAsync(settings, Token)
            : await connector.CreateDatabaseAsync(settings, 8192, "UTF8", Token);
        using (var work = await session.BeginTransactionAsync(TransactionIsolation.ReadCommitted, Token))
        {
            await work.ExecuteAsync("create table idx_probe (id integer not null primary key, grp integer)", cancellationToken: Token);
            await work.ExecuteAsync("create index ix_probe_grp on idx_probe (grp)", cancellationToken: Token);
            await work.CommitAsync(Token);
        }
        using (var work = await session.BeginTransactionAsync(TransactionIsolation.ReadCommitted, Token))
        {
            await work.ExecuteAsync("insert into idx_probe select row_number() over (), mod(row_number() over (), 2) from rdb$types", cancellationToken: Token);
            await work.CommitAsync(Token);
        }
        var connection = new ActiveConnection(session, null);
        var vm = new IndexStatisticsViewModel(connection, "Database");

        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        var before = Assert.Single(vm.Indexes, index => index.Name == "IX_PROBE_GRP");
        Assert.Equal("GRP", before.Columns);
        Assert.NotEqual(2, before.DistinctKeys);

        vm.SelectedIndex = before;
        await vm.RecomputeSelectedCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        var after = Assert.Single(vm.Indexes, index => index.Name == "IX_PROBE_GRP");
        Assert.Equal(2, after.DistinctKeys);

        vm.UsageSql = "select id from idx_probe where grp = 1";
        await vm.CheckUsageCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        Assert.Equal(Strings.Idx_UsageSeen, Assert.Single(vm.Indexes, index => index.Name == "IX_PROBE_GRP").Usage);
        Assert.All(vm.Indexes.Where(index => index.Name != "IX_PROBE_GRP"), index => Assert.Equal(Strings.Idx_UsageNone, index.Usage));
        IndexUsageEvidence.Clear(connection.Id);
        // The checker holds its own attachment, which would keep the file open.
        connection.Checker.Dispose();
    }
}
