using System.IO;
using System.Net.Sockets;
using FireStudio.App.Resources;
using FireStudio.Bridge;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace FireStudio.App.Connections;

internal class SshTransportException(string message) : CoreException(message, CoreErrorKind.Connection);

internal sealed class SshHostKeyException(string message, string fingerprint) : SshTransportException(message)
{
    public string Fingerprint { get; } = fingerprint;
}

// Owns a loopback-only local forward for one attachment. The logical settings remain unchanged,
// so the Explorer, recent connections and saved sessions never learn the ephemeral port.
internal sealed class ConnectionTransport(ConnectionSettings effective, SshClient? client = null, ForwardedPortLocal? forward = null) : IDisposable
{
    public ConnectionSettings Effective { get; } = effective;

    public static async Task<ConnectionTransport> OpenAsync(ConnectionSettings settings, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (settings.Ssh is not { } ssh)
            return new ConnectionTransport(settings);
        if (string.IsNullOrWhiteSpace(settings.Host) || string.IsNullOrWhiteSpace(ssh.Host) ||
            string.IsNullOrWhiteSpace(ssh.User) || ssh.Port is < 1 or > 65535 || settings.Port is < 1 or > 65535)
            throw new CoreException(Strings.Connect_InvalidSsh, CoreErrorKind.InvalidArgument);

        SshClient? client = null;
        ForwardedPortLocal? forward = null;
        PrivateKeyFile? key = null;
        string? rejectedFingerprint = null;
        try
        {
            var secret = ssh.Secret ?? string.Empty;
            ConnectionInfo info;
            if (string.IsNullOrWhiteSpace(ssh.KeyFile))
                info = new PasswordConnectionInfo(ssh.Host, ssh.Port, ssh.User, secret);
            else
            {
                key = secret.Length == 0 ? new PrivateKeyFile(ssh.KeyFile) : new PrivateKeyFile(ssh.KeyFile, secret);
                info = new PrivateKeyConnectionInfo(ssh.Host, ssh.Port, ssh.User, key);
            }
            info.Timeout = TimeSpan.FromSeconds(settings.ConnectionTimeoutSeconds > 0 ? settings.ConnectionTimeoutSeconds : 15);
            client = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
            client.HostKeyReceived += (_, args) =>
            {
                args.CanTrust = FingerprintMatches(ssh.Fingerprint, args.FingerPrintSHA256);
                if (!args.CanTrust)
                    rejectedFingerprint = "SHA256:" + args.FingerPrintSHA256;
            };
            await client.ConnectAsync(token).ConfigureAwait(false);
            forward = new ForwardedPortLocal("127.0.0.1", 0, settings.Host, (uint)settings.Port);
            client.AddForwardedPort(forward);
            forward.Start();
            token.ThrowIfCancellationRequested();
            var effective = Copy(settings);
            effective.Host = "127.0.0.1";
            effective.Port = checked((int)forward.BoundPort);
            effective.Ssh = null;
            return new ConnectionTransport(effective, client, forward);
        }
        catch (Exception ex)
        {
            try { forward?.Dispose(); } finally { client?.Dispose(); }
            if (ex is OperationCanceledException)
                throw;
            if (rejectedFingerprint is not null)
                throw new SshHostKeyException(string.Format(Strings.Connect_SshHostKeyRejected, rejectedFingerprint), rejectedFingerprint);
            if (ex is SshException or SocketException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                var message = ex.Message;
                if (!string.IsNullOrEmpty(ssh.Secret))
                    message = message.Replace(ssh.Secret, "…", StringComparison.Ordinal);
                throw new SshTransportException(string.Format(Strings.Connect_SshFailed, message));
            }
            throw;
        }
        finally { key?.Dispose(); }
    }

    internal static bool FingerprintMatches(string? expected, string actual)
    {
        var pin = expected?.Trim() ?? string.Empty;
        if (pin.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase))
            pin = pin[7..];
        return pin.Length > 0 && string.Equals(pin.TrimEnd('='), actual.TrimEnd('='), StringComparison.Ordinal);
    }

    internal static bool IsValidFingerprint(string? fingerprint)
    {
        var pin = fingerprint?.Trim() ?? string.Empty;
        if (pin.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase))
            pin = pin[7..];
        pin = pin.TrimEnd('=');
        Span<byte> bytes = stackalloc byte[32];
        return pin.Length == 43 && Convert.TryFromBase64String(pin + "=", bytes, out var length) && length == bytes.Length;
    }

    internal static ConnectionSettings Copy(ConnectionSettings value) => new()
    {
        Host = value.Host, Port = value.Port, Database = value.Database, User = value.User,
        Password = value.Password, Role = value.Role, Charset = value.Charset, ReadOnly = value.ReadOnly,
        WireEncryption = value.WireEncryption, AuthClient = value.AuthClient,
        ConnectionTimeoutSeconds = value.ConnectionTimeoutSeconds, Ssh = value.Ssh,
    };

    internal static void EnsureUtilitySettings(ConnectionSettings settings)
    {
        // The shipped command-line utilities cannot receive a per-attachment DPB/SPB configuration.
        // Never allow one to connect directly in place of a tunnel or silently ignore security policy.
        if (settings.Ssh is not null || (!string.IsNullOrWhiteSpace(settings.Host) &&
            (settings.WireEncryption != WireEncryptionMode.Default || !string.IsNullOrWhiteSpace(settings.AuthClient))))
            throw new IOException(Strings.Connect_UtilitySecurityPolicy);
    }

    public void Dispose()
    {
        try { forward?.Dispose(); } finally { client?.Dispose(); }
    }
}
