using FireStudio.App.Connections;
using FireStudio.App.Features.Welcome;
using FireStudio.App.Licensing;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Support;

namespace FireStudio.App.Tests.Features.Welcome;

public sealed class WelcomeViewModelTests : IDisposable
{
    private readonly TempSavedConnections _temp = new();

    public void Dispose() => _temp.Dispose();

    private WelcomeViewModel Create(ILicenseService? license = null, TimeProvider? clock = null) =>
        WelcomeFixtures.Create(_temp, license, clock);

    [Fact]
    public void Shortcuts_ShowTheGesturesRegisteredForTheirCommands()
    {
        var vm = Create();

        Assert.Equal(
            [
                (Strings.Welcome_ShortcutConnect, "Ctrl+Shift+O"),
                (Strings.Welcome_ShortcutNewSql, "Ctrl+N"),
                (Strings.Welcome_ShortcutNewQuery, "Ctrl+Shift+N"),
                (Strings.Welcome_ShortcutPreferences, "Ctrl+,"),
            ],
            vm.Shortcuts.Select(shortcut => (shortcut.Label, shortcut.Gesture)));
    }

    [Fact]
    public void SavedConnections_Removed_UpdatesHasSavedConnections()
    {
        var saved = new SavedConnection { Name = "Employee", IsLocal = true, Database = "C:/data/employee.fdb" };
        _temp.Saved.Add(saved);
        var vm = Create();
        Assert.True(vm.HasSavedConnections);
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        _temp.Saved.Remove(saved);

        Assert.False(vm.HasSavedConnections);
        Assert.Contains(nameof(WelcomeViewModel.HasSavedConnections), raised);
    }

