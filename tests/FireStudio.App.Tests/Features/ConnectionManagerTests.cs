using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FireStudio.App.Connections;
using FireStudio.App.Features.Connect;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features;

public sealed class ConnectionManagerTests : IDisposable
{
    private readonly TempSavedConnections _temp = new();
    private readonly FakeDialogService _dialogs = new() { ConfirmAnswer = true };
    private readonly FakeConnector _connector = new();
    private readonly FakeProtector _protector = new();
    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);
    private static readonly string Fingerprint = "SHA256:" + Convert.ToBase64String(new byte[32]).TrimEnd('=');

    private ConnectionManagerViewModel OpenManager() => new(_temp.Saved, _connections, _temp.CreateRecent(_connections),
        new ConnectionCoordinator(_dialogs, _connector, _protector, _connections, _temp.Saved), _connector, _protector, _dialogs);

    public void Dispose() { _connections.Dispose(); _temp.Dispose(); }

    private SavedConnection Production() => new()
    {
        Name = "Production Orders", Host = "10.20.30.5", Database = "orders", User = "ALICE", Folder = "Production",
        IsProduction = true, Environment = ConnectionEnvironment.Production, IsFavorite = true, ColorTag = "Red",
        WireEncryption = WireEncryptionMode.Required, AuthClient = "Srp256, Srp", ProtectedPassword = "protected:db-secret",
        Ssh = new SshProfile { Host = "jump.example.com", Port = 2222, User = "deploy", Fingerprint = Fingerprint, ProtectedSecret = "protected:ssh-secret" },
    };

    [Fact]
    public void ProfilesSearchGroupFavoriteDuplicateAndRemoveWithoutCopyingCredentials()
    {
        var production = Production();
        _temp.Saved.Add(production);
        _temp.Saved.Add(new SavedConnection { Name = "Development", Database = "dev", Host = "localhost", Folder = "Team" });
        using var manager = OpenManager();
        Assert.Equal(2, manager.Profiles.Count);
        Assert.Equal(production.Id, manager.SelectedProfile!.Profile.Id);
        manager.Filter = ProfileFilter.Favorites;
        Assert.Single(manager.Profiles);
        manager.Filter = ProfileFilter.All;
        manager.Search = "Team";
        Assert.Equal("Development", Assert.Single(manager.Profiles).Name);
        manager.Search = "";
        manager.SelectedProfile = manager.Profiles.Single(p => p.Profile.Id == production.Id);
        manager.DuplicateCommand.Execute(null);
        Assert.Contains("copy", manager.Editor.ConnectionName, StringComparison.OrdinalIgnoreCase);
        Assert.False(manager.Editor.RememberPassword);
        Assert.False(manager.Editor.RememberSshSecret);
        manager.SaveProfileCommand.Execute(null);
        var duplicate = _temp.Saved.Items.Single(c => c.Id != production.Id && c.Name.Contains("copy"));
        Assert.Null(duplicate.ProtectedPassword);
        Assert.Null(duplicate.Ssh!.ProtectedSecret);
        Assert.Equal(WireEncryptionMode.Required, duplicate.WireEncryption);
        manager.ToggleFavoriteCommand.Execute(null);
        Assert.True(_temp.Saved.Find(duplicate.Id)!.IsFavorite);
        manager.RemoveCommand.Execute(null);
        Assert.Null(_temp.Saved.Find(duplicate.Id));
        Assert.Equal(2, _temp.Store.Load().Count);
    }

    [Fact]
    public async Task SaveOfflineThenConnectKeepsInMemoryCredentialsAndProductionSafety()
    {
        using var manager = OpenManager();
        var editor = manager.Editor;
        editor.ConnectionName = "Orders";
        editor.Database = "orders";
        editor.Password = "temporary-db";
        editor.SshEnabled = true;
        editor.SshHost = "jump.example.com";
        editor.SshUser = "deploy";
        editor.SshFingerprint = Fingerprint;
        editor.SshSecret = "temporary-ssh";
        editor.Environment = ConnectionEnvironment.Production;
        editor.WireEncryption = WireEncryptionMode.Required;
        manager.SaveProfileCommand.Execute(null);
        var profile = Assert.Single(_temp.Saved.Items);
        Assert.True(profile.IsProduction);
        Assert.Equal("Red", profile.ColorTag);
        Assert.Null(profile.ProtectedPassword);
        Assert.Null(profile.Ssh!.ProtectedSecret);
        Assert.Same(editor, manager.Editor);
        await manager.ConnectCommand.ExecuteAsync(null);
        Assert.True(manager.IsConnected);
        Assert.False(manager.CanEdit);
        Assert.Equal("temporary-db", _connector.LastSettings!.Password);
        Assert.Equal("temporary-ssh", _connector.LastSettings.Ssh!.Secret);
        Assert.True(manager.LastConnection!.IsProduction);
        _connections.ConfirmDisconnect = _ => Task.FromResult(false);
        await manager.DisconnectCommand.ExecuteAsync(null);
        Assert.True(manager.IsConnected);
        _connections.ConfirmDisconnect = _ => Task.FromResult(true);
        await manager.DisconnectCommand.ExecuteAsync(null);
        Assert.False(manager.IsConnected);
        Assert.True(manager.CanEdit);
    }

    [Fact]
    public void ProfileSecurityRoundTripsWithoutExportingOrReusingSecretsOnANewHost()
    {
        var profile = Production();
        _temp.Saved.Add(profile);
        Assert.Equal(profile, Assert.Single(_temp.Store.Load()));
        var editor = new ConnectDialogViewModel(_connector, _protector);
        editor.LoadFrom(profile);
        var settings = editor.ToSettings();
        Assert.Equal("db-secret", settings.Password);
        Assert.Equal("ssh-secret", settings.Ssh!.Secret);
        Assert.Equal(Fingerprint, settings.Ssh.Fingerprint);
        editor.SshHost = "another.example.com";
        Assert.Empty(editor.ToSettings().Password);
        Assert.Empty(editor.ToSettings().Ssh!.Secret);
        Assert.Null(editor.BuildProfile().ProtectedPassword);
        Assert.Null(editor.BuildProfile().Ssh!.ProtectedSecret);
        var json = SavedConnectionsTransfer.ExportToJson([profile]);
        Assert.DoesNotContain("db-secret", json);
        Assert.DoesNotContain("ssh-secret", json);
        Assert.DoesNotContain("protectedSecret", json, StringComparison.OrdinalIgnoreCase);
        using var imported = new TempSavedConnections();
        SavedConnectionsTransfer.ImportFromJson(json, imported.Saved);
        var copy = Assert.Single(imported.Saved.Items);
        Assert.Equal(profile.Ssh! with { ProtectedSecret = null }, copy.Ssh);
        Assert.Equal(profile.WireEncryption, copy.WireEncryption);
        Assert.Equal(profile.Environment, copy.Environment);
        Assert.True(copy.IsFavorite);
    }

    [Fact]
    public async Task DiagnosticTestsDisposeTheirSessionsAndClearStaleResults()
    {
        var path = Path.GetTempFileName();
        try
        {
            var editor = new ConnectDialogViewModel(_connector, _protector) { IsLocal = true, Database = path };
            var session = new FakeSession(path, "");
            _connector.Sessions.Enqueue(session);
            await editor.TestConnectionCommand.ExecuteAsync(null);
            Assert.True(editor.TestSucceeded);
            Assert.All(editor.Diagnostics, step => Assert.True(step.Passed));
            Assert.Equal(1, session.DisposeCount);
            Assert.Null(editor.Session);
            Assert.True(_connector.LastSettings!.ReadOnly);
            Assert.Contains(session.Details.ServerVersion, editor.TestSummary);
            editor.Database = path + ".missing";
            Assert.Empty(editor.Diagnostics);
            Assert.False(editor.TestSucceeded);
            await editor.TestConnectionCommand.ExecuteAsync(null);
            Assert.Contains(editor.Diagnostics, step => !step.Passed);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task UnknownSshFingerprintIsPresentedButNeverAutomaticallyAccepted()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var editor = new ConnectDialogViewModel(_connector, _protector)
        {
            Database = "orders", SshEnabled = true, SshHost = "127.0.0.1", SshPort = ((IPEndPoint)listener.LocalEndpoint).Port, SshUser = "deploy",
        };
        _connector.Failure = new SshHostKeyException("Unknown host key", Fingerprint);
        await editor.TestConnectionCommand.ExecuteAsync(null);
        Assert.Equal(Fingerprint, editor.PresentedFingerprint);
        Assert.Empty(editor.SshFingerprint);
        Assert.False(editor.TestSucceeded);
        editor.UseFingerprintCommand.Execute(null);
        Assert.Equal(Fingerprint, editor.SshFingerprint);
        Assert.Null(editor.PresentedFingerprint);
        Assert.False(ConnectionTransport.FingerprintMatches(null, Fingerprint[7..]));
        Assert.False(ConnectionTransport.FingerprintMatches("SHA256:wrong", Fingerprint[7..]));
        Assert.True(ConnectionTransport.FingerprintMatches(Fingerprint, Fingerprint[7..]));
        Assert.Throws<IOException>(() => ConnectionTransport.EnsureUtilitySettings(editor.ToSettings()));
    }

    [Fact]
    public void SshAndDirectConnectionsHaveSeparateSessionIdentity()
    {
        var direct = new FakeSession("orders", "localhost");
        var tunneled = new FakeSession("orders", "localhost");
        tunneled.Settings.Ssh = new SshConnectionSettings { Host = "jump-a", Port = 22, User = "deploy", Fingerprint = Fingerprint };
        var target = SqlEditorTarget.Of(new ActiveConnection(tunneled, null), "Orders");
        Assert.False(target.Matches(new ActiveConnection(direct, null)));
        Assert.True(target.Matches(new ActiveConnection(tunneled, null)));
    }

    [Fact]
    public void VisualManagerShowsProfilesAndSecurityRouteWithoutBindingErrors() => Sta.Run(() =>
    {
        _temp.Saved.Add(Production());
        _temp.Saved.Add(new SavedConnection { Name = "Development", Host = "localhost", Database = "development", Folder = "Engineering", Environment = ConnectionEnvironment.Development });
        _temp.Saved.Add(new SavedConnection { Name = "Test database", Host = "testing.internal", Database = "test", Folder = "Engineering", Environment = ConnectionEnvironment.Testing });
        using var errors = new BindingErrors();
        using var manager = OpenManager();
        var dialog = new ConnectionManagerDialog(manager) { ShowActivated = false, Left = -10000, Top = -10000 };
        ControlGalleryTests.ApplyTheme(dialog.Resources, AppTheme.Forge);
        dialog.Show();
        try
        {
            dialog.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            var list = (ListBox)dialog.FindName("ProfilesList");
            Assert.Equal(3, list.Items.Count);
            Assert.True(manager.Editor.UsesSsh);
            Assert.Equal("deploy@jump.example.com:2222", manager.Editor.RouteSsh);
            ControlGalleryTests.Save(dialog, "connection-manager.png");
            ((TabItem)dialog.FindName("SecurityTab")).IsSelected = true;
            dialog.UpdateLayout();
            ControlGalleryTests.Save(dialog, "connection-manager-security.png");
            ((TextBox)dialog.FindName("ProfileSearch")).Text = "Development";
            Assert.Single(list.Items);
            Assert.Empty(errors.Messages);
        }
        finally { dialog.Close(); }
    });
}
