using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.TableData;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FireStudio.App.Tests.Connections;

public sealed class ReadOnlyAndTransferTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"firestudio-transfer-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void SavedConnectionsTransfer_RoundTripsWithoutSecrets_SkipsDuplicates_AndRenamesCollisions()
    {
        Directory.CreateDirectory(_directory);
        var storePath = Path.Combine(_directory, "connections.json");
        var saved = new SavedConnections(
            new ConnectionStore(storePath, NullLogger<ConnectionStore>.Instance),
            NullLogger<SavedConnections>.Instance);

        saved.Add(new SavedConnection
        {
            Name = "Prod DB",
            Folder = "Prod",
            Host = "db.example.com",
            Port = 3050,
            Database = "/var/lib/firebird/prod.fdb",
            User = "SYSDBA",
            IsProduction = true,
            IsReadOnly = true,
            ColorTag = "Red",
            ProtectedPassword = "ENCRYPTED_SECRET_VALUE",
        });

        var json = SavedConnectionsTransfer.ExportToJson(saved.Items);
        Assert.DoesNotContain("ENCRYPTED_SECRET_VALUE", json, StringComparison.Ordinal);
        Assert.DoesNotContain("protectedPassword", json, StringComparison.OrdinalIgnoreCase);

        // Importing the same bundle back skips the exact duplicate.
        var dupSummary = SavedConnectionsTransfer.ImportFromJson(json, saved);
        Assert.Equal(0, dupSummary.Added);
        Assert.Equal(1, dupSummary.Skipped);
        Assert.Equal(0, dupSummary.Renamed);

        // Importing a different database with the same name renames it to "Prod DB (2)".
        var secondBundle = SavedConnectionsTransfer.ExportToJson([
            new SavedConnection
            {
                Name = "Prod DB",
                Folder = "Staging",
                Host = "staging.example.com",
                Database = "/var/lib/firebird/staging.fdb",
                IsReadOnly = true,
            },
        ]);
        var collisionSummary = SavedConnectionsTransfer.ImportFromJson(secondBundle, saved);
        Assert.Equal(1, collisionSummary.Added);
        Assert.Equal(0, collisionSummary.Skipped);
        Assert.Equal(1, collisionSummary.Renamed);
        Assert.Equal("Prod DB (2)", saved.Items[1].Name);
        Assert.Equal("Staging", saved.Items[1].Folder);
        Assert.True(saved.Items[1].IsReadOnly);
    }

    [Fact]
    public void ExplorerViewModel_GroupsConnectionsByFolder_AndFiltersFolders()
    {
        Directory.CreateDirectory(_directory);
        var storePath = Path.Combine(_directory, "explorer-folders.json");
        var saved = new SavedConnections(
            new ConnectionStore(storePath, NullLogger<ConnectionStore>.Instance),
            NullLogger<SavedConnections>.Instance);

        saved.Add(new SavedConnection { Name = "Orders", Folder = "Prod", Database = "orders.fdb", IsReadOnly = true });
        saved.Add(new SavedConnection { Name = "Billing", Folder = "Prod", Database = "billing.fdb" });
        saved.Add(new SavedConnection { Name = "Scratch", Database = "scratch.fdb" });

        var manager = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var coordinator = new ConnectionCoordinator(new FakeDialogService(), new FakeConnector(), new FakeProtector(), manager, saved);
        var explorer = new ExplorerViewModel(manager, saved, coordinator);

        Assert.Equal(2, explorer.RootItems.Count);
        var prodFolder = Assert.IsType<ConnectionFolderNode>(explorer.RootItems[0]);
        Assert.Equal("Prod", prodFolder.Name);
        Assert.Equal(2, prodFolder.Children.Count);
        Assert.True(prodFolder.Children[0].IsReadOnly);
        var ungrouped = Assert.IsType<DatabaseNodeViewModel>(explorer.RootItems[1]);
        Assert.Equal("Scratch", ungrouped.Name);

        explorer.FilterText = "Orders";
        Assert.True(prodFolder.IsVisible);
        Assert.True(prodFolder.Children[0].IsVisible);
        Assert.False(prodFolder.Children[1].IsVisible);
        Assert.False(ungrouped.IsVisible);
    }

    [Fact]
    public async Task TableDataViewModel_DisablesEditing_WhenConnectionIsReadOnly()
    {
        var session = new FakeSession
        {
            Query = (_, _) => new QueryResultData
            {
                Columns = [new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer }],
                Rows = [[1]],
            },
        };
        session.PrimaryKeys["ITEMS"] = ["ID"];
        var active = new ActiveConnection(session, null, isReadOnly: true);
        using var vm = new TableDataViewModel(active, "ro.fdb", "ITEMS", new FakeDialogService());

        await vm.LoadAsync();

        Assert.False(vm.IsEditable);
        Assert.False(vm.AddNewRowCommand.CanExecute(null));
        Assert.False(vm.ImportCsvCommand.CanExecute(null));
    }
}

[Collection(nameof(CoreRuntimeTests))]
public sealed class ReadOnlyDatabaseTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("firestudio-readonly-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ReadOnlyDatabaseTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        _root.Delete(recursive: true);
    }

    [Fact]
    public async Task ReadOnlySession_AllowsReads_AndRejectsDmlAndDdl()
    {
        var path = Path.Combine(_root.FullName, "ro.fdb");
        var connector = new FirebirdConnector();
        using (var rw = await connector.CreateDatabaseAsync(new ConnectionSettings { Database = path, User = "SYSDBA" }, 8192, "UTF8", Token))
        {
            await rw.ExecuteAsync("create table items (id int not null primary key)", cancellationToken: Token);
            await rw.ExecuteAsync("insert into items (id) values (1)", cancellationToken: Token);
        }

        using var ro = await connector.ConnectAsync(new ConnectionSettings
        {
            Database = path,
            User = "SYSDBA",
            ReadOnly = true,
        }, Token);

        var select = await ro.ExecuteAsync("select id from items", cancellationToken: Token);
        Assert.Single(select.Rows);

        await Assert.ThrowsAsync<CoreException>(() =>
            ro.ExecuteAsync("insert into items (id) values (2)", cancellationToken: Token));

        await Assert.ThrowsAsync<CoreException>(() =>
            ro.ExecuteAsync("create table blocked (id int)", cancellationToken: Token));

        using var tx = await ro.BeginTransactionAsync(TransactionIsolation.ReadCommitted, Token);
        await Assert.ThrowsAsync<CoreException>(() =>
            tx.ExecuteAsync("insert into items (id) values (3)", cancellationToken: Token));
    }
}
