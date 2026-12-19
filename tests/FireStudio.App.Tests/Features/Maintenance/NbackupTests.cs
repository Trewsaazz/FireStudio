using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.Maintenance;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.Bridge;
using Xunit;

namespace FireStudio.App.Tests.Features.Maintenance;

[Collection(nameof(CoreRuntimeTests))]
public sealed class NbackupTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("firestudio-nbackup-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public NbackupTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        _root.Delete(recursive: true);
    }

    [Fact]
    public async Task Nbackup_IncrementalBackupAndRestore_AndLockCopyUnlockFixup_WorkOnEmbeddedFirebird5()
    {
        var dbPath = Path.Combine(_root.FullName, "source.fdb");
        var level0Path = Path.Combine(_root.FullName, "level0.nbk");
        var level1Path = Path.Combine(_root.FullName, "level1.nbk");
        var restoredPath = Path.Combine(_root.FullName, "restored.fdb");
        var snapshotCopyPath = Path.Combine(_root.FullName, "snapshot.fdb");

        var settings = new ConnectionSettings { Database = dbPath, User = "SYSDBA" };
        var connector = new FirebirdConnector();
        var log = new Progress<string>(_ => { });
        var maintenance = new FirebirdMaintenance(settings, AppContext.BaseDirectory);

        using (var session = await connector.CreateDatabaseAsync(settings, 8192, "UTF8", Token))
        {
            await session.ExecuteAsync("create table t (id int not null primary key)", cancellationToken: Token);
            await session.ExecuteAsync("insert into t (id) values (1)", cancellationToken: Token);
        }

        // Level 0 backup
        await maintenance.NbackupBackupAsync(0, level0Path, log, Token);
        Assert.True(File.Exists(level0Path));

        // Add row 2, then Level 1 incremental backup
        using (var session = await connector.ConnectAsync(settings, Token))
            await session.ExecuteAsync("insert into t (id) values (2)", cancellationToken: Token);

        await maintenance.NbackupBackupAsync(1, level1Path, log, Token);
        Assert.True(File.Exists(level1Path));

        // Restore chain [level0, level1] and verify both rows
        await maintenance.NbackupRestoreAsync(restoredPath, [level0Path, level1Path], log, Token);
        using (var restored = await connector.ConnectAsync(new ConnectionSettings { Database = restoredPath, User = "SYSDBA" }, Token))
        {
            var res = await restored.ExecuteAsync("select count(*) from t", cancellationToken: Token);
            Assert.Equal(2, Convert.ToInt32(res.Rows[0][0]));
        }

        // Lock -> copy -> Unlock -> Fixup copy
        await maintenance.NbackupLockAsync(log, Token);
        try
        {
            File.Copy(dbPath, snapshotCopyPath, overwrite: true);
        }
        finally
        {
            await maintenance.NbackupUnlockAsync(log, Token);
        }

        await maintenance.NbackupFixupAsync(snapshotCopyPath, log, Token);
        using (var fixedUp = await connector.ConnectAsync(new ConnectionSettings { Database = snapshotCopyPath, User = "SYSDBA" }, Token))
        {
            var res = await fixedUp.ExecuteAsync("select count(*) from t", cancellationToken: Token);
            Assert.Equal(2, Convert.ToInt32(res.Rows[0][0]));
        }
    }
}
