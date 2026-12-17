using FireStudio.App.Features.Preferences;
using FireStudio.App.Licensing;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Licensing;

namespace FireStudio.App.Tests.Features.Preferences;

// Preferences › License: the standing, and entering a key before the trial ends.
public sealed class LicensePageViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    private static LicensePageViewModel Page(FakeLicense license) => new(license, new MovableClock(Now));

    private static LicenseStatus Trial(int daysLeft) => new(LicenseState.Trial, TrialEndsOn: DateOnly.FromDateTime(Now.UtcDateTime).AddDays(daysLeft));

    private static LicenseStatus Valid => new(LicenseState.Valid, "Ana Test", new DateOnly(2027, 12, 17));

    [Fact]
    public void Summary_SaysHowManyTrialDaysAreLeft()
    {
        Assert.Equal(string.Format(Strings.License_TrialSummary, 5), Page(new FakeLicense(Trial(5))).Summary);
        Assert.Equal(Strings.License_TrialLastDaySummary, Page(new FakeLicense(Trial(1))).Summary);
        Assert.Equal(Strings.License_TrialEndedSummary, Page(new FakeLicense(Trial(0))).Summary);
    }

    [Fact]
    public void Summary_NamesTheHolder_OfAValidLicense() =>
        Assert.Equal(string.Format(Strings.License_ValidWithExpiry, "Ana Test", "2027-12-17"), Page(new FakeLicense(Valid)).Summary);

    [Fact]
    public void Summary_AsksForAConnection_WhenUnverified() =>
        Assert.Equal(Strings.License_UnverifiedSummary, Page(new FakeLicense(new LicenseStatus(LicenseState.Unverified))).Summary);

    [Fact]
    public void Activate_NeedsAKey()
    {
        var page = Page(new FakeLicense(Trial(5)));
        Assert.False(page.ActivateCommand.CanExecute(null));

        page.LicenseKey = "   ";
        Assert.False(page.ActivateCommand.CanExecute(null));

        page.LicenseKey = "EAS-AAAAA-AAAAA-AAAAA-AAAAA-AAAAA";
        Assert.True(page.ActivateCommand.CanExecute(null));
    }

    [Fact]
    public async Task Activate_ValidKey_BecomesTheStanding_AndClearsTheBox()
    {
        var license = new FakeLicense(Trial(5)) { OnActivate = _ => Valid };
        var page = Page(license);
        page.LicenseKey = "EAS-AAAAA-AAAAA-AAAAA-AAAAA-AAAAA";

        await page.ActivateCommand.ExecuteAsync(null);

        Assert.Equal("EAS-AAAAA-AAAAA-AAAAA-AAAAA-AAAAA", license.LastKey);
        Assert.Equal(LicenseState.Valid, page.Standing.State);
        Assert.Contains("Ana Test", page.Summary);
        Assert.Equal(string.Format(Strings.License_ValidSummary, "Ana Test"), page.Detail);
        Assert.Equal(string.Empty, page.LicenseKey);
    }

    [Fact]
    public async Task Activate_UnknownKey_ExplainsAndKeepsTheKeyAndTheTrial()
    {
        var license = new FakeLicense(Trial(5)) { OnActivate = _ => new LicenseStatus(LicenseState.Invalid) };
        var page = Page(license);
        page.LicenseKey = "EAS-WRONG";

        await page.ActivateCommand.ExecuteAsync(null);

        Assert.Equal(Strings.License_InvalidDetail, page.Detail);
        Assert.Equal("EAS-WRONG", page.LicenseKey);
        Assert.Equal(LicenseState.Trial, page.Standing.State);
    }

    [Fact]
    public async Task Activate_ShowsTheServersOwnExplanation()
    {
        var license = new FakeLicense(Trial(5)) { OnActivate = _ => new LicenseStatus(LicenseState.Invalid, Detail: Strings.License_SeatLimitDetail) };
        var page = Page(license);
        page.LicenseKey = "EAS-AAAAA";

        await page.ActivateCommand.ExecuteAsync(null);

        Assert.Equal(Strings.License_SeatLimitDetail, page.Detail);
    }

    [Fact]
    public async Task Activate_WithoutAConnection_SaysSo()
    {
        var license = new FakeLicense(Trial(5)) { OnActivate = _ => new LicenseStatus(LicenseState.NetworkError) };
        var page = Page(license);
        page.LicenseKey = "EAS-AAAAA";

        await page.ActivateCommand.ExecuteAsync(null);

        Assert.Equal(Strings.License_NetworkDetail, page.Detail);
    }
}
