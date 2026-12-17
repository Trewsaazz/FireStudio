using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using FireStudio.App.Connections;
using FireStudio.App.Features.Monitoring;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Monitoring;

[Collection(nameof(CoreRuntimeTests))]
public sealed class RemoteMonitoringDatabaseTests : IDisposable
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public RemoteMonitoringDatabaseTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose() => CoreRuntime.Shutdown();

    [Fact]
    public async Task StatisticsAndTraceRespectRemoteLoginPermissions()
    {
        var directory = Environment.GetEnvironmentVariable("FIRESTUDIO_MONITOR_TEST_DIRECTORY");
        var password = Environment.GetEnvironmentVariable("FIRESTUDIO_MONITOR_TEST_PASSWORD");
        if (directory is null || password is null)
            Assert.Skip("Run eng/test-remote-monitoring.ps1 to provision disposable loopback servers.");
        var port = int.Parse(Environment.GetEnvironmentVariable("FIRESTUDIO_MONITOR_TEST_PORT")!, CultureInfo.InvariantCulture);
        var database = Path.Combine(directory!, $"monitor-{Guid.NewGuid():N}.fdb");
        var settings = new ConnectionSettings { Database = database, Host = "127.0.0.1", Port = port, User = "SYSDBA", Password = password };
        var connector = new FirebirdConnector();
        using var admin = await connector.CreateDatabaseAsync(settings, 8192, "UTF8", Token);
        using var adminStats = new DatabaseStatisticsViewModel(new ActiveConnection(admin, null), "Database");
        await admin.ExecuteAsync("create table monitor_probe (id integer primary key)", cancellationToken: Token);
        await admin.ExecuteAsync("insert into monitor_probe values (1)", cancellationToken: Token);
        await adminStats.RunReportCommand.ExecuteAsync(null);
        Assert.Null(adminStats.ReportError);
        Assert.Contains(adminStats.Tables, table => table.Name == "MONITOR_PROBE" && table.Records == 1);

        var user = $"TRACE_{Guid.NewGuid():N}"[..20];
        var userPassword = Guid.NewGuid().ToString("N")[..16];
        await admin.ExecuteAsync($"create user {user} password '{userPassword}'", cancellationToken: Token);
        try
        {
            var userSettings = new ConnectionSettings
            {
                Database = database, Host = settings.Host, Port = port, User = user, Password = userPassword,
            };
            using var regular = await connector.ConnectAsync(userSettings, Token);
            using var regularStats = new DatabaseStatisticsViewModel(new ActiveConnection(regular, null), "Database");
            await regularStats.RunReportCommand.ExecuteAsync(null);
            Assert.NotNull(regularStats.ReportError);
            Assert.Empty(regularStats.Tables);

            await VerifyTraceVisibilityAsync(admin, regular);
        }
        finally
        {
            await admin.ExecuteAsync($"drop user {user}", cancellationToken: Token);
        }
    }

    private static async Task VerifyTraceVisibilityAsync(IDatabaseSession admin, IDatabaseSession regular)
    {
        using var adminTrace = new TraceViewModel(new ActiveConnection(admin, null), "Database");
        using var userTrace = new TraceViewModel(new ActiveConnection(regular, null), "Database");
        _ = adminTrace.StartCommand.ExecuteAsync(null);
        _ = userTrace.StartCommand.ExecuteAsync(null);
        const string AdminMarker = "firestudio_trace_admin";
        const string UserMarker = "firestudio_trace_regular";
        try
        {
            await TraceTests.WaitAsync(() => IsReady(adminTrace) && IsReady(userTrace) ||
                adminTrace.Error is not null || userTrace.Error is not null,
                () => $"{adminTrace.Status} {adminTrace.Error} / {userTrace.Status} {userTrace.Error}");
            Assert.Null(adminTrace.Error);
            Assert.Null(userTrace.Error);
            var adminTraceId = Regex.Match(adminTrace.Status!, @"\((?:session) (\d+)\)").Groups[1].Value;
            Assert.NotEmpty(adminTraceId);
            await AssertCannotStopAdminTraceAsync(regular.Settings, adminTraceId);

            using var adminWorker = await admin.OpenAnotherAsync(Token);
            using var regularWorker = await regular.OpenAnotherAsync(Token);
            for (var attempt = 0; attempt < 3; attempt++)
            {
                await adminWorker.ExecuteAsync($"select 1 /* {AdminMarker} */ from rdb$database", cancellationToken: Token);
                await regularWorker.ExecuteAsync($"select 2 /* {UserMarker} */ from rdb$database", cancellationToken: Token);
            }
            await TraceTests.WaitAsync(() => Saw(adminTrace, AdminMarker) && Saw(adminTrace, UserMarker) && Saw(userTrace, UserMarker),
                () => $"{adminTrace.CapturedCount} admin events ({adminTrace.Status} {adminTrace.Error}), " +
                    $"{userTrace.CapturedCount} regular events ({userTrace.Status} {userTrace.Error}).");
        }
        finally
        {
            await Task.WhenAll(adminTrace.StopAsync(), userTrace.StopAsync());
        }

        Assert.False(Saw(userTrace, AdminMarker));

        static bool IsReady(TraceViewModel trace) => trace.Status?.StartsWith("Tracing", StringComparison.Ordinal) == true;
        static bool Saw(TraceViewModel trace, string marker) =>
            trace.Events.ToArray().Any(e => e.Kind == "EXECUTE_STATEMENT_FINISH" && e.Raw.Contains(marker, StringComparison.Ordinal));
    }

    private static async Task AssertCannotStopAdminTraceAsync(ConnectionSettings regular, string traceId)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "fbsvcmgr.exe");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { $"127.0.0.1/{regular.Port}:service_mgr", "user", regular.User,
            "fetch_password", "stdin", "action_trace_stop", "trc_id", traceId })
            start.ArgumentList.Add(argument);

        using var utility = Process.Start(start)!;
        try
        {
            var output = utility.StandardOutput.ReadToEndAsync(Token);
            var error = utility.StandardError.ReadToEndAsync(Token);
            await utility.StandardInput.WriteLineAsync(regular.Password.AsMemory(), Token);
            utility.StandardInput.Close();
            await utility.WaitForExitAsync(Token);
            Assert.Contains("No permissions to stop other user trace session", (await output) + (await error));
        }
        finally
        {
            if (!utility.HasExited)
                utility.Kill();
        }
    }
}
