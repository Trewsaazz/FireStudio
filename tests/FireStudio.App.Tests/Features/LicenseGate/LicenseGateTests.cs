using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FireStudio.App.Features.LicenseGate;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Licensing;
using FireStudio.App.Tests.Support;

namespace FireStudio.App.Tests.Features.LicenseGate;

// The window in front of a copy whose trial or license is over: it lets go the moment a trial or license
// is in force (a first-launch check-in, a renewal, a key entered), and Exit leaves.
public sealed class LicenseGateTests
{
    private static LicenseGateViewModel Gate(GateLicense license) =>
        new(license, new LicensePageViewModel(license, TimeProvider.System));

    [Theory]
    [InlineData(LicenseState.Trial, true)]
    [InlineData(LicenseState.Valid, true)]
    [InlineData(LicenseState.TrialEnded, false)]
    [InlineData(LicenseState.Expired, false)]
    [InlineData(LicenseState.Unverified, false)]
    public void UnlocksOnlyWhenTheStandingIsATrialOrALicense(LicenseState state, bool unlocks)
    {
        var license = new GateLicense(new LicenseStatus(LicenseState.Unverified));
        using var gate = Gate(license);
        var unlocked = 0;
        gate.Unlocked += (_, _) => unlocked++;

        license.Set(new LicenseStatus(state));

        Assert.Equal(unlocks ? 1 : 0, unlocked);
        Assert.Equal(state, gate.Page.Standing.State);
    }

    [Fact]
    public async Task CheckingAgain_AsksTheServer_AndUnlocksWhenItStartsTheTrial()
    {
        var license = new GateLicense(new LicenseStatus(LicenseState.Unverified))
        {
            OnRefresh = () => new LicenseStatus(LicenseState.Trial, TrialEndsOn: new DateOnly(2026, 12, 31)),
        };
        using var gate = Gate(license);
        var unlocked = 0;
        gate.Unlocked += (_, _) => unlocked++;

        await gate.CheckAgainAsync();

        Assert.Equal(1, license.RefreshCalls);
        Assert.False(gate.IsChecking);
        Assert.Equal(1, unlocked);
    }

    [Fact]
    public async Task CheckingAgain_WhenTheServerCannotBeReached_StaysLocked_AndCanBeRepeated()
    {
        var license = new GateLicense(new LicenseStatus(LicenseState.Unverified));
        using var gate = Gate(license);
        var unlocked = 0;
        gate.Unlocked += (_, _) => unlocked++;

        await gate.CheckAgainAsync();
        await gate.CheckAgainAsync();

        Assert.Equal(2, license.RefreshCalls);
        Assert.Equal(0, unlocked);
        Assert.True(gate.CheckAgainCommand.CanExecute(null));
    }

    [Fact]
    public async Task AValidKeyEnteredInThePage_Unlocks()
    {
        var license = new GateLicense(new LicenseStatus(LicenseState.TrialEnded))
        {
            OnActivate = _ => new LicenseStatus(LicenseState.Valid, Holder: "Acme"),
        };
        using var gate = Gate(license);
        var unlocked = 0;
        gate.Unlocked += (_, _) => unlocked++;

        gate.Page.LicenseKey = "EAS-AAAAA-BBBBB-CCCCC-DDDDD-EEEEE";
        await gate.Page.ActivateCommand.ExecuteAsync(null);

        Assert.Equal(1, unlocked);
    }

    [Fact]
    public void ADisposedGate_NoLongerListens()
    {
        var license = new GateLicense(new LicenseStatus(LicenseState.TrialEnded));
        var gate = Gate(license);
        var unlocked = 0;
        gate.Unlocked += (_, _) => unlocked++;

        gate.Dispose();
        license.Set(new LicenseStatus(LicenseState.Valid));

        Assert.Equal(0, unlocked);
    }

    [Fact]
    public void ThePage_SaysWhyItIsLocked() =>
        Assert.Equal(FireStudio.App.Resources.Strings.License_TrialEndedSummary,
            Gate(new GateLicense(new LicenseStatus(LicenseState.TrialEnded))).Page.Summary);

