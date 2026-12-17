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
public sealed class TraceTests
{
    private const string Finish = """
        2026-12-17T12:07:53.7310 (20160:00000000041304C0) EXECUTE_STATEMENT_FINISH
        	C:\DATA\TRACE.FDB (ATT_3, SYSDBA:NONE, NONE, <internal>)
        		(TRA_9, CONCURRENCY | WAIT | READ_WRITE)

        Statement 104:
        -------------------------------------------------------------------------------
        select count(*) from t where v='y'
        ^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^
        PLAN (T INDEX (IXTRACE))
        1 records fetched
              12 ms, 3 read(s), 2369 fetch(es), 887 mark(s)
        """;

    private static TraceViewModel Create(FakeSession? session = null) =>
        new(new ActiveConnection(session ?? new FakeSession(), null), "Database");

    private static void Feed(TraceViewModel vm, string text)
    {
        foreach (var line in text.Split('\n'))
            vm.Accept(line.TrimEnd('\r'));
        vm.Flush();
    }

    [Fact]
    public void FlushLeavesAnUnchangedEventInPlace()
    {
        using var vm = Create();
        Feed(vm, Finish);
        var first = Assert.Single(vm.Events);

        vm.Flush();

        Assert.Same(first, Assert.Single(vm.Events));
    }

    [Fact]
    public void ParseReadsTimeKindSummaryAndDuration()
    {
        var traceEvent = TraceViewModel.Parse(Finish.Split('\n'));

        Assert.Equal("12:07:53.731", traceEvent.Time);
        Assert.Equal("EXECUTE_STATEMENT_FINISH", traceEvent.Kind);
        Assert.Equal("select count(*) from t where v='y'", traceEvent.Summary);
        Assert.Equal(12, traceEvent.Milliseconds);
        Assert.Contains("PLAN (T INDEX (IXTRACE))", traceEvent.Raw);
    }

    [Fact]
    public void EventsEndAtTheNextHeaderAndAUnknownEventKeepsItsRawText()
    {
        var vm = Create();

        Feed(vm, "Trace session ID 3 started\n2026-12-17T12:00:00.1000 (1:AA) TRACE_INIT\n\tSESSION_3 fs\n\n" +
                 "2026-12-17T12:00:01.2000 (1:AA) SOMETHING_NEW\n\tweird text we do not parse\n");

        Assert.Equal(["TRACE_INIT", "SOMETHING_NEW"], vm.Events.Select(traceEvent => traceEvent.Kind));
        Assert.Equal("SESSION_3 fs", vm.Events[0].Summary);
        Assert.Null(vm.Events[1].Milliseconds);
        Assert.Contains("weird text we do not parse", vm.Events[1].Raw);
        Assert.Equal(2, vm.CapturedCount);
    }

    [Fact]
    public void LinesThatArriveAfterTheEventWasShownUpdateItInsteadOfBeingLost()
    {
        var vm = Create();
        var lines = Finish.Split('\n');
        foreach (var line in lines[..^1])
            vm.Accept(line);
        vm.Flush();
        vm.SelectedEvent = Assert.Single(vm.Events);
        Assert.Null(vm.SelectedEvent.Milliseconds);

        vm.Accept(lines[^1]);
        vm.Flush();

        var shown = Assert.Single(vm.Events);
        Assert.Equal(12, shown.Milliseconds);
        Assert.Same(shown, vm.SelectedEvent);
        Assert.Equal(1, vm.CapturedCount);
    }

    [Fact]
    public void FilterNarrowsTheListAndClearsWithoutLosingTheCapture()
    {
        var vm = Create();
        Feed(vm, Finish + "\n2026-12-17T12:00:01.2000 (1:AA) ATTACH_DATABASE\n\tC:\\DATA\\TRACE.FDB\n");

        vm.Filter = "ixtrace";
        Assert.Equal("EXECUTE_STATEMENT_FINISH", Assert.Single(vm.Events).Kind);

        vm.Filter = string.Empty;
        Assert.Equal(2, vm.Events.Count);

        vm.ClearCommand.Execute(null);
        Assert.Empty(vm.Events);
    }

