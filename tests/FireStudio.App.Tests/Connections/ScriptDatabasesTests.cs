using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Connections;

public sealed class ScriptDatabasesTests : IDisposable
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeConnector _connector = new();
    private readonly FakeProtector _protector = new();
    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);
    private readonly TempSavedConnections _temp = new();
    private readonly ScriptDatabases _databases;

    public ScriptDatabasesTests()
    {
        _databases = new ScriptDatabases(_dialogs, _connector, _connections, _temp.Saved, _protector);
    }

    public void Dispose()
    {
        _connections.Dispose();
        _temp.Dispose();
    }

    private static ScriptConnectRequest ConnectRequest(
        string database = @"C:\data\next.fdb",
        string host = "",
        int port = 3050,
        string? user = null,
        string? password = null,
        string? role = null,
        string charset = "UTF8",
        IScriptConnection? current = null) =>
        new(new DatabaseLocation(host, port, database), user, password, role, charset, current);

    private static ScriptCreateRequest CreateRequest(
        string database = @"C:\data\created.fdb",
        string host = "",
        int port = 3050,
        string? user = null,
        string? password = null,
        string? role = null,
        int pageSize = 16384,
        string? defaultCharset = null,
        string charset = "UTF8",
        IScriptConnection? current = null) =>
        new(new DatabaseLocation(host, port, database), user, password, role, pageSize, defaultCharset, charset, current);

    [Fact]
    public async Task Connect_Declined_ReturnsNullAndDoesNotConnect()
    {
        var result = await _databases.ConnectAsync(ConnectRequest(), Token);

        Assert.Null(result);
        Assert.Single(_dialogs.Chosen);
        Assert.Null(_connector.LastSettings);
        Assert.Empty(_connections.Connections);
    }

    [Fact]
    public async Task Connect_MatchesOpenConnectionByLocationAndUser_ReusesItWithoutOpeningANewSession()
    {
        var saved = new SavedConnection
        {
            Name = "Next DB",
            IsLocal = true,
            Database = @"C:\data\next.fdb",
            User = "ALICE",
        };
        _temp.Saved.Add(saved);
        var existingSession = new FakeSession(@"C:\DATA\..\data\next.fdb", host: "")
        {
        };
        // FakeSession defaults User = "SYSDBA", so set User = "alice".
        existingSession.Settings.User = "alice";
        var open = _connections.Add(existingSession, saved.Id, isProduction: false);
        _dialogs.ChooseAnswers.Enqueue("Connect");

        var result = await _databases.ConnectAsync(ConnectRequest(@"C:\data\next.fdb", user: "ALICE"), Token);

        Assert.NotNull(result);
        Assert.Same(open, result.Connection);
        Assert.Equal("Next DB", result.Name);
        Assert.Null(_connector.LastSettings);
        Assert.Single(_connections.Connections);
    }

    [Fact]
    public async Task Connect_SavedMatchWithRememberedPassword_ConnectsWithIt()
    {
        var saved = new SavedConnection
        {
            Name = "Saved DB",
            IsLocal = false,
            Host = "db.example",
            Port = 3050,
            Database = "/srv/app.fdb",
            User = "SYSDBA",
            ProtectedPassword = "protected:remembered",
            IsProduction = true,
        };
        _temp.Saved.Add(saved);
        _dialogs.ChooseAnswers.Enqueue("Connect");

        var result = await _databases.ConnectAsync(ConnectRequest("/srv/app.fdb", host: "DB.EXAMPLE"), Token);

        Assert.NotNull(result);
        Assert.Equal("Saved DB", result.Name);
        Assert.Equal("remembered", _connector.LastSettings?.Password);
        Assert.Equal(saved.Id, result.Connection.SavedConnectionId);
        Assert.True(result.Connection.IsProduction);
    }

    [Fact]
    public async Task Connect_SavedMatchWithScriptPassword_UsesScriptPasswordAndDoesNotOverwriteSavedOne()
    {
        var saved = new SavedConnection
        {
            Name = "Saved DB",
            IsLocal = false,
            Host = "db.example",
            Port = 3050,
            Database = "/srv/app.fdb",
            User = "SYSDBA",
            ProtectedPassword = "protected:remembered",
        };
        _temp.Saved.Add(saved);
        _dialogs.ChooseAnswers.Enqueue("Connect");

        var result = await _databases.ConnectAsync(ConnectRequest("/srv/app.fdb", host: "db.example", password: "override-pw"), Token);

        Assert.NotNull(result);
        Assert.Equal("override-pw", _connector.LastSettings?.Password);
        Assert.Equal("protected:remembered", Assert.Single(_temp.Saved.Items).ProtectedPassword);
    }

    [Fact]
    public async Task Connect_RemoteTargetWithoutPassword_OpensPrefilledConnectDialog()
    {
        _dialogs.ChooseAnswers.Enqueue("Connect");
        var dialogSession = new FakeSession("/srv/remote.fdb", "db.example");
        _dialogs.ConnectResult = new ConnectResult(dialogSession, SavedAs: null);

        var result = await _databases.ConnectAsync(ConnectRequest("/srv/remote.fdb", host: "db.example", port: 3055, user: "BOB", charset: "WIN1252"), Token);

        Assert.NotNull(result);
        Assert.Same(dialogSession, result.Connection.Session);
        var prefill = Assert.Single(_dialogs.ConnectDialogPrefills);
        Assert.NotNull(prefill);
        Assert.False(prefill.IsLocal);
        Assert.Equal("db.example", prefill.Host);
        Assert.Equal(3055, prefill.Port);
        Assert.Equal("/srv/remote.fdb", prefill.Database);
        Assert.Equal("BOB", prefill.User);
        Assert.Equal("WIN1252", prefill.Charset);
        Assert.False(Assert.Single(_dialogs.ConnectDialogPrefillIsSaved));
        Assert.Null(_connector.LastSettings);
    }

    [Fact]
    public async Task Connect_MissingUser_FallsBackToCurrentConnectionUserThenSysdba()
    {
        var currentSession = new FakeSession(@"C:\data\a.fdb", "");
        currentSession.Settings.User = "CAROL";
        using var current = new SessionScriptConnection(currentSession, "a.fdb", isProduction: false, ownsSession: false);

        _dialogs.ChooseAnswers.Enqueue("Connect");
        await _databases.ConnectAsync(ConnectRequest(@"C:\data\b.fdb", current: current), Token);
        Assert.Equal("CAROL", _connector.LastSettings?.User);

        _dialogs.ChooseAnswers.Enqueue("Connect");
        await _databases.ConnectAsync(ConnectRequest(@"C:\data\c.fdb", current: null), Token);
        Assert.Equal("SYSDBA", _connector.LastSettings?.User);
    }

    [Fact]
    public async Task Connect_CoreException_PassesThrough()
    {
        _dialogs.ChooseAnswers.Enqueue("Connect");
        _connector.Failure = new CoreException("bad credentials", CoreErrorKind.Connection);

        var ex = await Assert.ThrowsAsync<CoreException>(() => _databases.ConnectAsync(ConnectRequest(), Token));

        Assert.Equal("bad credentials", ex.Message);
        Assert.Empty(_connections.Connections);
    }

    [Fact]
    public async Task Create_Declined_ReturnsNullAndCreatesNothing()
    {
        var result = await _databases.CreateAsync(CreateRequest(), Token);

        Assert.Null(result);
        Assert.Empty(_connector.Created);
        Assert.Empty(_connections.Connections);
    }

    [Theory]
    [InlineData("Save", true, false)]
    [InlineData("Save with password", true, true)]
    [InlineData("Don't save", false, false)]
    public async Task Create_SaveChoices_SaveConnectionAndPasswordOnlyWhenAsked(string saveChoice, bool expectSaved, bool expectPassword)
    {
        _dialogs.ChooseAnswers.Enqueue("Create");
        _dialogs.ChooseAnswers.Enqueue(saveChoice);

        var result = await _databases.CreateAsync(
            CreateRequest(@"C:\temp\fresh.fdb", user: "ALICE", password: "secret", pageSize: 8192, defaultCharset: "WIN1252", charset: "UTF8"),
            Token);

        Assert.NotNull(result);
        Assert.Equal("fresh", result.Name);
        var created = Assert.Single(_connector.Created);
        Assert.Equal(8192, created.PageSize);
        Assert.Equal("WIN1252", created.DefaultCharset);
        Assert.Equal("ALICE", created.Settings.User);
        Assert.Equal("secret", created.Settings.Password);
        Assert.Single(_connections.Connections);

        if (expectSaved)
        {
            var saved = Assert.Single(_temp.Saved.Items);
            Assert.Equal("fresh", saved.Name);
            Assert.Equal(saved.Id, result.Connection.SavedConnectionId);
            Assert.Equal(expectPassword ? "protected:secret" : null, saved.ProtectedPassword);
        }
        else
        {
            Assert.Empty(_temp.Saved.Items);
            Assert.Null(result.Connection.SavedConnectionId);
        }
    }

    [Fact]
    public async Task Drop_TypedMismatchOrCancel_ReturnsFalseAndDisconnectsNothing()
    {
        var open = _connections.Add(new FakeSession(@"C:\temp\drop.fdb", ""));
        _dialogs.ConfirmTypedInputs.Enqueue("wrong-name");

        var mismatch = await _databases.DropAsync(open, "drop", Token);
        var cancelled = await _databases.DropAsync(open, "drop", Token);

        Assert.False(mismatch);
        Assert.False(cancelled);
        Assert.Equal(2, _dialogs.ConfirmedTyped.Count);
        Assert.Single(_connections.Connections);
        Assert.Null(_connector.LastSettings);
    }

    [Fact]
    public async Task Drop_AnotherTabRefusesDisconnect_ReturnsFalseAndDropsNothing()
    {
        var open = _connections.Add(new FakeSession(@"C:\temp\drop.fdb", ""));
        _dialogs.ConfirmTypedInputs.Enqueue("drop");
        _connections.ConfirmDisconnect = _ => Task.FromResult(false);

        var result = await _databases.DropAsync(open, "drop", Token);

        Assert.False(result);
        Assert.Single(_connections.Connections);
        Assert.Null(_connector.LastSettings);
    }

    [Fact]
    public async Task Drop_Confirmed_DisconnectsAndDropsThroughFreshSession()
    {
        var initialSession = new FakeSession(@"C:\temp\drop.fdb", "");
        var open = _connections.Add(initialSession);
        var freshSession = new FakeSession(@"C:\temp\drop.fdb", "");
        _connector.Sessions.Enqueue(freshSession);
        _dialogs.ConfirmTypedInputs.Enqueue("drop");
        _connections.ConfirmDisconnect = _ => Task.FromResult(true);

        var result = await _databases.DropAsync(open, "drop", Token);

        Assert.True(result);
        Assert.Empty(_connections.Connections);
        Assert.Equal(1, initialSession.DisposeCount);
        Assert.True(freshSession.Dropped);
    }

    [Fact]
    public async Task Drop_Failure_ReconnectsWithSameSavedIdAndProductionFlag_AndRethrows()
    {
        var savedId = Guid.NewGuid();
        var initialSession = new FakeSession(@"C:\temp\drop.fdb", "");
        var open = _connections.Add(initialSession, savedId, isProduction: true);
        var freshSession = new FakeSession(@"C:\temp\drop.fdb", "")
        {
            DropFailure = new CoreException("object in use", CoreErrorKind.Database),
        };
        var restoredSession = new FakeSession(@"C:\temp\drop.fdb", "");
        _connector.Sessions.Enqueue(freshSession);
        _connector.Sessions.Enqueue(restoredSession);
        _dialogs.ConfirmTypedInputs.Enqueue("drop");

        var ex = await Assert.ThrowsAsync<CoreException>(() => _databases.DropAsync(open, "drop", Token));

        Assert.Equal("object in use", ex.Message);
        var reconnected = Assert.Single(_connections.Connections);
        Assert.Same(restoredSession, reconnected.Session);
        Assert.Equal(savedId, reconnected.SavedConnectionId);
        Assert.True(reconnected.IsProduction);
    }
}
