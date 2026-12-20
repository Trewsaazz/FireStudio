using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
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
public sealed class ActiveTransactionsTests
{
    private static QueryResultData Sample() => new()
    {
        Columns = [],
        Rows = [[4294967300L, 24L, "ALICE", 0L, new DateTime(2026, 12, 15, 16, 0, 0), 42L, 4L, 1L]],
    };

    private static ActiveTransactionsViewModel Create(FakeSession session) =>
        new(new ActiveConnection(session, null), "Database");

    [Fact]
    public async Task RefreshClosesEachSnapshotAndKeepsTheLastResultUntilRetrySucceeds()
    {
        var observer = new FakeSession { TransactionQuery = (_, _) => Sample() };
        var session = new FakeSession { Another = observer };
        using var vm = Create(session);

        await vm.RefreshCommand.ExecuteAsync(null);

        var row = Assert.Single(vm.Transactions);
        Assert.Equal(4294967300L, row.Id);
        Assert.Equal(TimeSpan.FromSeconds(42), row.Age);
        Assert.Equal(Strings.Monitor_Idle, row.StateLabel);
        Assert.Equal(Strings.Monitor_ReadCommittedReadConsistency, row.IsolationLabel);
        Assert.Equal(Strings.Monitor_ReadOnly, row.AccessLabel);
        var lastRefresh = Assert.IsType<DateTimeOffset>(vm.LastRefresh);
        var snapshot = Assert.Single(observer.Transactions);
        Assert.Equal(TransactionIsolation.Snapshot, snapshot.Isolation);
        Assert.Contains("<> current_connection", Assert.Single(snapshot.ExecutedSql));
        Assert.Equal(1, snapshot.DisposeCount);

        observer.BeginTransactionFailure = new CoreException("Monitoring attachment lost", CoreErrorKind.Database);
        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Same(row, Assert.Single(vm.Transactions));
        Assert.Equal(lastRefresh, vm.LastRefresh);
        Assert.Equal("Monitoring attachment lost", vm.Error);
        Assert.Equal(1, observer.DisposeCount);

        var replacement = new FakeSession();
        session.Another = replacement;
        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(2, session.OpenAnotherCalls);
        Assert.Null(vm.Error);
        Assert.Equal(1, Assert.Single(replacement.Transactions).DisposeCount);
        Assert.True(vm.ShowEmpty);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CloseCancelsTheRefreshAndDiscardsAnUncooperativeResult(bool ignoresCancellation)
    {
        var pending = new TaskCompletionSource<QueryResultData>(TaskCreationOptions.RunContinuationsAsynchronously);
        var observer = new FakeSession { TransactionPending = pending, TransactionPendingIgnoresCancel = ignoresCancellation };
        using var vm = Create(new FakeSession { Another = observer });
        var refresh = vm.RefreshCommand.ExecuteAsync(null);
        var snapshot = Assert.Single(observer.Transactions);
        Assert.True(vm.IsBusy);
        Assert.False(vm.RefreshCommand.CanExecute(null));

        var stopping = vm.StopAsync();
        if (ignoresCancellation)
        {
            Assert.False(stopping.IsCompleted);
            Assert.Equal(0, observer.DisposeCount);
            pending.SetResult(Sample());
        }
        await stopping.WaitAsync(TestContext.Current.CancellationToken);

        Assert.True(refresh.IsCompletedSuccessfully);
        Assert.Equal(ignoresCancellation ? 0 : 1, snapshot.CancelledCount);
        Assert.Equal(1, snapshot.DisposeCount);
        Assert.Equal(1, observer.DisposeCount);
        Assert.Empty(vm.Transactions);
        Assert.Null(vm.LastRefresh);
        Assert.False(vm.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public void AutoRefreshOnlyPollsWhileTheDocumentIsSelected() => Sta.Run(() =>
    {
        var observer = new FakeSession();
        using var vm = Create(new FakeSession { Another = observer });
        vm.PollInterval = TimeSpan.FromMilliseconds(50);
        vm.AutoRefresh = true;
        WaitForDispatcher(TimeSpan.FromMilliseconds(180));
        Assert.Empty(observer.Transactions);

        var captured = new DispatcherFrame();
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        timeout.Tick += (_, _) => captured.Continue = false;
        observer.TransactionQuery = (_, _) =>
        {
            vm.SetSelected(false);
            captured.Continue = false;
            return Sample();
        };
        vm.SetSelected(true);
        timeout.Start();
        Dispatcher.PushFrame(captured);
        timeout.Stop();
        Assert.Single(vm.Transactions);
        Assert.Single(observer.Transactions);
    });

    private static void WaitForDispatcher(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = duration };
        timer.Tick += (_, _) => frame.Continue = false;
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    [Theory]
    [InlineData(AppTheme.Forge)]
    [InlineData(AppTheme.Ignition)]
    [Trait("Category", "Snapshots")]
    public void ThemedGridResolvesBindingsWithRowsAndRefreshError(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var observer = new FakeSession { TransactionQuery = (_, _) => Sample() };
        using var vm = Create(new FakeSession { Another = observer });
        vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        observer.TransactionFailure = new CoreException("Monitoring query failed", CoreErrorKind.Database);
        vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();

        var view = new ActiveTransactionsView { DataContext = vm };
        Assert.True(File.Exists(Snapshot.Render(view, theme, "active-transactions")));
        var refresh = Assert.IsType<Button>(view.FindName("RefreshButton"));
        var autoRefresh = Assert.IsType<CheckBox>(view.FindName("AutoRefreshCheckBox"));
        Assert.True(refresh is { Focusable: true, IsTabStop: true, IsEnabled: true });
        Assert.True(autoRefresh is { Focusable: true, IsTabStop: true, IsEnabled: true });
        Assert.Empty(errors.Messages);
    });
}

[Collection(nameof(CoreRuntimeTests))]
public sealed class ActiveTransactionsDatabaseTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("firestudio-monitor-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ActiveTransactionsDatabaseTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        _root.Delete(recursive: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OpenTransactionAppearsAndDisappearsAcrossSnapshots(bool legacy)
    {
        var path = Path.Combine(_root.FullName, "monitor.fdb");
        var settings = new ConnectionSettings { Database = path, User = "SYSDBA" };
        var connector = new FirebirdConnector();
        if (legacy)
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), path);
        using var session = legacy ? await connector.ConnectAsync(settings, Token)
            : await connector.CreateDatabaseAsync(settings, 8192, "UTF8", Token);
        using var worker = await session.OpenAnotherAsync(Token);
        using var vm = new ActiveTransactionsViewModel(new ActiveConnection(session, null), "Database");
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.Empty(vm.Transactions);

        using var work = await worker.BeginTransactionAsync(TransactionIsolation.Snapshot, Token);
        var identity = await work.ExecuteAsync("select current_transaction, current_connection from rdb$database",
            cancellationToken: Token);
        var ids = Assert.Single(identity.Rows);

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        var observed = Assert.Single(vm.Transactions);
        Assert.Equal((long)ids[0]!, observed.Id);
        Assert.Equal((long)ids[1]!, observed.AttachmentId);
        Assert.Equal("SYSDBA", observed.User);
        Assert.Equal(0, observed.State);
        Assert.Equal(1, observed.Isolation);
        Assert.False(observed.ReadOnly);
        Assert.NotEqual(default, observed.Started);
        Assert.True(observed.Age >= TimeSpan.Zero);

        await work.CommitAsync(Token);
        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        Assert.Empty(vm.Transactions);
        Assert.True(vm.ShowEmpty);
    }
}
