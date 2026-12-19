using System.Globalization;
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
// connections, recent databases, keyboard shortcuts, and the license: the trial's days left and a
// key to activate.
public sealed partial class WelcomeViewModel : Shell.DocumentViewModel
{
    private readonly ILicenseService _license;
    private readonly TimeProvider _clock;

    public WelcomeViewModel(
        string appVersion,
        RecentConnections recent,
        SavedConnections saved,
        ICommand openRecent,
        ICommand openSaved,
        ICommand connect,
        ICommand openLocalFile,
        CommandRegistry commands,
        ILicenseService license,
        TimeProvider clock,
        ICommand? setupWizard = null)
        : base("welcome", Strings.Welcome_Title)
    {
        AppVersion = appVersion;
        Recent = recent;
        Saved = saved;
        OpenRecentCommand = openRecent;
        OpenSavedCommand = openSaved;
        ConnectCommand = connect;
        OpenLocalFileCommand = openLocalFile;
        SetupWizardCommand = setupWizard;
        _license = license;
        _clock = clock;
        LicenseStatus = license.Current;
        license.Changed += (_, status) => LicenseStatus = status;

        saved.Added += (_, _) => OnPropertyChanged(nameof(HasSavedConnections));
        saved.Removed += (_, _) => OnPropertyChanged(nameof(HasSavedConnections));

        Greeting = FormatGreeting(clock.GetLocalNow().Hour);
        Shortcuts = BuildShortcuts(commands);
        commands.GesturesChanged += (_, _) => Shortcuts = BuildShortcuts(commands);
    }

    private static IReadOnlyList<WelcomeShortcut> BuildShortcuts(CommandRegistry commands) =>
    [
        new(Strings.Welcome_ShortcutConnect, commands["file.connect"].GestureText),
        new(Strings.Welcome_ShortcutNewSql, commands["sql.new"].GestureText),
        new(Strings.Welcome_ShortcutNewQuery, commands["query.newBuilder"].GestureText),
        new(Strings.Welcome_ShortcutPreferences, commands["tools.preferences"].GestureText),
    ];

    public string AppVersion { get; }

    public override Shell.DocumentIcon Icon => Shell.DocumentIcon.Welcome;

    public string Greeting { get; }

    public RecentConnections Recent { get; }

    public SavedConnections Saved { get; }

    public bool HasSavedConnections => Saved.Items.Count > 0;

    [ObservableProperty]
    public partial IReadOnlyList<WelcomeShortcut> Shortcuts { get; private set; }

    // Takes the RecentConnection to open as parameter.
    public ICommand OpenRecentCommand { get; }

    // Takes the SavedConnection to open as parameter.
    public ICommand OpenSavedCommand { get; }

    public ICommand ConnectCommand { get; }

    public ICommand OpenLocalFileCommand { get; }

    public ICommand? SetupWizardCommand { get; }

    public bool HasSetupWizardCommand => SetupWizardCommand is not null;

