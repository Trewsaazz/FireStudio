using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Connect;

public sealed record ConnectionDiagnostic(string Label, string Status, string Detail, bool Passed);

public sealed partial class ConnectDialogViewModel
{
    private bool _loadingProfile;
    public bool IsRemote => !IsLocal;
    public bool UsesSsh => IsRemote && SshEnabled;
    public string RouteServer => IsLocal ? Strings.Connect_LocalRoute : $"{Host}:{Port}";
    public string RouteTarget => string.IsNullOrWhiteSpace(Database) ? Strings.Connect_RouteTarget : Database;
    public string RouteSsh => $"{SshUser}@{SshHost}:{SshPort}";
    public string RouteKind => IsLocal ? Strings.Connect_LocalRoute : UsesSsh ? Strings.Connect_SshRoute : Strings.Connect_DirectRoute;

    public IReadOnlyList<Choice<ConnectionEnvironment>> Environments { get; } =
    [
        new(ConnectionEnvironment.Unspecified, Strings.Connect_EnvironmentUnspecified),
        new(ConnectionEnvironment.Development, Strings.Connect_EnvironmentDevelopment),
        new(ConnectionEnvironment.Testing, Strings.Connect_EnvironmentTesting),
        new(ConnectionEnvironment.Staging, Strings.Connect_EnvironmentStaging),
        new(ConnectionEnvironment.Production, Strings.Connect_EnvironmentProduction),
    ];
    public IReadOnlyList<Choice<WireEncryptionMode>> WireModes { get; } =
    [
        new(WireEncryptionMode.Default, Strings.Connect_WireDefault),
        new(WireEncryptionMode.Required, Strings.Connect_WireRequired),
        new(WireEncryptionMode.Enabled, Strings.Connect_WireEnabled),
        new(WireEncryptionMode.Disabled, Strings.Connect_WireDisabled),
    ];

