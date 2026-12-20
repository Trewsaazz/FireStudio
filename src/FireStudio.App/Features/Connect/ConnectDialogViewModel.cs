using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.Bridge;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FireStudio.App.Features.Connect;

public sealed record ConnectionColorChoice(string? Tag, string Label);

// The "Connect to Database" form. Connects on submit and stays open, showing the error, if it fails.
public sealed partial class ConnectDialogViewModel : ObservableObject
{
    private readonly IDatabaseConnector _connector;
    private readonly ICredentialProtector _protector;
    private SavedConnection? _prefill;

    public ConnectDialogViewModel(IDatabaseConnector connector, ICredentialProtector protector)
    {
        _connector = connector;
        _protector = protector;

        Host = "localhost";
        Port = 3050;
        Database = string.Empty;
        User = "SYSDBA";
        Password = string.Empty;
        Role = string.Empty;
        Charset = "UTF8";
        ConnectionName = string.Empty;
        SelectedColor = ColorChoices[0];
        PropertyChanged += OnDiagnosticInputChanged;
    }

    // True to open a database file on this computer with the embedded engine, no server needed.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DatabasePlaceholder), nameof(PasswordPlaceholder), nameof(IsRemote), nameof(UsesSsh), nameof(RouteServer), nameof(RouteTarget), nameof(RouteKind))]
    public partial bool IsLocal { get; set; }

    public string DatabasePlaceholder => IsLocal ? Strings.Connect_LocalDatabasePlaceholder : Strings.Connect_DatabasePlaceholder;

