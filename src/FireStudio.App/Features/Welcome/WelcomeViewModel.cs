using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Licensing;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.Welcome;

public sealed record WelcomeShortcut(string Label, string Gesture);

// Start page shown when FireStudio opens: hero greeting, quick connection actions, saved
// connections, recent databases, keyboard shortcuts, and the decoupled licensing path.
public sealed partial class WelcomeViewModel : Shell.DocumentViewModel
{
    private readonly ILicenseService _license;

    public WelcomeViewModel(
        string coreVersion,
        RecentConnections recent,
        SavedConnections saved,
        ICommand openRecent,
        ICommand openSaved,
        ICommand connect,
        ICommand openLocalFile,
        CommandRegistry commands,
        ILicenseService license,
        TimeProvider clock)
        : base("welcome", Strings.Welcome_Title)
    {
        CoreVersion = coreVersion;
        Recent = recent;
        Saved = saved;
        OpenRecentCommand = openRecent;
        OpenSavedCommand = openSaved;
        ConnectCommand = connect;
        OpenLocalFileCommand = openLocalFile;
        _license = license;
        _license.Changed += (_, status) => ApplyLicenseStatus(status);

        saved.Added += (_, _) => OnPropertyChanged(nameof(HasSavedConnections));
        saved.Removed += (_, _) => OnPropertyChanged(nameof(HasSavedConnections));

        Greeting = FormatGreeting(clock.GetLocalNow().Hour);
        Shortcuts =
        [
            new(Strings.Welcome_ShortcutConnect, commands["file.connect"].GestureText),
            new(Strings.Welcome_ShortcutNewSql, commands["sql.new"].GestureText),
            new(Strings.Welcome_ShortcutNewQuery, commands["query.newBuilder"].GestureText),
            new(Strings.Welcome_ShortcutPreferences, commands["tools.preferences"].GestureText),
        ];
        ApplyLicenseStatus(_license.Current);
    }

    public string CoreVersion { get; }

    public string Greeting { get; }

    public RecentConnections Recent { get; }

    public SavedConnections Saved { get; }

    public bool HasSavedConnections => Saved.Items.Count > 0;

    public IReadOnlyList<WelcomeShortcut> Shortcuts { get; }

    // Takes the RecentConnection to open as parameter.
    public ICommand OpenRecentCommand { get; }

    // Takes the SavedConnection to open as parameter.
    public ICommand OpenSavedCommand { get; }

    public ICommand ConnectCommand { get; }

    public ICommand OpenLocalFileCommand { get; }

    // ---- Licensing ----

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ActivateLicenseCommand))]
    public partial string LicenseKey { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LicenseToggleLabel))]
    public partial bool IsLicenseExpanded { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ActivateLicenseCommand), nameof(RetryLicenseCommand))]
    public partial bool IsActivatingLicense { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LicenseSummary), nameof(LicenseDetail), nameof(HasLicenseDetail), nameof(CanRetryLicense), nameof(ShowUseNonCommercial))]
    [NotifyCanExecuteChangedFor(nameof(RetryLicenseCommand))]
    public partial LicenseStatus LicenseStatus { get; private set; } = new(LicenseState.NonCommercial);

    public LicenseState LicenseState => LicenseStatus.State;

    public string LicenseToggleLabel => IsLicenseExpanded ? Strings.License_HideLink : Strings.License_ActivateLink;

    public string LicenseSummary => LicenseStatus.State switch
    {
        LicenseState.NonCommercial => Strings.License_NonCommercialSummary,
        LicenseState.Valid when LicenseStatus.ExpiresOn is { } expiry => string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            Strings.License_ValidWithExpiry,
            LicenseStatus.Holder ?? string.Empty,
            expiry.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)),
        LicenseState.Valid => string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            Strings.License_ValidSummary,
            LicenseStatus.Holder ?? string.Empty),
        LicenseState.Expired => Strings.License_ExpiredSummary,
        LicenseState.Invalid => Strings.License_InvalidSummary,
        LicenseState.NetworkError => Strings.License_NetworkErrorSummary,
        LicenseState.BackendUnavailable => Strings.License_BackendUnavailableSummary,
        _ => Strings.License_NonCommercialSummary,
    };

    public string? LicenseDetail => LicenseStatus.State switch
    {
        LicenseState.Expired when LicenseStatus.Detail is null && LicenseStatus.ExpiresOn is { } expiry =>
            string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.License_ExpiredDetail,
                expiry.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)),
        LicenseState.Invalid when string.IsNullOrWhiteSpace(LicenseStatus.Detail) => Strings.License_InvalidDetail,
        LicenseState.NetworkError when string.IsNullOrWhiteSpace(LicenseStatus.Detail) => Strings.License_NetworkDetail,
        _ => LicenseStatus.Detail,
    };

    public bool HasLicenseDetail => !string.IsNullOrWhiteSpace(LicenseDetail);

    public bool CanRetryLicense =>
        !IsActivatingLicense && LicenseStatus.State is LicenseState.NetworkError or LicenseState.BackendUnavailable;

    public bool ShowUseNonCommercial => LicenseStatus.State != LicenseState.NonCommercial;

    [RelayCommand]
    private void ToggleLicensePanel() => IsLicenseExpanded = !IsLicenseExpanded;

    private bool CanActivateLicense() => !IsActivatingLicense && !string.IsNullOrWhiteSpace(LicenseKey);

    [RelayCommand(CanExecute = nameof(CanActivateLicense))]
    private async Task ActivateLicenseAsync()
    {
        IsActivatingLicense = true;
        try
        {
            var result = await _license.ActivateAsync(LicenseKey);
            ApplyLicenseStatus(result);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ApplyLicenseStatus(new LicenseStatus(LicenseState.NetworkError, Detail: ex.Message));
        }
        finally
        {
            IsActivatingLicense = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRetryLicense))]
    private Task RetryLicenseAsync() => ActivateLicenseAsync();

    [RelayCommand]
    private void UseNonCommercial() => _license.UseNonCommercial();

    private void ApplyLicenseStatus(LicenseStatus status)
    {
        LicenseStatus = status;
        OnPropertyChanged(nameof(LicenseState));
    }

    private static string FormatGreeting(int hour) => hour switch
    {
        >= 5 and < 12 => Strings.Welcome_GreetingMorning,
        >= 12 and < 18 => Strings.Welcome_GreetingAfternoon,
        _ => Strings.Welcome_GreetingEvening,
    };
}