    // ---- Licensing ----
    // Until a key is active the page always shows the key panel, with how long the trial has left or
    // that it has ended. Nothing is enforced until the licensing backend exists.

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ActivateLicenseCommand))]
    public partial string LicenseKey { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ActivateLicenseCommand), nameof(RetryLicenseCommand))]
    [NotifyPropertyChangedFor(nameof(CanRetryLicense))]
    public partial bool IsActivatingLicense { get; set; }

    // Where the user stands: Trial, TrialEnded, Valid or Expired.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LicenseState), nameof(LicenseSummary), nameof(IsLicensed), nameof(IsTrialOver), nameof(TrialReminder))]
    public partial LicenseStatus LicenseStatus { get; private set; } = new(LicenseState.Trial);

    // The answer to the last activation attempt, shown under the key until the next one.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActivationState), nameof(LicenseDetail), nameof(HasLicenseDetail), nameof(CanRetryLicense))]
    [NotifyCanExecuteChangedFor(nameof(RetryLicenseCommand))]
    public partial LicenseStatus? ActivationResult { get; private set; }

    public LicenseState LicenseState => IsTrialOver ? LicenseState.TrialEnded : LicenseStatus.State;

    public LicenseState? ActivationState => ActivationResult?.State;

    public bool IsLicensed => LicenseStatus.State == LicenseState.Valid;

    // Days the trial still covers, today included (0 once it has ended).
    public int TrialDaysLeft => LicenseStatus.TrialEndsOn is { } ends ? Math.Max(0, ends.DayNumber - Today.DayNumber) : 0;

    public bool IsTrialOver => LicenseStatus.State == LicenseState.TrialEnded
        || (LicenseStatus.State == LicenseState.Trial && TrialDaysLeft == 0);

    public string LicenseSummary => LicenseState switch
    {
        LicenseState.Trial when TrialDaysLeft == 1 => Strings.License_TrialLastDaySummary,
        LicenseState.Trial => Format(Strings.License_TrialSummary, TrialDaysLeft),
        LicenseState.TrialEnded => Strings.License_TrialEndedSummary,
        LicenseState.Unverified => Strings.License_UnverifiedSummary,
        LicenseState.Valid when LicenseStatus.ExpiresOn is { } expiry =>
            Format(Strings.License_ValidWithExpiry, LicenseStatus.Holder ?? string.Empty, expiry.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        LicenseState.Valid => Format(Strings.License_ValidSummary, LicenseStatus.Holder ?? string.Empty),
        _ => Strings.License_ExpiredSummary,
    };

    // The line in the key panel that says how the trial stands.
    public string TrialReminder => LicenseState switch
    {
        LicenseState.Trial when TrialDaysLeft == 1 => Strings.License_TrialLastDayReminder,
        LicenseState.Trial when LicenseStatus.TrialEndsOn is { } ends =>
            Format(Strings.License_TrialReminder, LongDate(ends.AddDays(-1)), TrialDaysLeft),
        LicenseState.TrialEnded when LicenseStatus.TrialEndsOn is { } ends =>
            Format(Strings.License_TrialEndedReminder, LongDate(ends.AddDays(-1))),
        LicenseState.Expired when LicenseStatus.ExpiresOn is { } expiry =>
            Format(Strings.License_ExpiredDetail, LongDate(expiry)),
        LicenseState.Unverified => Strings.License_UnverifiedReminder,
        _ => Format(Strings.License_Info, LicensePolicy.TrialDays),
    };

    public string? LicenseDetail => ActivationResult switch
    {
        null => null,
        { State: LicenseState.Invalid, Detail: var detail } when string.IsNullOrWhiteSpace(detail) => Strings.License_InvalidDetail,
        { State: LicenseState.NetworkError, Detail: var detail } when string.IsNullOrWhiteSpace(detail) => Strings.License_NetworkDetail,
        { State: LicenseState.Valid, Detail: var detail } when string.IsNullOrWhiteSpace(detail) =>
            Format(Strings.License_ValidSummary, ActivationResult.Holder ?? string.Empty),
        { State: LicenseState.Expired, Detail: var detail, ExpiresOn: { } expiry } when string.IsNullOrWhiteSpace(detail) =>
            Format(Strings.License_ExpiredDetail, LongDate(expiry)),
        { Detail: var detail } => detail,
    };

    public bool HasLicenseDetail => !string.IsNullOrWhiteSpace(LicenseDetail);

    public bool CanRetryLicense =>
        !IsActivatingLicense && ActivationState is LicenseState.NetworkError or LicenseState.BackendUnavailable;

    private DateOnly Today => DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);

    private bool CanActivateLicense() => !IsActivatingLicense && !string.IsNullOrWhiteSpace(LicenseKey);

    [RelayCommand(CanExecute = nameof(CanActivateLicense))]
    private async Task ActivateLicenseAsync()
    {
        IsActivatingLicense = true;
        try
        {
            ActivationResult = await _license.ActivateAsync(LicenseKey);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ActivationResult = new LicenseStatus(LicenseState.NetworkError, Detail: ex.Message);
        }
        finally
        {
            IsActivatingLicense = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRetryLicense))]
    private Task RetryLicenseAsync() => ActivateLicenseAsync();

    private static string Format(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    private static string LongDate(DateOnly date) => date.ToString("D", CultureInfo.CurrentCulture);

    private static string FormatGreeting(int hour) => hour switch
    {
        >= 5 and < 12 => Strings.Welcome_GreetingMorning,
        >= 12 and < 18 => Strings.Welcome_GreetingAfternoon,
        _ => Strings.Welcome_GreetingEvening,
    };
}