    public string PasswordPlaceholder => RememberPassword && CanReusePassword && _prefill?.ProtectedPassword is not null
        ? Strings.Connect_PasswordSaved : IsLocal ? Strings.Connect_LocalPasswordPlaceholder : Strings.Connect_PasswordPlaceholder;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RouteServer))]
    public partial string Host { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RouteServer))]
    public partial int Port { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    [NotifyCanExecuteChangedFor(nameof(TestConnectionCommand))]
    [NotifyPropertyChangedFor(nameof(RouteTarget))]
    public partial string Database { get; set; }

    [ObservableProperty]
    public partial string User { get; set; }

    // Set from the view's PasswordBox, which cannot be data-bound.
    [ObservableProperty]
    public partial string Password { get; set; }

    [ObservableProperty]
    public partial string Role { get; set; }

    [ObservableProperty]
    public partial string Charset { get; set; }

    // Whether to remember these details as a saved connection after connecting.
    [ObservableProperty]
    public partial bool SaveConnection { get; set; }

    // Name for the saved connection. Blank means "use the database file name".
    [ObservableProperty]
    public partial string ConnectionName { get; set; }

    // True when the dialog was opened for an existing saved connection.
    [ObservableProperty]
    public partial bool IsForSavedConnection { get; private set; }

    // Whether to keep the password, encrypted for the current Windows user.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PasswordPlaceholder))]
    public partial bool RememberPassword { get; set; }

    public IReadOnlyList<ConnectionColorChoice> ColorChoices { get; } =
    [
        new(null, Strings.ConnectionColor_Default),
        new("Red", Strings.ConnectionColor_Red),
        new("Amber", Strings.ConnectionColor_Amber),
        new("Green", Strings.ConnectionColor_Green),
        new("Blue", Strings.ConnectionColor_Blue),
        new("Purple", Strings.ConnectionColor_Purple),
    ];

    [ObservableProperty]
    public partial ConnectionColorChoice SelectedColor { get; set; }

    // Whether a new saved connection is a production database (see SavedConnection.IsProduction).
    [ObservableProperty]
    public partial bool IsProduction { get; set; }

    [ObservableProperty]
    public partial bool IsReadOnly { get; set; }

    [ObservableProperty]
    public partial string Folder { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    [NotifyCanExecuteChangedFor(nameof(TestConnectionCommand))]
    [NotifyCanExecuteChangedFor(nameof(UseFingerprintCommand))]
    public partial bool IsBusy { get; set; }

    // Why the last attempt failed, in Firebird's words. Null when there is nothing to show.
    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    // The open session once Connect succeeds.
    public IDatabaseSession? Session { get; private set; }

    // Raised after a successful connect so the view can close.
    public event EventHandler? Connected;

    // Pre-fills the form; only the password is left to enter. With isSaved, the dialog is for that
    // saved connection (and can update its password); otherwise the details are just a starting point.
    public void LoadFrom(SavedConnection connection, bool isSaved = true)
    {
        _prefill = isSaved ? connection : null;
        IsForSavedConnection = isSaved;
        RememberPassword = isSaved && connection.HasSavedPassword;
        Password = string.Empty;
        SshSecret = string.Empty;
        _loadingProfile = true;
        ConnectionName = connection.Name;
        IsLocal = connection.IsLocal;
        Host = connection.Host;
        Port = connection.Port;
        Database = connection.Database;
        User = connection.User;
        Role = connection.Role;
        Charset = connection.Charset;
        IsProduction = connection.IsProduction;
        IsReadOnly = connection.IsReadOnly;
        Folder = connection.Folder ?? string.Empty;
        LoadAdvanced(connection);
        SelectedColor = ColorChoices.FirstOrDefault(c => c.Tag == connection.ColorTag) ?? ColorChoices[0];
        _loadingProfile = false;
    }

    // What to store after a successful connect: a new saved connection if the user asked for one, an
    // update of the pre-filled one if its remembered password changed, or null. The password is only
    // ever included encrypted.
    public SavedConnection? CreateSavedConnection()
    {
        if (_prefill is null && !SaveConnection)
            return null;
        var profile = BuildProfile();
        return profile == _prefill ? null : profile;
    }

    internal SavedConnection BuildProfile()
    {
        var protectedPassword = RememberPassword
            ? Password.Length > 0 ? _protector.Protect(Password) : CanReusePassword ? _prefill?.ProtectedPassword : null
            : null;
        return new SavedConnection
        {
            Id = _prefill?.Id ?? Guid.NewGuid(),
            Name = string.IsNullOrWhiteSpace(ConnectionName) ? DatabaseNames.FromPath(Database.Trim()) : ConnectionName.Trim(),
            IsLocal = IsLocal,
            Host = IsLocal ? string.Empty : Host.Trim(),
            Port = IsLocal ? 3050 : Port,
            Database = Database.Trim(),
            User = User.Trim(),
            Role = Role.Trim(),
            Charset = Charset.Trim(),
            ProtectedPassword = protectedPassword,
            IsProduction = IsProduction,
            IsReadOnly = IsReadOnly,
            Folder = string.IsNullOrWhiteSpace(Folder) ? null : Folder.Trim(),
            ColorTag = SelectedColor?.Tag,
            Environment = IsProduction ? ConnectionEnvironment.Production : Environment,
            IsFavorite = IsFavorite,
            WireEncryption = IsLocal ? WireEncryptionMode.Default : WireEncryption,
            AuthClient = IsLocal ? string.Empty : AuthClient.Trim(),
            ConnectionTimeoutSeconds = IsLocal ? 0 : ConnectionTimeoutSeconds,
            Ssh = BuildSshProfile(),
        };
    }

    internal void MarkSaved(SavedConnection profile)
    {
        _prefill = profile;
        IsForSavedConnection = true;
        SaveConnection = true;
    }

    public ConnectionSettings ToSettings() => new()
    {
        Host = IsLocal ? string.Empty : Host.Trim(),
        Port = IsLocal ? 3050 : Port,
        Database = Database.Trim(),
        User = User.Trim(),
        Password = EffectivePassword,
        Role = Role.Trim(),
        Charset = Charset.Trim(),
        ReadOnly = IsReadOnly,
        WireEncryption = IsLocal ? WireEncryptionMode.Default : WireEncryption,
        AuthClient = IsLocal ? string.Empty : AuthClient.Trim(),
        ConnectionTimeoutSeconds = IsLocal ? 0 : ConnectionTimeoutSeconds,
        Ssh = UsesSsh ? new SshConnectionSettings
        {
            Host = SshHost.Trim(), Port = SshPort, User = SshUser.Trim(), KeyFile = SshKeyFile.Trim(),
            Fingerprint = SshFingerprint.Trim(), Secret = EffectiveSshSecret,
        } : null,
    };

    private bool CanConnect() => !IsBusy && !string.IsNullOrWhiteSpace(Database);

    [RelayCommand(CanExecute = nameof(CanConnect), IncludeCancelCommand = true)]
    private async Task ConnectAsync(CancellationToken token)
    {
        if (!ValidateProfile())
            return;
        IsBusy = true;
        ErrorMessage = null;
        PresentedFingerprint = null;
        Session = null;
        try
        {
            Session = await _connector.ConnectAsync(ToSettings(), token);
            if (token.IsCancellationRequested)
            {
                Session.Dispose();
                Session = null;
            }
        }
        catch (OperationCanceledException) { }
        catch (CoreException ex)
        {
            // Expected failures (wrong path, wrong password, server down): show them in the form.
            ErrorMessage = ex.Message;
            if (ex is SshHostKeyException pin)
                PresentedFingerprint = pin.Fingerprint;
        }
        finally
        {
            IsBusy = false;
        }

        // Only once no longer busy: the dialog closes on Connected, and it refuses to close while
        // a connect attempt is running.
        if (Session is not null)
            Connected?.Invoke(this, EventArgs.Empty);
    }
}