    [Theory]
    [InlineData(8, "Good morning.")]
    [InlineData(14, "Good afternoon.")]
    [InlineData(20, "Good evening.")]
    [InlineData(2, "Good evening.")]
    public void Greeting_ReflectsTimeOfDay(int hour, string expected)
    {
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 7, hour, 0, 0, TimeSpan.Zero));

        var vm = Create(clock: clock);

        Assert.Equal(expected, vm.Greeting);
    }

    [Fact]
    public void SavedConnections_UpdatesHasSavedConnections()
    {
        var vm = Create();
        Assert.False(vm.HasSavedConnections);

        _temp.Saved.Add(new SavedConnection { Name = "Employee", IsLocal = true, Database = "C:/data/employee.fdb" });

        Assert.True(vm.HasSavedConnections);
    }

    [Fact]
    public void Licensing_DefaultsToNonCommercial_WithoutBlocking()
    {
        var vm = Create();

        Assert.Equal(LicenseState.NonCommercial, vm.LicenseState);
        Assert.Equal(Strings.License_NonCommercialSummary, vm.LicenseSummary);
        Assert.False(vm.ShowUseNonCommercial);
        Assert.False(vm.CanRetryLicense);
        Assert.False(vm.ActivateLicenseCommand.CanExecute(null));

        vm.LicenseKey = "   ";
        Assert.False(vm.ActivateLicenseCommand.CanExecute(null));

        vm.LicenseKey = "FS-KEY";
        Assert.True(vm.ActivateLicenseCommand.CanExecute(null));
    }

    [Fact]
    public void ToggleLicensePanel_SwitchesExpandedStateAndLinkLabel()
    {
        var vm = Create();
        Assert.False(vm.IsLicenseExpanded);
        Assert.Equal(Strings.License_ActivateLink, vm.LicenseToggleLabel);

        vm.ToggleLicensePanelCommand.Execute(null);
        Assert.True(vm.IsLicenseExpanded);
        Assert.Equal(Strings.License_HideLink, vm.LicenseToggleLabel);
    }

    [Fact]
    public async Task LocalLicenseService_EmptyKey_ReturnsInvalidStatus()
    {
        var service = new LocalLicenseService();

        var result = await service.ActivateAsync("   ", TestContext.Current.CancellationToken);

        Assert.Equal(LicenseState.Invalid, result.State);
        Assert.Equal(Strings.License_EmptyKey, result.Detail);
    }

    [Fact]
    public async Task LocalLicenseService_ReportsBackendPending_WhenActivatingKey()
    {
        var vm = Create();
        vm.LicenseKey = "FS-TEST-1234";

        await vm.ActivateLicenseCommand.ExecuteAsync(null);

        Assert.Equal(LicenseState.BackendUnavailable, vm.LicenseState);
        Assert.Equal(Strings.License_BackendPending, vm.LicenseDetail);
        Assert.True(vm.CanRetryLicense);
        Assert.True(vm.ShowUseNonCommercial);

        vm.UseNonCommercialCommand.Execute(null);
        Assert.Equal(LicenseState.NonCommercial, vm.LicenseState);
    }

    [Fact]
    public async Task ActivateLicense_HandlesLoadingValidExpiredInvalidAndNetworkErrorStates()
    {
        var fake = new FakeLicenseService();
        var vm = Create(fake);
        vm.LicenseKey = "FS-ACME-0001";

        // Loading state while activation is in flight
        var gate = new TaskCompletionSource<LicenseStatus>();
        fake.NextActivation = gate.Task;
        var activating = vm.ActivateLicenseCommand.ExecuteAsync(null);
        Assert.True(vm.IsActivatingLicense);
        Assert.False(vm.ActivateLicenseCommand.CanExecute(null));

        gate.SetResult(new LicenseStatus(LicenseState.Valid, Holder: "Acme Corp", ExpiresOn: new DateOnly(2027, 12, 31)));
        await activating;

        Assert.False(vm.IsActivatingLicense);
        Assert.Equal(LicenseState.Valid, vm.LicenseState);
        Assert.Contains("Acme Corp", vm.LicenseSummary);
        Assert.Contains("2027-12-31", vm.LicenseSummary);

        // Expired
        fake.NextActivation = Task.FromResult(new LicenseStatus(LicenseState.Expired, Holder: "Acme Corp", ExpiresOn: new DateOnly(2025, 1, 1)));
        await vm.ActivateLicenseCommand.ExecuteAsync(null);
        Assert.Equal(LicenseState.Expired, vm.LicenseState);
        Assert.Contains("2025-01-01", vm.LicenseDetail);

        // Invalid
        fake.NextActivation = Task.FromResult(new LicenseStatus(LicenseState.Invalid));
        await vm.ActivateLicenseCommand.ExecuteAsync(null);
        Assert.Equal(LicenseState.Invalid, vm.LicenseState);
        Assert.Equal(Strings.License_InvalidDetail, vm.LicenseDetail);

        // Network error + retry
        fake.NextActivation = Task.FromException<LicenseStatus>(new InvalidOperationException("Timed out"));
        await vm.ActivateLicenseCommand.ExecuteAsync(null);
        Assert.Equal(LicenseState.NetworkError, vm.LicenseState);
        Assert.Equal("Timed out", vm.LicenseDetail);
        Assert.True(vm.CanRetryLicense);

        fake.NextActivation = Task.FromResult(new LicenseStatus(LicenseState.Valid, Holder: "Acme Corp"));
        await vm.RetryLicenseCommand.ExecuteAsync(null);
        Assert.Equal(LicenseState.Valid, vm.LicenseState);
        Assert.False(vm.CanRetryLicense);
    }

    private sealed class FakeLicenseService : ILicenseService
    {
        public LicenseStatus Current { get; private set; } = new(LicenseState.NonCommercial);
        public Task<LicenseStatus>? NextActivation { get; set; }
        public event EventHandler<LicenseStatus>? Changed;

        public async Task<LicenseStatus> ActivateAsync(string licenseKey, CancellationToken cancellationToken = default)
        {
            var result = await (NextActivation ?? Task.FromResult(new LicenseStatus(LicenseState.NonCommercial)));
            Current = result;
            Changed?.Invoke(this, result);
            return result;
        }

        public void UseNonCommercial()
        {
            Current = new LicenseStatus(LicenseState.NonCommercial);
            Changed?.Invoke(this, Current);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
