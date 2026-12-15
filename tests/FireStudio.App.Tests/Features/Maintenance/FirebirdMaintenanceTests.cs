using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.Maintenance;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.App.Tests.Snapshots;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Maintenance;

[Collection(nameof(MotionSettings))]
public sealed class MaintenanceViewTests
{
    [Fact]
    public void LiveInstanceInventoryCanReadTheLocalWindowsServiceCatalog()
    {
        var services = FirebirdInstances.Read().Where(instance => instance.Service.Length > 0).ToArray();
        Assert.Equal(services.Length, services.Select(instance => instance.Service).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(services, instance => Assert.InRange(instance.State, 0u, 7u));
    }

    [Fact]
    public void ServiceInventoryReadsExecutablePathsRatherThanMatchingArbitraryArguments()
    {
        Assert.Equal(@"C:\Program Files\Firebird\firebird.exe",
            FirebirdInstances.Executable("\"C:\\Program Files\\Firebird\\firebird.exe\" -s DefaultInstance"));
        Assert.Null(FirebirdInstances.Executable(@"C:\Windows\svchost.exe -k firebird.exe"));
        Assert.Null(FirebirdInstances.Executable(@"C:\Windows\svchost.exe -k C:\Firebird\firebird.exe"));
        Assert.Equal(@"C:\Firebird 3\bin\fb_inet_server.exe",
            FirebirdInstances.Executable(@"C:\Firebird 3\bin\fb_inet_server.exe -s Legacy"));
    }

    [Fact]
    public void EndpointBracketsIpv6AndTheSecondaryFilePathIsQuoted()
    {
        Assert.Equal("inet://[::1]:4050/data/demo", FirebirdMaintenance.Target(new ConnectionSettings { Host = "::1", Port = 4050 }, "data/demo"));
        Assert.Equal("alter database add file '/data/O''Brien.fdb' starting at page 50000 length 400 pages",
            FirebirdMaintenance.AddFileSql("/data/O'Brien.fdb", 50000, 400));
    }

    [Fact]
    [Trait("Category", "Snapshots")]
    public void MaintenanceViewRendersInForge() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var vm = new MaintenanceViewModel("test", "Invoices",
            new ConnectionSettings { Database = @"C:\Data\Invoices.fdb" }, () => null, _ => Task.FromResult(true), new FakeDialogService());
        var path = Snapshot.Render(new MaintenanceView { DataContext = vm }, AppTheme.Forge, "database-maintenance");
        Assert.True(File.Exists(path));
        Assert.Empty(errors.Messages);
    });
}

[Collection(nameof(CoreRuntimeTests))]
public sealed class FirebirdMaintenanceDatabaseTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("firestudio-maintenance-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static IProgress<string> Output => new Progress<string>();

    public FirebirdMaintenanceDatabaseTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        _root.Delete(recursive: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UtilityBackupRestoreValidateAndShutdownRoundTrip(bool legacy)
    {
        var source = Path.Combine(_root.FullName, "Café.fdb");
        var restored = Path.Combine(_root.FullName, "restored.fdb");
        var backup = Path.Combine(_root.FullName, "Café.fbk");
        var connector = new FirebirdConnector();
        var settings = new ConnectionSettings { User = "SYSDBA", Database = source };
        if (legacy)
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), source);
        var tool = new FirebirdMaintenance(settings, AppContext.BaseDirectory);
        using (var session = legacy ? await connector.ConnectAsync(settings, Token)
            : await connector.CreateDatabaseAsync(settings, 8192, "UTF8", Token))
        {
            await session.ExecuteAsync("create table MAINTENANCE_TEST (ID int)", cancellationToken: Token);
            await session.ExecuteAsync("insert into MAINTENANCE_TEST values (17)", cancellationToken: Token);
            await tool.BackupAsync(backup, false, Output, Token);
        }
        Assert.True(new FileInfo(backup).Length > 0);
        await tool.ValidateAsync(Output, Token);
        await tool.RestoreAsync(backup, restored, false, Output, Token);
        await tool.ShutdownAsync(0, false, Output, Token);
        await tool.BringOnlineAsync(Output, Token);
        settings.Database = restored;
        using var after = await connector.ConnectAsync(settings, Token);
        var result = await after.ExecuteAsync("select ID from MAINTENANCE_TEST", cancellationToken: Token);
        Assert.Equal(17, Convert.ToInt32(result.Rows.Single()[0], System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task SecondaryFileCanBeAddedAndReadFromCatalog()
    {
        var source = Path.Combine(_root.FullName, "primary.fdb");
        var secondary = Path.Combine(_root.FullName, "secondary.fdb");
        var settings = new ConnectionSettings { Database = source, User = "SYSDBA" };
        using var session = await new FirebirdConnector().CreateDatabaseAsync(settings, 8192, "UTF8", Token);
        Assert.Empty(await FirebirdMaintenance.ReadFilesAsync(session, Token));
        await session.ExecuteAsync(FirebirdMaintenance.AddFileSql(secondary, 50000, 1000), cancellationToken: Token);
        var file = Assert.Single(await FirebirdMaintenance.ReadFilesAsync(session, Token));
        Assert.Equal(secondary, file.Path, ignoreCase: true);
        Assert.Equal(50000, file.StartPage);
    }
}
