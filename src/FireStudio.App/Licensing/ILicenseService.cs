namespace FireStudio.App.Licensing;

// Every installation starts a 14-day free trial the first time FireStudio opens; after that it
// needs a license key. Until the licensing backend exists nothing is enforced: the welcome page
// shows how many days are left, or that the trial has ended, and asks for a key (roadmap, Release).
public static class LicensePolicy
{
    // How long the free trial lasts, counted from the day FireStudio first opens.
    public const int TrialDays = 14;
}

public enum LicenseState
{
    // Where the user stands (ILicenseService.Current).
    Trial,
    TrialEnded,
    Valid,
    Expired,

    // Answers to an activation attempt that leave the standing as it was.
    Invalid,
    NetworkError,
    BackendUnavailable,
}

public sealed record LicenseStatus(
    LicenseState State,
    string? Holder = null,
    DateOnly? ExpiresOn = null,
    string? Detail = null,
    // The first day the trial no longer covers (Trial and TrialEnded).
    DateOnly? TrialEndsOn = null);

// The boundary between the UI and the licensing backend, so the welcome page does not depend on
// its transport, storage or verification.
public interface ILicenseService
{
    // The standing: Trial or TrialEnded (with TrialEndsOn), Valid or Expired.
    LicenseStatus Current { get; }

    // Raised when Current changes.
    event EventHandler<LicenseStatus>? Changed;

    // Tries a key. A Valid or Expired answer becomes the standing; Invalid, NetworkError and
    // BackendUnavailable answer this attempt only.
    Task<LicenseStatus> ActivateAsync(string licenseKey, CancellationToken cancellationToken = default);
}
