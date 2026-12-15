using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SqlEditor;

[Collection(nameof(CoreRuntimeTests))]
public sealed class SqlEditorScriptRunDatabaseTests : IAsyncDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"firestudio-script-db-{Guid.NewGuid():N}");
    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);
    private readonly FakeDialogService _dialogs = new();
    private readonly FirebirdConnector _connector = new();
    private readonly List<SqlEditorViewModel> _editors = [];

    public SqlEditorScriptRunDatabaseTests()
    {
        Directory.CreateDirectory(_directory);
        CoreRuntime.Initialize((_, _, _) => { });
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var editor in _editors)
            editor.Dispose();
        try
        {
            await Task.WhenAll(_editors.Select(editor => editor.WhenFileConnectionClosed)).WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            _connections.Dispose();
            CoreRuntime.Shutdown();
        }
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private async Task<SqlEditorViewModel> OpenEditorAsync(string dbPath, bool isEngine12Fixture = false)
    {
        if (isEngine12Fixture)
        {
            var fixture = Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb");
            File.Copy(fixture, dbPath, overwrite: true);
            var settings = new ConnectionSettings { Database = dbPath, User = "SYSDBA", Charset = "UTF8" };
            var session = await _connector.ConnectAsync(settings);
            var active = _connections.Add(session);
            var editor = new SqlEditorViewModel(_connections, active, Path.GetFileName(dbPath), _editors.Count + 1, _dialogs);
            _editors.Add(editor);
            return editor;
        }
        else
        {
            var settings = new ConnectionSettings { Database = dbPath, User = "SYSDBA", Charset = "UTF8" };
            var session = await _connector.CreateDatabaseAsync(settings, 8192, "UTF8");
            var active = _connections.Add(session);
            var editor = new SqlEditorViewModel(_connections, active, Path.GetFileName(dbPath), _editors.Count + 1, _dialogs);
            _editors.Add(editor);
            return editor;
        }
    }

    // The same workload as ScriptRunnerDatabaseTests.FileRun_EmbeddedInsertBenchmark, through the Run Script
    // File document: log rows, progress and result marshalling are attached. Compare the two reports.
    [Fact]
    public async Task FileRun_UiAttachedBenchmark()
    {
        const int rows = 5000;
        var token = TestContext.Current.CancellationToken;
        var editor = await OpenEditorAsync(Path.Combine(_directory, "bench.fdb"));
        var session = editor.Connection!.Session;
        await session.ExecuteAsync("create table bench (id integer primary key)", cancellationToken: token);
        var path = Path.Combine(_directory, "benchmark.sql");
        await File.WriteAllLinesAsync(path, Enumerable.Range(1, rows).Select(i => $"insert into bench values ({i});"), token);
        editor.ConfigureFileRun(path, new System.Text.UTF8Encoding(false, true), new FileInfo(path).Length);
        editor.ScriptMode = ScriptMode.OneTransaction;
        editor.ScriptAtEnd = ScriptAtEnd.CommitIfNoErrors;

        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await editor.RunScriptCommand.ExecuteAsync(null);
        clock.Stop();
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;

        Assert.Equal(0, editor.ScriptErrorCount);
        var count = (await session.ExecuteAsync("select count(*) from bench", cancellationToken: token)).Rows.Single();
        Assert.Equal(rows, Convert.ToInt32(count[0]));
        var rate = rows / clock.Elapsed.TotalSeconds;
        var report = $"UI-ATTACHED {rows} inserts; {new FileInfo(path).Length} bytes; analysis + execution + commit {clock.Elapsed.TotalSeconds:F3} s; " +
            $"{rate:F0} inserts/s; allocated {allocated} bytes ({allocated / rows} per insert); summary: {editor.Summary}";
        TestContext.Current.TestOutputHelper!.WriteLine(report);
        if (double.TryParse(Environment.GetEnvironmentVariable("FIRESTUDIO_BENCHMARK_MIN_RATE"), out var minimum))
            Assert.True(rate >= minimum, report);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunScript_WithDdlDmlMultipleSelectsAndLoadMore_WorksOnBothEngines(bool engine12)
    {
        var dbPath = Path.Combine(_directory, engine12 ? "ods12.fdb" : "ods13.fdb");
        var editor = await OpenEditorAsync(dbPath, engine12);
        editor.ScriptRowsPerResult = 2;
        editor.ScriptAtEnd = ScriptAtEnd.LeaveOpen;
        editor.Text = """
            create table script_items (id integer not null primary key, name varchar(20));
            insert into script_items values (1, 'one');
            insert into script_items values (2, 'two');
            insert into script_items values (3, 'three');
            select count(*) as cnt from script_items;
            select id, name from script_items order by id;
            """;

        await editor.RunScriptCommand.ExecuteAsync(null);

        Assert.Equal(0, editor.LogErrorCount);
        Assert.Equal(6, editor.LogCount);
        Assert.Equal(3, editor.OutputTabs.Count); // Results 1, Results 2, Log
        Assert.Equal("Results 2", editor.SelectedOutputTab!.Header);
        Assert.Equal(2, editor.ResultRows.Count);
        Assert.True(editor.HasMoreRows);

        await editor.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal(3, editor.ResultRows.Count);
        Assert.False(editor.HasMoreRows);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckerPlan_PreservesTheEditorsTransactionAndResults(bool engine12)
    {
        var editor = await OpenEditorAsync(Path.Combine(_directory, "plan.fdb"), engine12);
        var connection = editor.Connection!;
        var token = TestContext.Current.CancellationToken;
        await connection.Session.ExecuteAsync("create table plan_data (id integer primary key, amount integer)", cancellationToken: token);
        await connection.Session.ExecuteAsync("insert into plan_data values (1, 10)", cancellationToken: token);

        editor.CheckAsYouType = false;
        editor.AutoCommit = false;
        editor.Text = "update plan_data set amount = 20 where id = 1";
        await editor.RunCommand.ExecuteAsync(null);
        const string select = "select amount from plan_data where id = 1";
        editor.Text = select;
        await editor.RunCommand.ExecuteAsync(null);
        var results = editor.ResultRows;
        var summary = editor.Summary;
        Assert.Equal(20L, Assert.Single(results)[0]);
        Assert.True(editor.IsInTransaction);

        var plan = await connection.Checker.GetExecutionPlanAsync("update plan_data set amount = 99 where id = 1", token);

        Assert.Contains("Index", plan.Detailed);
        Assert.Contains("PLAN_DATA INDEX", plan.Compact);
        Assert.Same(results, editor.ResultRows);
        Assert.Equal(summary, editor.Summary);
        Assert.True(editor.IsInTransaction);
        Assert.Equal(10L, Assert.Single((await connection.Session.ExecuteAsync(select, cancellationToken: token)).Rows)[0]);

        await editor.RunCommand.ExecuteAsync(null);
        Assert.Equal(20L, Assert.Single(editor.ResultRows)[0]);
        await editor.RollbackCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task PauseEditRetry_OnDuplicateKey_SucceedsAndCommitsEarlierWork()
    {
        var dbPath = Path.Combine(_directory, "pause-retry.fdb");
        var editor = await OpenEditorAsync(dbPath);
        await editor.Connection!.Session.ExecuteAsync("create table items (id integer not null primary key)", cancellationToken: TestContext.Current.CancellationToken);
        editor.ScriptMode = ScriptMode.IsqlCompatible;
        editor.ScriptOnError = ScriptOnError.Pause;
        editor.Text = "insert into items values (1);\ninsert into items values (1);\ninsert into items values (2);";

        var run = editor.RunScriptCommand.ExecuteAsync(null);
        while (!editor.IsPaused)
            await Task.Delay(10, TestContext.Current.CancellationToken);

        // Fix duplicate key (1) -> (3) and retry.
        editor.Text = "insert into items values (1);\ninsert into items values (3);\ninsert into items values (2);";
        editor.RetryCommand.Execute(null);
        await run;

        Assert.Equal(0, editor.LogErrorCount);
        var verify = await editor.Connection.Session.ExecuteAsync("select count(*) from items", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(3L, verify.Rows[0][0]);
    }
}
