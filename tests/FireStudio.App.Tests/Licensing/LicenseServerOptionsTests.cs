using FireStudio.App.Licensing;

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
    [InlineData(null, null)]
    [InlineData("https://licenses.example", null)]
    [InlineData(null, "AAAA")]
    [InlineData("not a url", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("ftp://licenses.example", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("https://licenses.example", "AAAA")]
    [InlineData("https://licenses.example", "not base64!")]
    public void MissingOrBadSettings_MeanTheLocalTrial(string? url, string? key) =>
        Assert.Null(LicenseServerOptions.Resolve(Env(url, key)));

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