    [ObservableProperty]
    public partial ConnectionEnvironment Environment { get; set; }
    [ObservableProperty]
    public partial bool IsFavorite { get; set; }
    [ObservableProperty]
    public partial WireEncryptionMode WireEncryption { get; set; }
    [ObservableProperty]
    public partial string AuthClient { get; set; } = string.Empty;
    [ObservableProperty]
    public partial int ConnectionTimeoutSeconds { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesSsh), nameof(RouteKind))]
    public partial bool SshEnabled { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RouteSsh))]
    public partial string SshHost { get; set; } = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RouteSsh))]
    public partial int SshPort { get; set; } = 22;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RouteSsh))]
    public partial string SshUser { get; set; } = string.Empty;
    [ObservableProperty]
    public partial string SshKeyFile { get; set; } = string.Empty;
    [ObservableProperty]
    public partial string SshSecret { get; set; } = string.Empty;
    [ObservableProperty]
    public partial bool RememberSshSecret { get; set; }
    [ObservableProperty]
    public partial string SshFingerprint { get; set; } = string.Empty;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UseFingerprintCommand))]
    public partial string? PresentedFingerprint { get; private set; }

    [ObservableProperty]
    public partial string TestStatus { get; private set; } = Strings.Connect_NoDiagnostics;
    [ObservableProperty]
    public partial string? TestSummary { get; private set; }
    [ObservableProperty]
    public partial bool TestSucceeded { get; private set; }
    public ObservableCollection<ConnectionDiagnostic> Diagnostics { get; } = [];

    partial void OnEnvironmentChanged(ConnectionEnvironment value)
    {
        if (_loadingProfile)
            return;
        IsProduction = value == ConnectionEnvironment.Production;
        var color = value switch
        {
            ConnectionEnvironment.Development => "Green", ConnectionEnvironment.Testing => "Blue",
            ConnectionEnvironment.Staging => "Amber", ConnectionEnvironment.Production => "Red", _ => null,
        };
        SelectedColor = ColorChoices.First(c => c.Tag == color);
    }

    partial void OnIsProductionChanged(bool value)
    {
        if (_loadingProfile)
            return;
        if (value)
            Environment = ConnectionEnvironment.Production;
        else if (Environment == ConnectionEnvironment.Production)
            Environment = ConnectionEnvironment.Unspecified;
    }

    partial void OnSshHostChanged(string value) => PresentedFingerprint = null;
    partial void OnSshPortChanged(int value) => PresentedFingerprint = null;

    private void LoadAdvanced(SavedConnection profile)
    {
        Environment = profile.IsProduction ? ConnectionEnvironment.Production : profile.Environment;
        IsFavorite = profile.IsFavorite;
        WireEncryption = profile.WireEncryption;
        AuthClient = profile.AuthClient ?? string.Empty;
        ConnectionTimeoutSeconds = profile.ConnectionTimeoutSeconds;
        SshEnabled = profile.Ssh is not null;
        SshHost = profile.Ssh?.Host ?? string.Empty;
        SshPort = profile.Ssh?.Port ?? 22;
        SshUser = profile.Ssh?.User ?? string.Empty;
        SshKeyFile = profile.Ssh?.KeyFile ?? string.Empty;
        SshFingerprint = profile.Ssh?.Fingerprint ?? string.Empty;
        RememberSshSecret = profile.Ssh?.ProtectedSecret is not null && IsForSavedConnection;
    }

    private bool CanReusePassword => _prefill is { } saved && saved.IsLocal == IsLocal
        && (IsLocal || saved.Host.Equals(Host.Trim(), StringComparison.OrdinalIgnoreCase) && saved.Port == Port)
        && saved.User.Equals(User.Trim(), StringComparison.OrdinalIgnoreCase)
        && (saved.Ssh is not null) == UsesSsh
        && (!UsesSsh || CanReuseSshSecret);

    private void OnDiagnosticInputChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(IsLocal) or nameof(Host) or nameof(Port) or nameof(Database) or nameof(User)
            or nameof(Password) or nameof(Role) or nameof(Charset) or nameof(WireEncryption) or nameof(AuthClient)
            or nameof(ConnectionTimeoutSeconds) or nameof(SshEnabled) or nameof(SshHost) or nameof(SshPort)
            or nameof(SshUser) or nameof(SshKeyFile) or nameof(SshSecret) or nameof(SshFingerprint)))
            return;
        OnPropertyChanged(nameof(PasswordPlaceholder));
        if (IsBusy || Diagnostics.Count == 0)
            return;
        Diagnostics.Clear();
        TestSummary = null;
        TestSucceeded = false;
        TestStatus = Strings.Connect_NoDiagnostics;
        ErrorMessage = null;
    }

    private string EffectivePassword => Password.Length > 0 ? Password : RememberPassword && CanReusePassword
        && _prefill?.ProtectedPassword is { } protectedPassword ? _protector.Unprotect(protectedPassword) ?? string.Empty : string.Empty;

    private bool CanReuseSshSecret => _prefill?.Ssh is { } saved && saved.Host.Equals(SshHost.Trim(), StringComparison.OrdinalIgnoreCase)
        && saved.Port == SshPort && saved.User == SshUser.Trim() && (saved.KeyFile ?? string.Empty) == SshKeyFile.Trim()
        && saved.Fingerprint == SshFingerprint.Trim();

    private string EffectiveSshSecret => SshSecret.Length > 0 ? SshSecret : RememberSshSecret && CanReuseSshSecret
        && _prefill?.Ssh?.ProtectedSecret is { } encrypted ? _protector.Unprotect(encrypted) ?? string.Empty : string.Empty;

    private SshProfile? BuildSshProfile() => !UsesSsh ? null : new SshProfile
    {
        Host = SshHost.Trim(), Port = SshPort, User = SshUser.Trim(),
        KeyFile = string.IsNullOrWhiteSpace(SshKeyFile) ? null : SshKeyFile.Trim(), Fingerprint = SshFingerprint.Trim(),
        ProtectedSecret = !RememberSshSecret ? null : SshSecret.Length > 0 ? _protector.Protect(SshSecret)
            : CanReuseSshSecret ? _prefill?.Ssh?.ProtectedSecret : null,
    };

    private bool CanUseFingerprint() => PresentedFingerprint is not null && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanUseFingerprint))]
    private void UseFingerprint()
    {
        if (PresentedFingerprint is { } fingerprint)
            SshFingerprint = fingerprint;
        PresentedFingerprint = null;
    }

    internal bool ValidateProfile()
    {
        if (string.IsNullOrWhiteSpace(Database) || (!IsLocal && (string.IsNullOrWhiteSpace(Host) || Port is < 1 or > 65535
            || ConnectionTimeoutSeconds < 0 || !Enum.IsDefined(WireEncryption)
            || AuthClient.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.' or ',' or ';' or ' ')))))
            ErrorMessage = Strings.Connect_InvalidSettings;
        else if (UsesSsh && (string.IsNullOrWhiteSpace(SshHost) || string.IsNullOrWhiteSpace(SshUser) || SshPort is < 1 or > 65535))
            ErrorMessage = Strings.Connect_InvalidSsh;
        else if (UsesSsh && !string.IsNullOrWhiteSpace(SshFingerprint) && !ConnectionTransport.IsValidFingerprint(SshFingerprint))
            ErrorMessage = Strings.Connect_InvalidSshFingerprint;
        else
        {
            ErrorMessage = null;
            return true;
        }
        return false;
    }

    [RelayCommand(CanExecute = nameof(CanConnect), IncludeCancelCommand = true)]
    private async Task TestConnectionAsync(CancellationToken token)
    {
        Diagnostics.Clear();
        TestSummary = null;
        TestSucceeded = false;
        PresentedFingerprint = null;
        var step = Strings.Connect_TestInput;
        if (!ValidateProfile())
        {
            Diagnostics.Add(new(step, Strings.Connect_TestFailedStep, ErrorMessage!, false));
            TestStatus = Strings.Connect_TestFailed;
            return;
        }
        Pass(step, string.Empty);
        IsBusy = true;
        TestStatus = Strings.Connect_Testing;
        try
        {
            var settings = ToSettings();
            settings.ReadOnly = true;
            if (settings.ConnectionTimeoutSeconds == 0)
                settings.ConnectionTimeoutSeconds = 15;
            if (IsLocal)
            {
                step = Strings.Connect_TestLocalFile;
                if (!File.Exists(settings.Database))
                    throw new IOException(Strings.Connect_TestFileMissing);
                Pass(step, settings.Database);
            }
            else
            {
                var server = settings.Ssh?.Host ?? settings.Host;
                var port = settings.Ssh?.Port ?? settings.Port;
                using var probe = CancellationTokenSource.CreateLinkedTokenSource(token);
                probe.CancelAfter(TimeSpan.FromSeconds(8));
                try
                {
                    step = Strings.Connect_TestDns;
                    var addresses = await Dns.GetHostAddressesAsync(server, probe.Token);
                    Pass(step, string.Join(", ", addresses.Select(a => a.ToString())));
                    step = Strings.Connect_TestTcp;
                    var timing = Stopwatch.StartNew();
                    using var tcp = new TcpClient();
                    await tcp.ConnectAsync(addresses, port, probe.Token);
                    Pass(step, $"{server}:{port} · {timing.Elapsed.TotalMilliseconds:0} ms");
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw new IOException(Strings.Connect_ProbeTimeout);
                }
            }

            step = UsesSsh ? Strings.Connect_TestSsh : Strings.Connect_TestAttach;
            var clock = Stopwatch.StartNew();
            using var session = await _connector.ConnectAsync(settings, token);
            token.ThrowIfCancellationRequested();
            if (UsesSsh)
                Pass(Strings.Connect_TestSsh, SshFingerprint);
            Pass(Strings.Connect_TestAttach, session.Details.ServerVersion);
            step = Strings.Connect_TestInfo;
            var details = session.Details;
            TestSummary = string.Format(CultureInfo.CurrentCulture, Strings.Connect_TestStatus,
                details.ServerVersion, details.OdsMajor, details.OdsMinor, details.SqlDialect, clock.Elapsed.TotalMilliseconds);
            try
            {
                var result = await session.ExecuteAsync(details.OdsMajor >= 13
                    ? "select mon$auth_method, mon$wire_encrypted from mon$attachments where mon$attachment_id = current_connection"
                    : "select mon$auth_method from mon$attachments where mon$attachment_id = current_connection", cancellationToken: token);
                var row = result.Rows.FirstOrDefault();
                var auth = row?.FirstOrDefault()?.ToString()?.Trim() ?? Strings.Connect_NotReported;
                var wire = IsLocal ? Strings.Connect_LocalRoute : row is { Length: > 1 } && row[1] is not null
                    ? Convert.ToBoolean(row[1], CultureInfo.InvariantCulture) ? Strings.Connect_Encrypted : Strings.Connect_Unencrypted
                    : Strings.Connect_NotReported;
                TestSummary += $"\n{string.Format(Strings.Connect_AuthResult, auth)}\n{string.Format(Strings.Connect_WireResult, wire)}";
            }
            catch (CoreException)
            {
                TestSummary += $"\n{string.Format(Strings.Connect_AuthResult, Strings.Connect_NotReported)}\n{string.Format(Strings.Connect_WireResult, Strings.Connect_NotReported)}";
            }
            Pass(step, string.Empty);
            TestSucceeded = true;
            TestStatus = Strings.Connect_TestSuccess;
        }
        catch (OperationCanceledException) { TestStatus = Strings.Connect_TestCancelled; }
        catch (Exception ex) when (ex is CoreException or IOException or SocketException or ArgumentException or UnauthorizedAccessException)
        {
            if (ex is SshHostKeyException pin)
                PresentedFingerprint = pin.Fingerprint;
            else if (ex is CoreException && UsesSsh && step == Strings.Connect_TestSsh && ex is not SshTransportException)
            {
                Pass(step, SshFingerprint);
                step = Strings.Connect_TestAttach;
            }
            ErrorMessage = ex.Message;
            Diagnostics.Add(new(step, Strings.Connect_TestFailedStep, ex.Message, false));
            TestStatus = Strings.Connect_TestFailed;
        }
        finally
        {
            IsBusy = false;
            UseFingerprintCommand.NotifyCanExecuteChanged();
        }
    }

    private void Pass(string label, string detail) => Diagnostics.Add(new(label, Strings.Connect_TestPassed, detail, true));
}
