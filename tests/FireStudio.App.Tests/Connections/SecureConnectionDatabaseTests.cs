using System.Globalization;
using System.IO;
using System.Net.Sockets;
using FireStudio.App.Connections;
using FireStudio.App.Features.Connect;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Connections;

[Collection(nameof(CoreRuntimeTests))]
public sealed class SecureConnectionDatabaseTests : IDisposable
{
    public SecureConnectionDatabaseTests() => CoreRuntime.Initialize((_, _, _) => { });
    public void Dispose() => CoreRuntime.Shutdown();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VerifiedSshForwardAndRequiredFirebirdEncryptionWorkEndToEnd(bool useKey)
    {
        string? Read(string key) => Environment.GetEnvironmentVariable($"FIRESTUDIO_SECURE_TEST_{key}");
        if (Read("DIRECTORY") is not { } directory || Read("PORT") is not { } port || Read("PASSWORD") is not { } password
            || Read("SSH_PORT") is not { } sshPort || Read("SSH_FINGERPRINT") is not { } fingerprint || Read("SSH_PASSWORD") is not { } sshPassword)
        {
            Assert.Skip("Requires disposable loopback Firebird and SSH servers.");
            return;
        }
        var keyFile = useKey ? Read("SSH_KEY") : null;
        if (useKey && keyFile is null)
        {
            Assert.Skip("Requires an SSH private key fixture.");
            return;
        }
        var sshSecret = useKey ? Read("SSH_PASSPHRASE") ?? string.Empty : sshPassword;
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(directory, $"secure-{Guid.NewGuid():N}.fdb");
        var direct = new ConnectionSettings
        {
            Host = "127.0.0.1", Port = int.Parse(port, CultureInfo.InvariantCulture), Database = path, User = "SYSDBA",
            Password = password, WireEncryption = WireEncryptionMode.Required, AuthClient = "Srp256, Srp", ConnectionTimeoutSeconds = 10,
        };
        var connector = new FirebirdConnector();
        using (var admin = await connector.CreateDatabaseAsync(direct, 8192, "UTF8", token))
        {
            await admin.ExecuteAsync("create table SSH_PROBE (ID integer primary key)", cancellationToken: token);
            await admin.ExecuteAsync("insert into SSH_PROBE values (42)", cancellationToken: token);
            var report = await admin.ExecuteAsync("select mon$wire_encrypted from mon$attachments where mon$attachment_id = current_connection", cancellationToken: token);
            Assert.True(Convert.ToBoolean(report.Rows[0][0], CultureInfo.InvariantCulture));
        }
        try
        {
            var blocked = ConnectionTransport.Copy(direct);
            blocked.WireEncryption = WireEncryptionMode.Disabled;
            await Assert.ThrowsAsync<CoreException>(() => connector.ConnectAsync(blocked, token));

            var tunneled = ConnectionTransport.Copy(direct);
            tunneled.Ssh = new SshConnectionSettings
            {
                Host = "127.0.0.1", Port = int.Parse(sshPort, CultureInfo.InvariantCulture), User = "firestudio-test",
                KeyFile = keyFile, Secret = sshSecret, Fingerprint = "SHA256:" + Convert.ToBase64String(new byte[32]).TrimEnd('='),
            };
            var rejected = await Assert.ThrowsAsync<SshHostKeyException>(() => connector.ConnectAsync(tunneled, token));
            Assert.Equal(fingerprint, rejected.Fingerprint);
            tunneled.Ssh.Fingerprint = fingerprint;

            int forwardPort;
            using (var session = await connector.ConnectAsync(tunneled, token))
            {
                Assert.Same(tunneled, session.Settings);
                Assert.Null(session.TransportSettings.Ssh);
                forwardPort = session.TransportSettings.Port;
                Assert.NotEqual(direct.Port, forwardPort);
                var report = await session.ExecuteAsync("select id from SSH_PROBE", cancellationToken: token);
                Assert.Equal(42L, report.Rows[0][0]);
                using var second = await session.OpenAnotherAsync(token);
                Assert.NotEqual(forwardPort, second.TransportSettings.Port);
                Assert.Equal(42L, (await second.ExecuteAsync("select id from SSH_PROBE", cancellationToken: token)).Rows[0][0]);
            }
            using (var probe = new TcpClient())
                await Assert.ThrowsAsync<SocketException>(async () => await probe.ConnectAsync("127.0.0.1", forwardPort, token));

            var editor = new ConnectDialogViewModel(connector, new FakeProtector())
            {
                Host = direct.Host, Port = direct.Port, Database = path, User = direct.User, Password = password,
                WireEncryption = WireEncryptionMode.Required, AuthClient = direct.AuthClient, ConnectionTimeoutSeconds = 10,
                SshEnabled = true, SshHost = tunneled.Ssh.Host, SshPort = tunneled.Ssh.Port, SshUser = tunneled.Ssh.User,
                SshKeyFile = keyFile ?? "", SshSecret = sshSecret, SshFingerprint = fingerprint,
            };
            await editor.TestConnectionCommand.ExecuteAsync(null);
            Assert.True(editor.TestSucceeded, editor.ErrorMessage);
            Assert.Contains(Strings.Connect_Encrypted, editor.TestSummary);
            Assert.Null(editor.Session);

            // External utilities can use the tunnel with the default fbclient policy, but must never
            // ignore an explicitly configured security policy.
            var utilitySettings = ConnectionTransport.Copy(tunneled);
            utilitySettings.WireEncryption = WireEncryptionMode.Default;
            utilitySettings.AuthClient = "";
            using var utility = await connector.ConnectAsync(utilitySettings, token);
            Assert.Contains("SSH_PROBE", await utility.ExtractMetadataAsync(token));
        }
        finally
        {
            using var cleanup = await connector.ConnectAsync(direct, CancellationToken.None);
            await cleanup.DropDatabaseAsync(CancellationToken.None);
        }
    }
}
