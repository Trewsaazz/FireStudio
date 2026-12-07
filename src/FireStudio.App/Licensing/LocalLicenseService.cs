using FireStudio.App.Resources;

namespace FireStudio.App.Licensing;

// Default local implementation until the Software Solutions licensing backend is built.
// Preserves free non-commercial use without imposing activation, and reports backend
// unavailability honestly when a commercial key activation is attempted.
public sealed class LocalLicenseService : ILicenseService
{
    public LicenseStatus Current { get; private set; } = new(LicenseState.NonCommercial);

    public event EventHandler<LicenseStatus>? Changed;

    public Task<LicenseStatus> ActivateAsync(string licenseKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var trimmed = licenseKey.Trim();
        var next = trimmed.Length == 0
            ? new LicenseStatus(LicenseState.Invalid, Detail: Strings.License_EmptyKey)
            : new LicenseStatus(LicenseState.BackendUnavailable, Detail: Strings.License_BackendPending);

        Update(next);
        return Task.FromResult(next);
    }

    public void UseNonCommercial() => Update(new LicenseStatus(LicenseState.NonCommercial));

    private void Update(LicenseStatus status)
    {
        Current = status;
        Changed?.Invoke(this, status);
    }
}
