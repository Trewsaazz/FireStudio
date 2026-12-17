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

[Collection(nameof(MotionSettings))]
public sealed class SqlMonitorTests
{
    private static readonly DateTime Start = new(2026, 12, 17, 9, 30, 0);

    // Statement id, attachment id, transaction id, user, state, started, elapsed seconds, SQL text.
    private static QueryResultData Sample() => new()
    {
        Columns = [],
        Rows =
        [
            [11L, 24L, 4294967300L, "ALICE", 1L, Start, 7L, "select *\n  from big_table\n where x > 1"],
            [12L, 25L, 4294967301L, "BOB", 2L, Start, 3L, "select * from orders"],
            [13L, 26L, null, "ALICE", 0L, null, null, "select 1 from rdb$database"],
        ],
    };

    private static SqlMonitorViewModel Create(FakeSession session) =>
        new(new ActiveConnection(session, null), "Database");

    [Fact]
    public async Task RefreshShowsRunningAndStalledStatementsAndHidesIdleOnes()
    {
        var observer = new FakeSession { TransactionQuery = (_, _) => Sample() };
        using var vm = Create(new FakeSession { Another = observer });

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        Assert.Equal([11L, 12L], vm.Statements.Select(statement => statement.Id));
        var running = vm.Statements[0];
        Assert.Equal(Strings.Monitor_Active, running.StateLabel);
        Assert.Equal(Strings.Monitor_Stalled, vm.Statements[1].StateLabel);
        Assert.Equal(TimeSpan.FromSeconds(7), running.Elapsed);
        Assert.Equal(4294967300L, running.TransactionId);
        Assert.Equal("select * from big_table where x > 1", running.SqlPreview);
        Assert.Contains("\n", running.SqlText);
        var snapshot = Assert.Single(observer.Transactions);
        Assert.Equal(TransactionIsolation.Snapshot, snapshot.Isolation);
        Assert.Contains("mon$statements", Assert.Single(snapshot.ExecutedSql));
        Assert.Contains("<> current_connection", snapshot.ExecutedSql[0]);
        Assert.Equal(1, snapshot.DisposeCount);
    }

    [Fact]
    public async Task ShowIdleAddsPreparedStatementsWithoutReadingAgain()
    {
        var observer = new FakeSession { TransactionQuery = (_, _) => Sample() };
        using var vm = Create(new FakeSession { Another = observer });
        await vm.RefreshCommand.ExecuteAsync(null);

        vm.ShowIdle = true;

        Assert.Equal(3, vm.Statements.Count);
        var idle = vm.Statements[2];
        Assert.Equal(Strings.Monitor_Idle, idle.StateLabel);
        Assert.Null(idle.TransactionId);
        Assert.Null(idle.Started);
        Assert.Null(idle.Elapsed);
        Assert.Single(observer.Transactions);

        vm.ShowIdle = false;
        Assert.Equal(2, vm.Statements.Count);
    }

    [Fact]
    public async Task SelectionSurvivesARefreshWhileTheStatementIsStillThereAndClearsWhenItEnds()
    {
        var rows = Sample();
        var observer = new FakeSession { TransactionQuery = (_, _) => rows };
        using var vm = Create(new FakeSession { Another = observer });
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedStatement = vm.Statements[1];

        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(12L, vm.SelectedStatement?.Id);

        rows = new QueryResultData { Columns = [], Rows = [Sample().Rows[0]] };
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Null(vm.SelectedStatement);
        Assert.Equal(11L, Assert.Single(vm.Statements).Id);
    }

    [Fact]
    public async Task NothingRunningShowsTheEmptyMessageAndAFailureKeepsTheLastResult()
    {
        var observer = new FakeSession { TransactionQuery = (_, _) => new QueryResultData { Columns = [], Rows = [] } };
        using var vm = Create(new FakeSession { Another = observer });
        Assert.False(vm.ShowEmpty);

        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.True(vm.ShowEmpty);

        observer.TransactionQuery = (_, _) => Sample();
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.False(vm.ShowEmpty);
        var last = vm.LastRefresh;

        observer.TransactionFailure = new CoreException("Monitoring query failed", CoreErrorKind.Database);
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("Monitoring query failed", vm.Error);
        Assert.Equal(2, vm.Statements.Count);
        Assert.Equal(last, vm.LastRefresh);
    }

    [Fact]
    public async Task CloseCancelsTheRefreshAndDiscardsLateResults()
    {
        var pending = new TaskCompletionSource<QueryResultData>(TaskCreationOptions.RunContinuationsAsynchronously);
        var observer = new FakeSession { TransactionPending = pending, TransactionPendingIgnoresCancel = true };
        using var vm = Create(new FakeSession { Another = observer });
        var refresh = vm.RefreshCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy);
        Assert.False(vm.RefreshCommand.CanExecute(null));

