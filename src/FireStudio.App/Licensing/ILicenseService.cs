namespace FireStudio.App.Licensing;

// Every installation starts a 14-day free trial the first time FireStudio opens; after that it
// needs a license key. The Software Solutions server issues the trial per machine and signs it, so
// reinstalling does not restart it. With ServerUrl and PublicKey set (the release build) the app uses
// ServerLicenseService and LicenseLock locks it once the trial or the license is over; without them (a
// development build) it uses LocalLicenseService, which enforces nothing: the welcome page shows the days
// left and asks for a key.
public static class LicensePolicy
{
    // How long the free trial lasts, counted from the day FireStudio first opens (the server decides;
    // this is what the welcome page says before it has heard from it).
    public const int TrialDays = 14;

    // The licensing server, such as "https://easystems.example", and its Ed25519 public key (base64,
    // `python -m eas_server keys public`). Empty until the production server exists; the environment
    // variables FIRESTUDIO_LICENSE_URL and FIRESTUDIO_LICENSE_PUBLIC_KEY override them for testing.
    public const string ServerUrl = "https://asstsmadrid.vercel.app";
    public const string PublicKey = "rt/bDgoovw/IT9GQfetlAZJpJ/Q00kG6Wzb6oDwFCt0=";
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

    // Where the user stands (ILicenseService.Current) when there is no valid signed lease yet:
    // the first launch without a connection, or a lease that ran out while offline.
    Unverified,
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

    // Whether an ended trial or license locks the app (LicenseLock). Only the server-backed service says yes.
    bool EnforcesLicense => false;

    // Tries a key. A Valid or Expired answer becomes the standing; Invalid, NetworkError and
    // BackendUnavailable answer this attempt only.
    Task<LicenseStatus> ActivateAsync(string licenseKey, CancellationToken cancellationToken = default);

    // Checks in with the server at startup: starts the trial on the first launch, and renews or
    // revokes the stored license. A network failure keeps the standing as it was.
    Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