    [Fact]
    public void TheWindow_BindsWithoutErrors_AndExitAnswersFalse()
    {
        var license = new GateLicense(new LicenseStatus(LicenseState.TrialEnded));
        var (messages, result) = Sta.Run(() =>
        {
            using var errors = new BindingErrors();
            var window = new LicenseGateWindow(Gate(license)) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
            window.Loaded += (_, _) => window.Dispatcher.BeginInvoke(() =>
            {
                ((Button)window.FindName("ExitButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }, DispatcherPriority.Background);
            var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            timeout.Tick += (_, _) => { timeout.Stop(); window.Close(); };
            timeout.Start();
            var answer = window.ShowDialog();
            timeout.Stop();
            return (errors.Messages.ToList(), answer);
        });

        Assert.Empty(messages);
        Assert.False(result);
        Assert.True(license.RefreshCalls >= 1); // it asked the server when it opened
    }

    [Fact]
    public void TheWindow_ClosesByItself_WhenTheCheckInStartsTheTrial()
    {
        var license = new GateLicense(new LicenseStatus(LicenseState.Unverified))
        {
            OnRefresh = () => new LicenseStatus(LicenseState.Trial, TrialEndsOn: new DateOnly(2026, 12, 31)),
        };
        var result = Sta.Run(() =>
        {
            var window = new LicenseGateWindow(Gate(license)) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
            var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            timeout.Tick += (_, _) => { timeout.Stop(); window.Close(); };
            timeout.Start();
            var answer = window.ShowDialog();
            timeout.Stop();
            return answer;
        });

        Assert.True(result);
    }

    [Fact]
    public async Task ResolveStartupLicense_WhenFirstLaunchStartsTrial_DoesNotShowGateWindow()
    {
        var license = new GateLicense(new LicenseStatus(LicenseState.Unverified))
        {
            OnRefresh = () => new LicenseStatus(LicenseState.Trial, TrialEndsOn: new DateOnly(2026, 12, 31)),
        };
        var gateCalls = 0;

        var (allowed, refreshed) = await App.ResolveStartupLicenseAsync(
            license,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            () => { gateCalls++; return true; },
            TestContext.Current.CancellationToken);

        Assert.True(allowed);
        Assert.True(refreshed);
        Assert.Equal(1, license.RefreshCalls);
        Assert.Equal(0, gateCalls);
    }

    [Fact]
    public async Task ResolveStartupLicense_WhenTrialEnded_ShowsGateWindow()
    {
        var license = new GateLicense(new LicenseStatus(LicenseState.TrialEnded));
        var gateCalls = 0;

        var (allowed, refreshed) = await App.ResolveStartupLicenseAsync(
            license,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            () => { gateCalls++; return false; },
            TestContext.Current.CancellationToken);

        Assert.False(allowed);
        Assert.True(refreshed);
        Assert.Equal(1, license.RefreshCalls);
        Assert.Equal(1, gateCalls);
    }

    [Fact]
    public async Task ResolveStartupLicense_WhenTrialAlreadyActive_SkipsSyncRefreshAndGate()
    {
        var license = new GateLicense(new LicenseStatus(LicenseState.Trial));
        var gateCalls = 0;

        var (allowed, refreshed) = await App.ResolveStartupLicenseAsync(
            license,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            () => { gateCalls++; return true; },
            TestContext.Current.CancellationToken);

        Assert.True(allowed);
        Assert.False(refreshed);
        Assert.Equal(0, license.RefreshCalls);
        Assert.Equal(0, gateCalls);
    }

    // A license service with a standing the test can move, that enforces like the server-backed one.
    private sealed class GateLicense(LicenseStatus current) : ILicenseService
    {
        public LicenseStatus Current { get; private set; } = current;
        public bool EnforcesLicense => true;
        public int RefreshCalls { get; private set; }
        public Func<LicenseStatus?>? OnRefresh { get; set; }
        public Func<string, LicenseStatus> OnActivate { get; set; } = _ => new LicenseStatus(LicenseState.Invalid);
        public event EventHandler<LicenseStatus>? Changed;

        public void Set(LicenseStatus status)
        {
            Current = status;
            Changed?.Invoke(this, status);
        }

        public Task<LicenseStatus> ActivateAsync(string licenseKey, CancellationToken cancellationToken = default)
        {
            var result = OnActivate(licenseKey);
            if (result.State is LicenseState.Valid or LicenseState.Expired)
                Set(result);
            return Task.FromResult(result);
        }

        public Task RefreshAsync(CancellationToken cancellationToken = default)
        {
            RefreshCalls++;
            if (OnRefresh?.Invoke() is { } next)
                Set(next);
            return Task.CompletedTask;
        }
    }
}
