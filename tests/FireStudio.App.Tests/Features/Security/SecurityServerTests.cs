using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using FireStudio.App.Connections;
using FireStudio.App.Features.Maintenance;
using FireStudio.App.Features.Security;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Security;

[Collection(nameof(CoreRuntimeTests))]
public sealed class SecurityServerTests : IDisposable
{
    private const string ServerLogEntry = "FireStudio isolated server log fixture";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("firestudio-security-server-");
    private Process? _server;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public SecurityServerTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        if (_server is not null)
        {
            if (!_server.HasExited)
                _server.Kill(entireProcessTree: true);
            _server.WaitForExit();
            _server.Dispose();
        }
        _root.Delete(recursive: true);
    }

    [Fact]
    public async Task IsolatedServerSupportsFullAccountLifecycleRoleChainsAndServiceQueries()
    {
        var settings = await StartServerAsync();
        var connector = new FirebirdConnector();
        using var session = await connector.CreateDatabaseAsync(settings, 8192, "UTF8", Token);
        var dialogs = new FakeDialogService { ConfirmAnswer = true };
        using var model = new SecurityViewModel(new ActiveConnection(session, null), "Isolated database", dialogs);
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Null(model.Error);
        Assert.Null(model.AccountsError);
        Assert.Contains(model.Principals, principal => principal is { Name: "SYSDBA", Kind: PrincipalKind.User });

        model.NewAccountCommand.Execute(null);
        model.FormName = "FIRESTUDIO_TEST_ACCOUNT";
        model.First = "Alex";
        model.Last = "Miller";
        model.Plugin = "Srp";
        await model.SaveAccountAsync("Fst!" + Guid.NewGuid().ToString("N"));
        Assert.Null(model.Error);
        model.Selected = Assert.Single(model.Principals, principal => principal.Name == "FIRESTUDIO_TEST_ACCOUNT");
        Assert.Equal("Alex", model.Selected.First);
        model.EditCommand.Execute(null);
        model.First = "Avery";
        model.AccountActive = false;
        await model.SaveAccountAsync("");
        Assert.Null(model.Error);
        Assert.Equal("Avery", model.Selected!.First);
        Assert.False(model.Selected.Active);

        model.Target = Assert.Single(model.Targets, target => target.Name == "DATABASE");
        await model.GrantCommand.ExecuteAsync(null);
        Assert.Null(model.Error);
        model.SelectedGrant = Assert.Single(model.Grants, grant => grant.ObjectType == 21 && grant.Code == "C");
        await model.RevokeCommand.ExecuteAsync(null);
        Assert.Null(model.Error);
        Assert.DoesNotContain(model.Grants, grant => grant.ObjectType == 21 && grant.Code == "C");

        await session.ExecuteAsync("create role TEAM_LEAD", cancellationToken: Token);
        await session.ExecuteAsync("create role AUDITOR", cancellationToken: Token);
        await session.ExecuteAsync("create table ROLE_CHAIN_TEST (ID int)", cancellationToken: Token);
        await session.ExecuteAsync("grant select on ROLE_CHAIN_TEST to role AUDITOR", cancellationToken: Token);
        await session.ExecuteAsync("grant default AUDITOR to role TEAM_LEAD", cancellationToken: Token);
        await model.RefreshCommand.ExecuteAsync(null);
        model.Target = Assert.Single(model.Targets, target => target.Name == "TEAM_LEAD");
        model.DefaultRole = true;
        await model.GrantCommand.ExecuteAsync(null);
        Assert.Null(model.Error);
        Assert.Contains(model.Grants, grant => grant is { Grantee: "AUDITOR", Object: "ROLE_CHAIN_TEST", Code: "S" });
        var team = Assert.Single(model.AccessMap.Single().Children, link => link.Name == "TEAM_LEAD");
        Assert.Contains(team.Children, link => link.Name == "AUDITOR");

        model.SelectedGrant = Assert.Single(model.Grants, grant => grant is { Grantee: "FIRESTUDIO_TEST_ACCOUNT", Object: "TEAM_LEAD" });
        await model.RemoveDefaultCommand.ExecuteAsync(null);
        Assert.Null(model.Error);
        Assert.Contains(model.Grants, grant => grant is { Grantee: "FIRESTUDIO_TEST_ACCOUNT", Object: "TEAM_LEAD", IsDefaultRole: false });
        dialogs.ConfirmTypedInputs.Enqueue("FIRESTUDIO_TEST_ACCOUNT");
        await model.DropCommand.ExecuteAsync(null);
        Assert.Null(model.Error);
        Assert.DoesNotContain(model.Principals, principal => principal is { Name: "FIRESTUDIO_TEST_ACCOUNT", CanEditAccount: true });

        var output = new ServiceOutput();
        var maintenance = new FirebirdMaintenance(settings, AppContext.BaseDirectory);
        await maintenance.ReadServerAsync(log: false, output, Token);
        Assert.Contains(output.Lines, line => line.Contains("Firebird", StringComparison.OrdinalIgnoreCase));
        await maintenance.ReadServerAsync(log: true, output, Token);
        Assert.Contains(output.Lines, line => line.Contains(ServerLogEntry, StringComparison.Ordinal));
    }

    private async Task<ConnectionSettings> StartServerAsync()
    {
        var kit = FindKit();
        var runtime = _root.CreateSubdirectory("runtime").FullName;
        foreach (var source in Directory.EnumerateFiles(kit, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(runtime, Path.GetRelativePath(kit, source));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target);
        }

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var password = "Local!" + Guid.NewGuid().ToString("N");
        await File.AppendAllTextAsync(Path.Combine(runtime, "firebird.conf"),
            $"\nRemoteBindAddress = 127.0.0.1\nRemoteServicePort = {port}\n", Token);
        // A quiet server may never create a log before Services Manager is asked to read it.
        await File.AppendAllTextAsync(Path.Combine(runtime, "firebird.log"), $"\n{ServerLogEntry}\n", Token);

        var bootstrap = StartInfo("isql.exe", ["-q", "-b", "-user", "SYSDBA", "security.db"]);
        bootstrap.RedirectStandardInput = true;
        using (var isql = Process.Start(bootstrap)!)
        {
            await isql.StandardInput.WriteLineAsync($"create or alter user SYSDBA password '{password}' using plugin Srp;\ncommit;\nquit;");
            isql.StandardInput.Close();
            await isql.WaitForExitAsync(Token);
            Assert.Equal(0, isql.ExitCode);
        }

        listener.Stop();
        _server = Process.Start(StartInfo("firebird.exe", ["-a"]))!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            Assert.False(_server.HasExited, "The isolated Firebird instance stopped during startup.");
            using var client = new TcpClient();
            try
            {
                await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
                break;
            }
            catch (SocketException)
            {
                await Task.Delay(100, timeout.Token);
            }
        }

        return new ConnectionSettings
        {
            Host = "127.0.0.1", Port = port, Database = Path.Combine(_root.FullName, "admin.fdb"),
            User = "SYSDBA", Password = password
        };

        ProcessStartInfo StartInfo(string executable, string[] arguments)
        {
            var start = new ProcessStartInfo(Path.Combine(runtime, executable))
            {
                WorkingDirectory = runtime, UseShellExecute = false, CreateNoWindow = true
            };
            start.Environment["FIREBIRD"] = runtime;
            start.Environment.Remove("ISC_USER");
            start.Environment.Remove("ISC_PASSWORD");
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);
            return start;
        }
    }

    private static string FindKit()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var kits = Path.Combine(directory.FullName, "third_party", "firebird");
            if (Directory.Exists(kits) && Directory.EnumerateDirectories(kits)
                .FirstOrDefault(path => File.Exists(Path.Combine(path, "firebird.exe"))) is { } kit)
                return kit;
        }
        throw new DirectoryNotFoundException("Build the solution with eng/build.cmd to download the Firebird 5 test server.");
    }

    private sealed class ServiceOutput : IProgress<string>
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Lines { get; } = new();
        public void Report(string value) => Lines.Enqueue(value);
    }
}