    [Fact]
    public void TheListIsBoundedAndKeepsTheNewest()
    {
        var vm = Create();
        for (var i = 0; i < TraceViewModel.MaxEvents + 5; i++)
            Feed(vm, $"2026-12-17T12:00:00.{i % 10000:D4} (1:AA) EVENT_{i}\n\tbody");

        Assert.Equal(TraceViewModel.MaxEvents, vm.Events.Count);
        Assert.Equal("EVENT_5", vm.Events[0].Kind);
        Assert.Equal($"EVENT_{TraceViewModel.MaxEvents + 4}", vm.Events[^1].Kind);
    }

    [Fact]
    public void StatementPlansAreHandedToTheIndexUsageEvidence()
    {
        var connection = new ActiveConnection(new FakeSession(), null);
        var vm = new TraceViewModel(connection, "Database");

        Feed(vm, Finish);

        Assert.True(IndexUsageEvidence.WasSeen(connection.Id, "IXTRACE"));
        IndexUsageEvidence.Clear(connection.Id);
    }

    [Theory]
    [InlineData(@"C:\Data\my.db.fdb", "my.db.fdb")]
    [InlineData(@"C:\Data\my-db.fdb", @"my\-db.fdb")]
    [InlineData("/var/lib/firebird/emp(1)_x.fdb", @"emp\(1\)\_x.fdb")]
    public void ConfigMatchesOnlyThisDatabasesFileName(string serverPath, string pattern)
    {
        var config = TraceViewModel.ConfigFor(serverPath);

        Assert.Contains(@"database = %[\\/]" + pattern + "\n", config.Replace("\r\n", "\n"));
        Assert.Contains("log_statement_finish = true", config);
        Assert.Contains("time_threshold = 0", config);
    }

    [Fact]
    public async Task StartAndStopEndTheSessionAndTheUtility()
    {
        var session = new FakeSession("C:/no/such/folder/trace.fdb", "")
        {
            Query = (_, _) => new QueryResultData { Columns = [], Rows = [["C:\\no\\such\\folder\\trace.fdb"]] },
        };
        var vm = Create(session);

        var run = vm.StartCommand.ExecuteAsync(null);
        await WaitAsync(() => vm.Status?.StartsWith("Tracing", StringComparison.Ordinal) == true || vm.Error is not null);

        Assert.Null(vm.Error);
        Assert.True(vm.IsRunning);
        Assert.True(vm.StopCommand.CanExecute(null));
        Assert.False(vm.StartCommand.CanExecute(null));

        vm.StopCommand.Execute(null);
        await run.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        Assert.False(vm.IsRunning);
        Assert.Equal(Strings.Trace_Stopped, vm.Status);
        Assert.True(vm.StartCommand.CanExecute(null));
        await vm.StopAsync();
    }

    internal static async Task WaitAsync(Func<bool> condition, Func<string>? detail = null, int seconds = 20)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition() && DateTime.UtcNow < until)
            await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.True(condition(), "Timed out waiting for the trace. " + detail?.Invoke());
    }

    [Theory]
    [InlineData(AppTheme.Forge)]
    [InlineData(AppTheme.Ignition)]
    [Trait("Category", "Snapshots")]
    public void ThemedViewResolvesBindings(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        // Disposed so its idle timer cannot fire on another thread while the grid is bound to the list.
        using var vm = Create();
        Feed(vm, Finish + "\n2026-12-17T12:00:01.2000 (1:AA) ERROR_AT_JPROVIDER_ATTACH\n\tC:\\DATA\\TRACE.FDB\n\t335544344 : I/O error\n");
        vm.SelectedEvent = vm.Events[0];

        var view = new TraceView { DataContext = vm };
        Assert.True(File.Exists(Snapshot.Render(view, theme, "trace-viewer")));
        foreach (var name in new[] { "StartButton", "ClearButton", "FilterBox", "EventsGrid" })
            Assert.True(view.FindName(name) is Control { Focusable: true, IsEnabled: true }, name);
        Assert.Empty(errors.Messages);
    });
}

