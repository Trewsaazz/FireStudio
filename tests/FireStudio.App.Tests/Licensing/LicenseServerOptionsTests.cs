using FireStudio.App.Licensing;
using FireStudio.App.Resources;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Licensing;

public sealed class LicenseServerOptionsTests
{
    private static readonly string Key = Convert.ToBase64String(new byte[32]);

    private static Func<string, string?> Env(string? url, string? key) =>
        name => name == "FIRESTUDIO_LICENSE_URL" ? url : key;

    [Fact]
    public void Environment_SetsTheServerAndKey()
    {
        var options = LicenseServerOptions.Resolve(Env("https://licenses.example/", Key));

        Assert.NotNull(options);
        Assert.Equal(new Uri("https://licenses.example/"), options.BaseAddress);
        Assert.Equal(32, options.PublicKey.Length);
    }

    [Theory]
    [InlineData("not a url", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("ftp://licenses.example", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("http://licenses.example", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("https://licenses.example", "AAAA")]
    [InlineData("https://licenses.example", "not base64!")]
    public void BadSettings_MeanTheLocalTrial(string? url, string? key) =>
        Assert.Null(LicenseServerOptions.Resolve(Env(url, key)));

    [Theory]
    [InlineData("http://localhost:8080", true)]
    [InlineData("http://127.0.0.1:8080", true)]
    [InlineData("http://licenses.example", false)]
    [InlineData("http://192.168.1.5", false)]
    public void Http_IsAllowedOnlyForLocalhost(string url, bool allowed)
    {
        var options = LicenseServerOptions.Resolve(Env(url, Key));
        Assert.Equal(allowed, options is not null);
    }

    [Fact]
    public void CreateLicenseService_WhenMachineGuidMissing_LocksAsUnverified()
    {
        var service = App.CreateLicenseService(
            TimeProvider.System,
            _ => null,
            () => throw new InvalidOperationException("MachineGuid missing"),
            _ => new FakeLicenseApi(),
            NullLoggerFactory.Instance);

        Assert.True(service.EnforcesLicense);
        Assert.Equal(LicenseState.Unverified, service.Current.State);
        Assert.Equal(Strings.License_MachineIdMissing, service.Current.Detail);
        Assert.True(LicenseLock.IsLocked(service));
    }

    // The release build carries its server and key, so nothing set means that server, and one setting
    // alone (a test pointing at another server) only replaces its own half.
    [Fact]
    public void NothingSet_UsesTheBuiltInServerAndKey()
    {
        var options = LicenseServerOptions.Resolve(Env(null, null));

        Assert.NotNull(options);
        Assert.Equal(new Uri(LicensePolicy.ServerUrl.TrimEnd('/') + "/"), options.BaseAddress);
        Assert.Equal(Convert.FromBase64String(LicensePolicy.PublicKey), options.PublicKey);
    }

    [Fact]
    public void OneSettingAlone_ReplacesOnlyItsHalf()
    {
        var options = LicenseServerOptions.Resolve(Env("https://licenses.example", null));

        Assert.NotNull(options);
        Assert.Equal(new Uri("https://licenses.example/"), options.BaseAddress);
        Assert.Equal(Convert.FromBase64String(LicensePolicy.PublicKey), options.PublicKey);
    }

    [Fact]
    public void MachineId_IsAStableHash_NotTheRawGuid()
    {
        var id = MachineIdentity.Hash("0F1E2D3C-4B5A-6978-8796-A5B4C3D2E1F0");

        Assert.Equal(64, id.Length);
        Assert.Matches("^[0-9a-f]+$", id);
        Assert.Equal(id, MachineIdentity.Hash(" 0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0 "));
        Assert.NotEqual(id, MachineIdentity.Hash("00000000-0000-0000-0000-000000000000"));
        Assert.DoesNotContain("0f1e2d3c", id);
    }
}