        var stopping = vm.StopAsync();
        Assert.False(stopping.IsCompleted);
        pending.SetResult(Sample());
        await stopping.WaitAsync(TestContext.Current.CancellationToken);

        Assert.True(refresh.IsCompletedSuccessfully);
        Assert.Empty(vm.Statements);
        Assert.Null(vm.LastRefresh);
        Assert.Equal(1, observer.DisposeCount);
    }

    [Theory]
    [InlineData(AppTheme.Forge)]
    [InlineData(AppTheme.Ignition)]
    [Trait("Category", "Snapshots")]
    public void ThemedViewResolvesBindingsWithAStatementSelected(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var observer = new FakeSession { TransactionQuery = (_, _) => Sample() };
        using var vm = Create(new FakeSession { Another = observer });
        vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        vm.SelectedStatement = vm.Statements[0];

        var view = new SqlMonitorView { DataContext = vm };
        Assert.True(File.Exists(Snapshot.Render(view, theme, "sql-monitor")));
        foreach (var name in new[] { "RefreshButton", "AutoRefreshCheckBox", "ShowIdleCheckBox" })
            Assert.True(view.FindName(name) is Control { Focusable: true, IsTabStop: true, IsEnabled: true }, name);
        var sql = Assert.IsType<TextBox>(view.FindName("SqlBox"));
        Assert.Contains("big_table", sql.Text);
        vm.LiveTrace.Accept("2026-12-17T12:07:53.731 (1:AA) EXECUTE_STATEMENT_FINISH");
        vm.LiveTrace.Accept("select * from quick_query");
        vm.LiveTrace.Flush();
        var liveView = new SqlMonitorView { DataContext = vm };
        var tab = Assert.IsType<TabItem>(liveView.FindName("LiveEventsTab"));
        tab.IsSelected = true;
        var events = Assert.IsType<TraceView>(tab.Content);
        Assert.True(File.Exists(Snapshot.Render(liveView, theme, "sql-monitor-live-events")));
        var grid = Assert.IsType<DataGrid>(events.FindName("EventsGrid"));
        Assert.Equal("select * from quick_query", Assert.IsType<TraceEvent>(Assert.Single(grid.Items.Cast<object>())).Summary);
        Assert.Empty(errors.Messages);
    });
}

[Collection(nameof(CoreRuntimeTests))]
public sealed class SqlMonitorDatabaseTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("firestudio-sqlmonitor-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public SqlMonitorDatabaseTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        _root.Delete(recursive: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunningStatementOnAnotherAttachmentIsSeenWithItsSqlAndGoneAfterItStops(bool legacy)
    {
        var path = Path.Combine(_root.FullName, "sqlmonitor.fdb");
        var settings = new ConnectionSettings { Database = path, User = "SYSDBA" };
        var connector = new FirebirdConnector();
        if (legacy)
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), path);
        using var session = legacy ? await connector.ConnectAsync(settings, Token)
            : await connector.CreateDatabaseAsync(settings, 8192, "UTF8", Token);
        using var worker = await session.OpenAnotherAsync(Token);
        using var vm = new SqlMonitorViewModel(new ActiveConnection(session, null), "Database");
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.Empty(vm.Statements);

        // A four-way cross join runs long enough to be sampled; the test cancels it once it has been seen.
        const string Marker = "select count(*) /* sql-monitor-test */ from rdb$fields a, rdb$fields b, rdb$fields c, rdb$fields d";
        using var work = await worker.BeginTransactionAsync(TransactionIsolation.Snapshot, Token);
        var identity = await work.ExecuteAsync("select current_connection from rdb$database", cancellationToken: Token);
        var attachment = (long)Assert.Single(identity.Rows)[0]!;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var running = Task.Run(async () =>
        {
            try { await work.ExecuteAsync(Marker, cancellationToken: stop.Token); }
            catch (Exception error) when (error is OperationCanceledException or CoreException) { }
        }, Token);

        MonitoredStatement? seen = null;
        for (var attempt = 0; attempt < 50 && seen is null; attempt++)
        {
            await vm.RefreshCommand.ExecuteAsync(null);
            Assert.Null(vm.Error);
            seen = vm.Statements.FirstOrDefault(statement => statement.AttachmentId == attachment);
            if (seen is null)
                await Task.Delay(100, Token);
        }

        Assert.NotNull(seen);
        Assert.Contains("sql-monitor-test", seen.SqlText);
        Assert.Equal("SYSDBA", seen.User);
        Assert.Equal(1, seen.State);
        Assert.NotNull(seen.Started);
        Assert.DoesNotContain(vm.Statements, statement => statement.SqlText.Contains("mon$statements"));

        await stop.CancelAsync();
        await running;
        await work.RollbackAsync(Token);
        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        Assert.DoesNotContain(vm.Statements, statement => statement.AttachmentId == attachment && statement.State == 1);
    }
}