[Collection(nameof(CoreRuntimeTests))]
public sealed class TraceDatabaseTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("firestudio-trace-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public TraceDatabaseTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        _root.Delete(recursive: true);
    }

    // Local ODS 12.0 files go through the bundled Firebird 3.0 engine, whose statements the trace does not see
    // (checked by hand), so only a Firebird 5 database is traced here.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AKnownStatementOnAnotherAttachmentIsCapturedWithItsStartFinishAndPlan(bool inMonitor)
    {
        var path = Path.Combine(_root.FullName, "traced.fdb");
        var settings = new ConnectionSettings { Database = path, User = "SYSDBA" };
        using var session = await new FirebirdConnector().CreateDatabaseAsync(settings, 8192, "UTF8", Token);
        using var worker = await session.OpenAnotherAsync(Token);
        using (var work = await worker.BeginTransactionAsync(TransactionIsolation.ReadCommitted, Token))
        {
            await work.ExecuteAsync("create table tr_probe (id integer not null primary key, grp integer)", cancellationToken: Token);
            await work.ExecuteAsync("create index ix_tr_grp on tr_probe (grp)", cancellationToken: Token);
            await work.ExecuteAsync("create procedure p_probe as begin end", cancellationToken: Token);
            await work.ExecuteAsync("create function f_probe returns integer as begin return 1; end", cancellationToken: Token);
            await work.CommitAsync(Token);
        }
        var connection = new ActiveConnection(session, null);
        using var monitor = inMonitor ? new SqlMonitorViewModel(connection, "Database") : null;
        using var vm = monitor?.LiveTrace ?? new TraceViewModel(connection, "Database");
        var analyzer = new CodeAnalyzerViewModel(connection, "Database");
        await analyzer.RefreshCommand.ExecuteAsync(null);
        Assert.Contains(analyzer.Findings, finding => finding.ObjectName == "P_PROBE");
        Assert.Contains(analyzer.Findings, finding => finding.ObjectName == "F_PROBE");

        var run = vm.StartCommand.ExecuteAsync(null);
        try
        {
            await TraceTests.WaitAsync(() => vm.Status?.StartsWith("Tracing", StringComparison.Ordinal) == true || vm.Error is not null);
            Assert.Null(vm.Error);
            // A connection that was open before the trace started can show only part of its first statement
            // (Firebird picks the session up lazily), so the marker statement runs three times and the last is checked.
            foreach (var n in new[] { 1, 2, 3 })
            {
                using var work = await worker.BeginTransactionAsync(TransactionIsolation.ReadCommitted, Token);
                await work.ExecuteAsync("execute procedure p_probe", cancellationToken: Token);
                await work.ExecuteAsync("select f_probe() from rdb$database", cancellationToken: Token);
                await work.ExecuteAsync($"select count(*) /* trace-marker{n} */ from tr_probe where grp = 1", cancellationToken: Token);
                await work.CommitAsync(Token);
            }
            await TraceTests.WaitAsync(() => vm.Events.ToArray().Count(e => e.Raw.Contains("trace-marker3 ", StringComparison.Ordinal)) >= 2,
                () => $"{vm.CapturedCount} events: {string.Join(", ", vm.Events.ToArray().Select(e => e.Kind))}");
        }
        finally
        {
            // Always end the session: a utility left running would outlive the test.
            await (monitor?.StopAsync() ?? vm.StopAsync());
            await run.WaitAsync(TimeSpan.FromSeconds(20), Token);
        }

        Assert.False(vm.IsRunning);
        var marked = vm.Events.Where(e => e.Raw.Contains("trace-marker3 ", StringComparison.Ordinal)).ToArray();
        Assert.Contains(marked, e => e.Kind == "EXECUTE_STATEMENT_START");
        var finish = Assert.Single(marked, e => e.Kind == "EXECUTE_STATEMENT_FINISH");
        Assert.NotNull(finish.Milliseconds);
        Assert.Contains("PLAN (TR_PROBE INDEX (IX_TR_GRP))", finish.Raw);
        Assert.True(IndexUsageEvidence.WasSeen(connection.Id, "IX_TR_GRP"));
        Assert.False(IndexUsageEvidence.WasSeen(connection.Id, "RDB$PRIMARY1"));
        IndexUsageEvidence.Clear(connection.Id);
        Assert.Contains(vm.Events, e => e.Kind == "EXECUTE_PROCEDURE_FINISH");
        Assert.Contains(vm.Events, e => e.Kind == "EXECUTE_FUNCTION_FINISH");
        await analyzer.RefreshCommand.ExecuteAsync(null);
        Assert.Null(analyzer.Error);
        Assert.DoesNotContain(analyzer.Findings, finding => finding.ObjectName is "P_PROBE" or "F_PROBE");
    }
}
