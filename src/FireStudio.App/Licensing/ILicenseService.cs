namespace FireStudio.App.Licensing;

// Licensing state shown in the Welcome experience. FireStudio is free for non-commercial use
// under PolyForm Noncommercial 1.0.0; commercial activation will connect to Software Solutions'
// licensing backend once available.
public enum LicenseState
{
    NonCommercial,
    Valid,
    Invalid,
    Expired,
    NetworkError,
    BackendUnavailable,
}

public sealed record LicenseStatus(
    LicenseState State,
    string? Holder = null,
    DateOnly? ExpiresOn = null,
    string? Detail = null);

// UI-independent licensing boundary so the Welcome page remains decoupled from future backend
// transport, storage, and verification details.
public interface ILicenseService
{
    LicenseStatus Current { get; }

    event EventHandler<LicenseStatus>? Changed;

    Task<LicenseStatus> ActivateAsync(string licenseKey, CancellationToken cancellationToken = default);

    void UseNonCommercial();
}
