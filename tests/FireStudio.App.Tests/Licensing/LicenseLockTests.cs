using FireStudio.App.Licensing;
using FireStudio.App.Tests.Support;

namespace FireStudio.App.Tests.Licensing;

// What locks the app: an ended trial, an expired license, or no verified standing at all. A trial or a
// license in force, or a service that does not enforce (a development build), never does.
public sealed class LicenseLockTests : IDisposable
{
    private readonly TempSavedConnections _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData(LicenseState.Trial, false)]
    [InlineData(LicenseState.Valid, false)]
    [InlineData(LicenseState.TrialEnded, true)]
    [InlineData(LicenseState.Expired, true)]
    [InlineData(LicenseState.Unverified, true)]
    public void IsLocked_ByState(LicenseState state, bool locked) =>
        Assert.Equal(locked, LicenseLock.IsLocked(state));

    [Fact]
    public void OnlyTheServerBackedServiceEnforces()
    {
        Assert.False(((ILicenseService)_temp.License(LocalLicenseServiceTests.On(2026, 12, 7))).EnforcesLicense);
        Assert.True(new LockedServerLicense().EnforcesLicense);
    }

    [Fact]
    public void ALocalServiceWithAnEndedTrial_IsNotLocked()
    {
        var local = _temp.License(LocalLicenseServiceTests.On(2026, 12, 7));
        // Thirty days later: the local trial is over, but this service never blocks.
        var later = _temp.License(LocalLicenseServiceTests.On(2027, 1, 20));

        Assert.Equal(LicenseState.TrialEnded, later.Current.State);
        Assert.False(LicenseLock.IsLocked(later));
        Assert.False(LicenseLock.IsLocked(local));
    }

    [Fact]
    public void AnEnforcingServiceWithAnEndedTrial_IsLocked() =>
        Assert.True(LicenseLock.IsLocked(new LockedServerLicense()));

    private sealed class LockedServerLicense : ILicenseService
    {
        public LicenseStatus Current => new(LicenseState.TrialEnded);
        public bool EnforcesLicense => true;
        public event EventHandler<LicenseStatus>? Changed { add { } remove { } }
        public Task<LicenseStatus> ActivateAsync(string licenseKey, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }
}
