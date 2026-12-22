using FireStudio.App.Connections;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Connections;

public sealed class ConnectionCoordinatorTests : IDisposable
{
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeConnector _connector = new();
    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);
    private readonly TempSavedConnections _temp = new();
    private readonly ConnectionCoordinator _coordinator;

    public ConnectionCoordinatorTests()
    {
        _coordinator = TestData.Coordinator(_dialogs, _connections, _temp.Saved, _connector);
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void ConnectNew_Cancelled_DoesNothing()
    {
        Assert.Null(_coordinator.ConnectNew());

        Assert.Empty(_connections.Connections);
        Assert.Null(Assert.Single(_dialogs.ConnectDialogPrefills));
    }

    [Fact]
    public void ConnectNew_WithoutSaving_OpensAnUnsavedConnection()
    {
        _dialogs.ConnectResult = new ConnectResult(new FakeSession(), SavedAs: null);

        var connection = _coordinator.ConnectNew();

        Assert.NotNull(connection);
        Assert.Null(connection.SavedConnectionId);
        Assert.Empty(_temp.Saved.Items);
    }

    [Fact]
    public void ConnectNew_WithSaving_SavesAndLinksTheConnection()
    {
        var savedAs = TestData.Saved();
        _dialogs.ConnectResult = new ConnectResult(new FakeSession(), savedAs);

        var connection = _coordinator.ConnectNew();

        Assert.Same(savedAs, Assert.Single(_temp.Saved.Items));
        Assert.Equal(savedAs.Id, connection?.SavedConnectionId);
    }

    [Fact]
    public async Task Connect_SavedWithoutPassword_AsksThroughThePrefilledDialog()
    {
        var saved = TestData.Saved();
        _temp.Saved.Add(saved);
        _dialogs.ConnectResult = new ConnectResult(new FakeSession(), SavedAs: null);

        var connection = await _coordinator.ConnectAsync(saved);

        Assert.Same(saved, Assert.Single(_dialogs.ConnectDialogPrefills));
        Assert.Null(Assert.Single(_dialogs.ConnectDialogErrors));
        Assert.Null(_connector.LastSettings); // The dialog did the connecting.
        Assert.Equal(saved.Id, connection?.SavedConnectionId);
    }

    [Fact]
    public async Task Connect_SavedWithRememberedPassword_ConnectsWithoutAsking()
    {
        var saved = TestData.Saved() with { ProtectedPassword = "protected:secret" };
        _temp.Saved.Add(saved);

        var connection = await _coordinator.ConnectAsync(saved);

        Assert.Empty(_dialogs.ConnectDialogPrefills);
        Assert.Equal("secret", _connector.LastSettings?.Password);
        Assert.Equal(saved.Database, _connector.LastSettings?.Database);
        Assert.Equal(saved.Id, connection?.SavedConnectionId);
    }

    [Fact]
    public async Task Connect_RememberedPasswordRejected_AsksAgainShowingWhy()
    {
        var saved = TestData.Saved() with { ProtectedPassword = "protected:old-secret" };
        _temp.Saved.Add(saved);
        _connector.Failure = new CoreException("Your user name and password are not defined", CoreErrorKind.Connection);
        var updated = saved with { ProtectedPassword = "protected:new-secret" };
        _dialogs.ConnectResult = new ConnectResult(new FakeSession(), updated);

        var connection = await _coordinator.ConnectAsync(saved);

        Assert.Equal("Your user name and password are not defined", Assert.Single(_dialogs.ConnectDialogErrors));
        Assert.NotNull(connection);
        Assert.Equal("protected:new-secret", Assert.Single(_temp.Store.Load()).ProtectedPassword);
    }

    [Fact]
    public async Task Connect_PasswordFromAnotherWindowsAccount_FallsBackToTheDialog()
    {
        var saved = TestData.Saved() with { ProtectedPassword = "not-decryptable-here" };
        _temp.Saved.Add(saved);

        Assert.Null(await _coordinator.ConnectAsync(saved)); // Dialog cancelled.

        Assert.Null(_connector.LastSettings);
        Assert.Single(_dialogs.ConnectDialogPrefills);
    }

    [Fact]
    public async Task Connect_SavedThatIsAlreadyOpen_ReturnsTheOpenConnection()
    {
        var saved = TestData.Saved();
        var open = _connections.Add(new FakeSession(), saved.Id);

        var connection = await _coordinator.ConnectAsync(saved);

        Assert.Same(open, connection);
        Assert.Empty(_dialogs.ConnectDialogPrefills);
        Assert.Single(_connections.Connections);
    }

    [Fact]
    public void ForgetPassword_ClearsOnlyThePassword()
    {
        var saved = TestData.Saved() with { ProtectedPassword = "protected:secret" };
        _temp.Saved.Add(saved);

        _coordinator.ForgetPassword(saved);

        var stored = Assert.Single(_temp.Store.Load());
        Assert.Null(stored.ProtectedPassword);
        Assert.Equal(saved.Name, stored.Name);
        Assert.Equal(saved.Id, stored.Id);
    }

    [Fact]
    public async Task ConnectRecent_OfASavedConnection_UsesItsRememberedPassword()
    {
        var saved = TestData.Saved() with { ProtectedPassword = "protected:secret" };
        _temp.Saved.Add(saved);
        var recent = new RecentConnection { Name = saved.Name, Database = saved.Database, SavedConnectionId = saved.Id };

        var connection = await _coordinator.ConnectRecentAsync(recent);

        Assert.Empty(_dialogs.ConnectDialogPrefills);
        Assert.Equal("secret", _connector.LastSettings?.Password);
        Assert.Equal(saved.Id, connection?.SavedConnectionId);
    }

    [Fact]
    public async Task ConnectRecent_Unsaved_OpensThePrefilledDialogAsANewConnection()
    {
        var recent = new RecentConnection { Name = "stock.fdb", Database = @"C:\Data\stock.fdb", IsLocal = true, User = "ALICE" };
        _dialogs.ConnectResult = new ConnectResult(new FakeSession(), SavedAs: null);

        await _coordinator.ConnectRecentAsync(recent);

        var prefill = Assert.Single(_dialogs.ConnectDialogPrefills);
        Assert.Equal(@"C:\Data\stock.fdb", prefill?.Database);
        Assert.Equal("ALICE", prefill?.User);
        Assert.False(Assert.Single(_dialogs.ConnectDialogPrefillIsSaved));
    }

    [Fact]
    public async Task ConnectRecent_WhoseSavedConnectionWasRemoved_FallsBackToTheDialog()
    {
        var recent = new RecentConnection { Name = "Gone", Database = "gone.fdb", SavedConnectionId = Guid.NewGuid() };

        Assert.Null(await _coordinator.ConnectRecentAsync(recent)); // Dialog cancelled.

        Assert.False(Assert.Single(_dialogs.ConnectDialogPrefillIsSaved));
    }

    [Fact]
    public async Task Connect_SavedProductionDatabase_OpensAProductionConnection()
    {
        var saved = TestData.Saved() with { ProtectedPassword = "protected:secret", IsProduction = true };
        _temp.Saved.Add(saved);

        var connection = await _coordinator.ConnectAsync(saved);

        Assert.True(connection?.IsProduction);
    }

    [Fact]
    public void ConnectNew_SavedAsProduction_OpensAProductionConnection()
    {
        _dialogs.ConnectResult = new ConnectResult(new FakeSession(), TestData.Saved() with { IsProduction = true });

        Assert.True(_coordinator.ConnectNew()?.IsProduction);
    }

    [Fact]
    public void ConnectNew_Unsaved_IsNotProduction()
    {
        _dialogs.ConnectResult = new ConnectResult(new FakeSession(), SavedAs: null);

        Assert.False(_coordinator.ConnectNew()?.IsProduction);
    }

    [Fact]
    public void SetProduction_UpdatesTheSavedConnectionAndItsOpenConnection()
    {
        var saved = TestData.Saved();
        _temp.Saved.Add(saved);
        var open = _connections.Add(new FakeSession(), saved.Id);

        _coordinator.SetProduction(saved, true);

        Assert.True(Assert.Single(_temp.Store.Load()).IsProduction);
        Assert.True(open.IsProduction);
    }

    [Fact]
    public void SetReadOnly_DoesNotChangeAnOpenConnection()
    {
        var saved = TestData.Saved();
        _temp.Saved.Add(saved);
        var open = _connections.Add(new FakeSession(), saved.Id, isReadOnly: false);

        _coordinator.SetReadOnly(saved, true);

        Assert.True(Assert.Single(_temp.Store.Load()).IsReadOnly);
        Assert.False(open.IsReadOnly);
    }

    [Fact]
    public void ConnectLocalFile_PrefillsLocalModeAndFileName()
    {
        _dialogs.ConnectResult = new ConnectResult(new FakeSession(@"C:\Data\inventory.fdb"), SavedAs: null);

        var connection = _coordinator.ConnectLocalFile(@"C:\Data\inventory.fdb");

        var prefill = Assert.Single(_dialogs.ConnectDialogPrefills);
        Assert.NotNull(prefill);
        Assert.True(prefill.IsLocal);
        Assert.Equal("inventory", prefill.Name);
        Assert.Equal(@"C:\Data\inventory.fdb", prefill.Database);
        Assert.False(Assert.Single(_dialogs.ConnectDialogPrefillIsSaved));
        Assert.NotNull(connection);
    }

    [Fact]
    public void ConnectLocalFile_Cancelled_ReturnsNull()
    {
        Assert.Null(_coordinator.ConnectLocalFile(@"C:\Data\inventory.fdb"));

        Assert.Empty(_connections.Connections);
    }

    [Fact]
    public void ConnectLocalFile_MatchingSavedProductionDatabase_InheritsProductionAndSavedId()
    {
        var saved = new SavedConnection
        {
            Name = "Prod Local",
            IsLocal = true,
            Database = @"C:\db\prod.fdb",
            User = "SYSDBA",
            IsProduction = true,
            IsReadOnly = true,
        };
        _temp.Saved.Add(saved);

        _dialogs.ConnectResult = new ConnectResult(new FakeSession(@"c:\DB\PROD.FDB", host: string.Empty), SavedAs: null);
        var matched = _coordinator.ConnectLocalFile(@"c:\DB\PROD.FDB");
        Assert.NotNull(matched);
        Assert.True(matched.IsProduction);
        Assert.Equal(saved.Id, matched.SavedConnectionId);
        Assert.False(matched.IsReadOnly);

        _dialogs.ConnectResult = new ConnectResult(new FakeSession(@"C:\db\other.fdb", host: string.Empty), SavedAs: null);
        var other = _coordinator.ConnectLocalFile(@"C:\db\other.fdb");
        Assert.NotNull(other);
        Assert.False(other.IsProduction);
        Assert.Null(other.SavedConnectionId);
    }

    [Fact]
    public void ConnectNew_UnsavedMatchingSavedProductionRemote_InheritsProductionAndSavedId()
    {
        var saved = new SavedConnection
        {
            Name = "Prod Remote",
            IsLocal = false,
            Host = "db.example",
            Port = 3050,
            Database = "/srv/prod.fdb",
            User = "SYSDBA",
            IsProduction = true,
            IsReadOnly = true,
        };
        _temp.Saved.Add(saved);

        _dialogs.ConnectResult = new ConnectResult(new FakeSession("/srv/prod.fdb", host: "DB.EXAMPLE"), SavedAs: null);
        var matched = _coordinator.ConnectNew();

        Assert.NotNull(matched);
        Assert.True(matched.IsProduction);
        Assert.Equal(saved.Id, matched.SavedConnectionId);
        Assert.False(matched.IsReadOnly);
    }
}
