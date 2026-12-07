using System.Globalization;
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
        var clock = new SettableTime(new DateTimeOffset(2026, 12, 7, hour, 0, 0, TimeSpan.Zero));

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

    // ---- Licensing: a 14-day trial for everyone, then a key (known-bugs #7) ----

    [Fact]
    public void Licensing_ShowsTheTrialsDaysLeft_AndAsksForAKey()
    {
        var vm = Create(clock: On(2026, 12, 7));

        Assert.Equal(LicenseState.Trial, vm.LicenseState);
        Assert.False(vm.IsLicensed);
        Assert.False(vm.IsTrialOver);
        Assert.Equal(14, vm.TrialDaysLeft);
        Assert.Equal("Free trial · 14 days left", vm.LicenseSummary);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.License_TrialReminder, LongDate(2026, 12, 20), 14), vm.TrialReminder);
        Assert.False(vm.HasLicenseDetail);
        Assert.False(vm.CanRetryLicense);

        Assert.False(vm.ActivateLicenseCommand.CanExecute(null));
        vm.LicenseKey = "   ";
        Assert.False(vm.ActivateLicenseCommand.CanExecute(null));
        vm.LicenseKey = "FS-KEY";
        Assert.True(vm.ActivateLicenseCommand.CanExecute(null));
    }

    [Fact]
    public void Licensing_OnTheTrialsLastDay_SaysSo()
    {
        _temp.License(On(2026, 12, 7));

        var vm = Create(clock: On(2026, 12, 20));

        Assert.Equal(1, vm.TrialDaysLeft);
        Assert.Equal(Strings.License_TrialLastDaySummary, vm.LicenseSummary);
        Assert.Equal(Strings.License_TrialLastDayReminder, vm.TrialReminder);
    }

    [Fact]
    public void Licensing_AfterTheTrial_SaysItEnded_WithoutBlocking()
    {
        _temp.License(On(2026, 12, 7));

        var vm = Create(clock: On(2026, 12, 21));

        Assert.Equal(LicenseState.TrialEnded, vm.LicenseState);
        Assert.True(vm.IsTrialOver);
        Assert.Equal(0, vm.TrialDaysLeft);
        Assert.Equal(Strings.License_TrialEndedSummary, vm.LicenseSummary);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.License_TrialEndedReminder, LongDate(2026, 12, 20)), vm.TrialReminder);
        Assert.False(vm.IsLicensed);
        vm.LicenseKey = "FS-KEY";
        Assert.True(vm.ActivateLicenseCommand.CanExecute(null));
    }

    [Fact]
    public void Licensing_TrialEndsWhileThePageIsOpen()
    {
        var clock = new SettableTime(At(2026, 12, 20));
        _temp.License(On(2026, 12, 7));
        var vm = Create(clock: clock);
        Assert.Equal(LicenseState.Trial, vm.LicenseState);

        clock.Now = At(2026, 12, 21);

        Assert.Equal(LicenseState.TrialEnded, vm.LicenseState);
        Assert.Equal(Strings.License_TrialEndedSummary, vm.LicenseSummary);
    }

    [Fact]
    public async Task ActivatingAKey_ReportsTheBackendIsPending_AndKeepsTheTrial()
    {
        var vm = Create(clock: On(2026, 12, 7));
        vm.LicenseKey = "FS-TEST-1234";

        await vm.ActivateLicenseCommand.ExecuteAsync(null);

        Assert.Equal(LicenseState.BackendUnavailable, vm.ActivationState);
        Assert.Equal(Strings.License_BackendPending, vm.LicenseDetail);
        Assert.True(vm.CanRetryLicense);
        Assert.Equal(LicenseState.Trial, vm.LicenseState);
        Assert.Equal("Free trial · 14 days left", vm.LicenseSummary);
    }

    [Fact]
    public async Task ActivateLicense_HandlesLoadingInvalidNetworkErrorValidAndExpired()
    {
        var fake = new FakeLicenseService(new LicenseStatus(LicenseState.Trial, TrialEndsOn: new DateOnly(2026, 12, 21)));
        var vm = Create(fake, On(2026, 12, 7));
        vm.LicenseKey = "FS-ACME-0001";

        // Invalid: answered under the key; the trial stays.
        fake.NextActivation = Task.FromResult(new LicenseStatus(LicenseState.Invalid));
        await vm.ActivateLicenseCommand.ExecuteAsync(null);
        Assert.Equal(LicenseState.Invalid, vm.ActivationState);
        Assert.Equal(Strings.License_InvalidDetail, vm.LicenseDetail);
        Assert.Equal(LicenseState.Trial, vm.LicenseState);
        Assert.False(vm.CanRetryLicense);

        // Network error, then a retry that is still in flight.
        fake.NextActivation = Task.FromException<LicenseStatus>(new InvalidOperationException("Timed out"));
        await vm.ActivateLicenseCommand.ExecuteAsync(null);
        Assert.Equal(LicenseState.NetworkError, vm.ActivationState);
        Assert.Equal("Timed out", vm.LicenseDetail);
        Assert.True(vm.CanRetryLicense);

        var gate = new TaskCompletionSource<LicenseStatus>();
        fake.NextActivation = gate.Task;
        var retrying = vm.RetryLicenseCommand.ExecuteAsync(null);
        Assert.True(vm.IsActivatingLicense);
        Assert.False(vm.ActivateLicenseCommand.CanExecute(null));
        Assert.False(vm.CanRetryLicense);

        // Valid: the standing changes, and the key panel is no longer needed.
        gate.SetResult(new LicenseStatus(LicenseState.Valid, Holder: "Acme Corp", ExpiresOn: new DateOnly(2027, 12, 31)));
        await retrying;
        Assert.False(vm.IsActivatingLicense);
        Assert.True(vm.IsLicensed);
        Assert.Equal(LicenseState.Valid, vm.LicenseState);
        Assert.Contains("Acme Corp", vm.LicenseSummary);
        Assert.Contains("2027-12-31", vm.LicenseSummary);
        Assert.Contains("Acme Corp", vm.LicenseDetail);
        Assert.False(vm.CanRetryLicense);

        // Expired: the standing says so, with the date.
        fake.NextActivation = Task.FromResult(new LicenseStatus(LicenseState.Expired, Holder: "Acme Corp", ExpiresOn: new DateOnly(2025, 1, 1)));
        await vm.ActivateLicenseCommand.ExecuteAsync(null);
        Assert.False(vm.IsLicensed);
        Assert.Equal(LicenseState.Expired, vm.LicenseState);
        Assert.Equal(Strings.License_ExpiredSummary, vm.LicenseSummary);
        Assert.Contains(LongDate(2025, 1, 1), vm.TrialReminder);
    }

    private static TimeProvider On(int year, int month, int day) => new SettableTime(At(year, month, day));

    private static DateTimeOffset At(int year, int month, int day) => new(year, month, day, 10, 0, 0, TimeSpan.Zero);

    private static string LongDate(int year, int month, int day) => new DateOnly(year, month, day).ToString("D", CultureInfo.CurrentCulture);

    // Answers activations with NextActivation; a Valid or Expired answer becomes the standing.
    private sealed class FakeLicenseService(LicenseStatus current) : ILicenseService
    {
        public LicenseStatus Current { get; private set; } = current;

        public Task<LicenseStatus>? NextActivation { get; set; }

        public event EventHandler<LicenseStatus>? Changed;

        public async Task<LicenseStatus> ActivateAsync(string licenseKey, CancellationToken cancellationToken = default)
        {
            var result = await (NextActivation ?? Task.FromResult(new LicenseStatus(LicenseState.BackendUnavailable)));
            if (result.State is LicenseState.Valid or LicenseState.Expired)
            {
                Current = result;
                Changed?.Invoke(this, result);
            }
            return result;
        }
    }

    private sealed class SettableTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
