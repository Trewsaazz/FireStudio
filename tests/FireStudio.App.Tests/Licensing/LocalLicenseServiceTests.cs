using System.IO;
using System.Text.Json.Nodes;
using FireStudio.App.Licensing;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Support;

namespace FireStudio.App.Tests.Licensing;

// The free trial (known-bugs #7): it starts the first time FireStudio opens, lasts 14 days, and is
// remembered in license.json. Nothing validates keys until the licensing backend exists.
public sealed class LocalLicenseServiceTests : IDisposable
{
    private readonly TempSavedConnections _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void FirstStart_StartsTheTrialToday_AndRemembersIt()
    {
        var service = _temp.License(On(2026, 12, 7));

        Assert.Equal(LicenseState.Trial, service.Current.State);
        Assert.Equal(new DateOnly(2026, 12, 21), service.Current.TrialEndsOn);

        var file = JsonNode.Parse(File.ReadAllText(_temp.LicenseFile))!;
        Assert.Equal(1, file["version"]!.GetValue<int>());
        Assert.Equal("2026-12-07", file["trialStartedOn"]!.GetValue<string>());
    }

    [Fact]
    public void LaterStarts_KeepTheFirstDay()
    {
        _temp.License(On(2026, 12, 7));

        var later = _temp.License(On(2026, 12, 15));

        Assert.Equal(LicenseState.Trial, later.Current.State);
        Assert.Equal(new DateOnly(2026, 12, 21), later.Current.TrialEndsOn);
        Assert.Contains("2026-12-07", File.ReadAllText(_temp.LicenseFile));
    }

    [Theory]
    [InlineData(20, LicenseState.Trial)]       // the 14th day
    [InlineData(21, LicenseState.TrialEnded)]  // the day after
    [InlineData(31, LicenseState.TrialEnded)]
    public void Trial_LastsFourteenDays(int day, LicenseState expected)
    {
        _temp.License(On(2026, 12, 7));

        Assert.Equal(expected, _temp.License(On(2026, 12, day)).Current.State);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "version": 1, "trialStartedOn": "someday" }""")]
    [InlineData("""{ "version": 1, "trialStartedOn": 42 }""")]
    [InlineData("""{ "version": 1, "trialStartedOn": "2027-01-01" }""")]  // after today: the clock was wrong
    public void UnreadableOrFutureStart_StartsTheTrialToday(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_temp.LicenseFile)!);
        File.WriteAllText(_temp.LicenseFile, content);

        var service = _temp.License(On(2026, 12, 7));

        Assert.Equal(LicenseState.Trial, service.Current.State);
        Assert.Equal(new DateOnly(2026, 12, 21), service.Current.TrialEndsOn);
        Assert.Contains("2026-12-07", File.ReadAllText(_temp.LicenseFile));
    }

    [Fact]
    public async Task EmptyKey_IsInvalid_AndLeavesTheTrial()
    {
        var service = _temp.License(On(2026, 12, 7));
        var before = service.Current;

        var result = await service.ActivateAsync("   ", TestContext.Current.CancellationToken);

        Assert.Equal(LicenseState.Invalid, result.State);
        Assert.Equal(Strings.License_EmptyKey, result.Detail);
        Assert.Same(before, service.Current);
    }

    [Fact]
    public async Task AnyKey_IsAnsweredWithBackendUnavailable_AndLeavesTheTrial()
    {
        var service = _temp.License(On(2026, 12, 7));
        var before = service.Current;

        var result = await service.ActivateAsync("FS-TEST-1234", TestContext.Current.CancellationToken);

        Assert.Equal(LicenseState.BackendUnavailable, result.State);
        Assert.Equal(Strings.License_BackendPending, result.Detail);
        Assert.Same(before, service.Current);
    }

    internal static TimeProvider On(int year, int month, int day) => new FixedTime(new DateTimeOffset(year, month, day, 10, 0, 0, TimeSpan.Zero));

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
