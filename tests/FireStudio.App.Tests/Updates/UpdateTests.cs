using System.Buffers.Text;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Support;
using FireStudio.App.Updates;
using Microsoft.Extensions.Logging.Abstractions;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace FireStudio.App.Tests.Updates;

// The update check reads latest.json from the update site; a newer version is downloaded and verified
// before the installer runs. A site that is down or wrong must never get in the way of starting FireStudio.
public sealed class UpdateTests : IDisposable
{
    private static readonly Uri ManifestUrl = new("https://updates.example/latest.json");
    private static readonly byte[] Installer = Encoding.ASCII.GetBytes("pretend installer");
    private static readonly Ed25519PrivateKeyParameters SigningKey = new(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray(), 0);
    private static readonly byte[] PublicKey = SigningKey.GeneratePublicKey().GetEncoded();
    private static readonly Ed25519PrivateKeyParameters OtherKey = new(Enumerable.Range(41, 32).Select(i => (byte)i).ToArray(), 0);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "FireStudio-update-tests-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, (HttpStatusCode Status, byte[] Body)> _site = [];

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData("0.8.1-beta", "0.8.0-beta", true)]
    [InlineData("0.9.0-beta", "0.8.5-beta", true)]
    [InlineData("0.8.0", "0.8.0-beta", true)]
    [InlineData("1.0.0", "0.9.9", true)]
    [InlineData("0.8.0-beta.2", "0.8.0-beta.1", true)]
    [InlineData("0.8.0-beta.10", "0.8.0-beta.9", true)]
    [InlineData("0.8.0-rc", "0.8.0-beta", true)]
    [InlineData("0.8.0-beta", "0.8.0-beta", false)]
    [InlineData("0.8.0-beta", "0.8.0", false)]
    [InlineData("0.7.9", "0.8.0-beta", false)]
    [InlineData("0.8.0-beta+abc", "0.8.0-beta+def", false)]
    [InlineData("0.8", "0.8.0", false)]
    [InlineData("not a version", "0.8.0-beta", false)]
    public void IsNewer_FollowsSemanticVersioning(string candidate, string current, bool expected) =>
        Assert.Equal(expected, UpdateService.IsNewer(candidate, current));

    [Fact]
    public async Task Check_ANewerVersion_ReturnsItsManifest()
    {
        Publish("0.8.1-beta", Installer, notes: "Fixes the grid.");

        var manifest = await Service("0.8.0-beta+1a2b3c").CheckAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(manifest);
        Assert.Equal("0.8.1-beta", manifest.Version);
        Assert.Equal(new Uri("https://updates.example/FireStudio-Setup-0.8.1-beta.exe"), manifest.InstallerUrl);
        Assert.Equal("Fixes the grid.", manifest.Notes);
    }

    [Fact]
    public async Task Check_AManifestWithAByteOrderMark_IsRead()
    {
        Publish("0.8.1-beta", Installer);
        _site["/latest.json"] = (HttpStatusCode.OK, [.. Encoding.UTF8.GetPreamble(), .. _site["/latest.json"].Body]);

        Assert.NotNull(await Service("0.8.0-beta").CheckAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Check_TheSameVersion_ReturnsNothing()
    {
        Publish("0.8.0-beta", Installer);

        Assert.Null(await Service("0.8.0-beta").CheckAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"version\":\"0.9.0\",\"url\":\"x.exe\",\"sha256\":\"abc\"}")]
    [InlineData("{\"version\":\"0.9.0\",\"url\":\"http://updates.example/x.exe\",\"sha256\":\"0000000000000000000000000000000000000000000000000000000000000000\"}")]
    [InlineData("{\"version\":\"0.9.0\",\"url\":\"https://evil.example/x.exe\",\"sha256\":\"0000000000000000000000000000000000000000000000000000000000000000\"}")]
    public async Task Check_AnUnusableManifest_ReturnsNothing(string manifest)
    {
        _site["/latest.json"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes(manifest));

        Assert.Null(await Service("0.8.0-beta").CheckAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("{\"version\":\"0.9.0\",\"url\":\"x.exe\",\"sha256\":\"abc\"}")]
    [InlineData("{\"version\":\"0.9.0\",\"url\":\"http://updates.example/x.exe\",\"sha256\":\"0000000000000000000000000000000000000000000000000000000000000000\"}")]
    [InlineData("{\"version\":\"0.9.0\",\"url\":\"https://evil.example/x.exe\",\"sha256\":\"0000000000000000000000000000000000000000000000000000000000000000\"}")]
    public async Task Check_ASignedManifestWithBadFields_ReturnsNothing(string payload)
    {
        _site["/latest.json"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes($$"""{ "signed": "{{Sign(payload, SigningKey)}}" }"""));

        Assert.Null(await Service("0.8.0-beta").CheckAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Check_TamperedPayload_ReturnsNothing()
    {
        var token = Sign("""{"version":"0.9.0","url":"FireStudio-Setup-0.9.0.exe","sha256":"0000000000000000000000000000000000000000000000000000000000000000"}""", SigningKey);
        var signature = token.Split('.')[1];
        var tamperedPayload = Base64Url.EncodeToString(Encoding.UTF8.GetBytes("""{"version":"9.9.9","url":"evil.exe","sha256":"0000000000000000000000000000000000000000000000000000000000000000"}"""));
        _site["/latest.json"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes($$"""{ "signed": "{{tamperedPayload}}.{{signature}}" }"""));

        Assert.Null(await Service("0.8.0-beta").CheckAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Check_MissingSignedField_ReturnsNothing()
    {
        var hash = Convert.ToHexString(SHA256.HashData(Installer)).ToLowerInvariant();
        _site["/latest.json"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes($$"""{ "version": "0.9.0", "url": "FireStudio-Setup-0.9.0.exe", "sha256": "{{hash}}" }"""));

        Assert.Null(await Service("0.8.0-beta").CheckAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Check_SignedByWrongKey_ReturnsNothing()
    {
        var hash = Convert.ToHexString(SHA256.HashData(Installer)).ToLowerInvariant();
        var payload = $$"""{"version":"0.9.0","url":"FireStudio-Setup-0.9.0.exe","sha256":"{{hash}}"}""";
        _site["/latest.json"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes($$"""{ "signed": "{{Sign(payload, OtherKey)}}" }"""));

        Assert.Null(await Service("0.8.0-beta").CheckAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void InstalledKey_VerifiesSignedUpdatesAndFailsClosedIfMissingOrInvalid()
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "FireStudio.update.pub");
        Assert.Null(UpdateService.ReadUpdateKey(_folder));
        File.WriteAllBytes(path, [1, 2]);
        Assert.Null(UpdateService.ReadUpdateKey(_folder));
        File.WriteAllBytes(path, PublicKey);
        Publish("1.2.1", Installer);
        var json = Encoding.UTF8.GetString(_site["/latest.json"].Body);
        Assert.NotNull(UpdateService.Parse(json, ManifestUrl, UpdateService.ReadUpdateKey(_folder)));
    }

    [Fact]
    public void Parse_EmptyPublicKey_ReturnsNull()
    {
        var hash = Convert.ToHexString(SHA256.HashData(Installer)).ToLowerInvariant();
        var payload = $$"""{"version":"0.9.0","url":"FireStudio-Setup-0.9.0.exe","sha256":"{{hash}}"}""";
        var json = $$"""{ "signed": "{{Sign(payload, SigningKey)}}" }""";

        Assert.Null(UpdateService.Parse(json, ManifestUrl, []));
        Assert.Null(UpdateService.Parse(json, ManifestUrl, null));
    }

    [Fact]
    public async Task Check_WhenTheSiteIsDown_ReturnsNothing()
    {
        _site["/latest.json"] = (HttpStatusCode.ServiceUnavailable, []);

        Assert.Null(await Service("0.8.0-beta").CheckAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Download_AMatchingInstaller_IsSavedAndReturned()
    {
        Publish("0.8.1-beta", Installer);
        var service = Service("0.8.0-beta");

        var path = await service.DownloadAsync((await service.CheckAsync(TestContext.Current.CancellationToken))!, TestContext.Current.CancellationToken);

        Assert.Equal(Installer, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(path + ".part"));
    }

    [Fact]
    public async Task Download_AnInstallerThatDoesNotMatchItsChecksum_IsDeletedAndRejected()
    {
        Publish("0.8.1-beta", Installer);
        _site["/FireStudio-Setup-0.8.1-beta.exe"] = (HttpStatusCode.OK, Encoding.ASCII.GetBytes("tampered"));
        var service = Service("0.8.0-beta");
        var manifest = (await service.CheckAsync(TestContext.Current.CancellationToken))!;

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(manifest, TestContext.Current.CancellationToken));

        Assert.Equal(Strings.Update_HashMismatch, error.Message);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task Coordinator_Declined_DownloadsNothing()
    {
        Publish("0.8.1-beta", Installer);
        var (coordinator, dialogs, installer) = Coordinator("0.8.0-beta");

        await coordinator.RunAsync(TestContext.Current.CancellationToken);

        Assert.Single(dialogs.Chosen);
        Assert.Contains("0.8.1-beta", dialogs.Chosen[0].Message);
        Assert.Empty(installer.Launched);
        Assert.False(Directory.Exists(_folder));
    }

    [Fact]
    public async Task Coordinator_Accepted_RunsTheVerifiedInstaller()
    {
        Publish("0.8.1-beta", Installer);
        var (coordinator, dialogs, installer) = Coordinator("0.8.0-beta");
        dialogs.ChooseAnswers.Enqueue(Strings.Update_Install);

        await coordinator.RunAsync(TestContext.Current.CancellationToken);

        var path = Assert.Single(installer.Launched);
        Assert.Equal(Installer, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Coordinator_UpToDate_AsksNothing()
    {
        Publish("0.8.0-beta", Installer);
        var (coordinator, dialogs, installer) = Coordinator("0.8.0-beta");

        await coordinator.RunAsync(TestContext.Current.CancellationToken);

        Assert.Empty(dialogs.Chosen);
        Assert.Empty(installer.Launched);
    }

    [Fact]
    public async Task Coordinator_ABadDownload_TellsTheUser_AndRunsNothing()
    {
        Publish("0.8.1-beta", Installer);
        _site["/FireStudio-Setup-0.8.1-beta.exe"] = (HttpStatusCode.OK, Encoding.ASCII.GetBytes("tampered"));
        var (coordinator, dialogs, installer) = Coordinator("0.8.0-beta");
        dialogs.ChooseAnswers.Enqueue(Strings.Update_Install);

        await coordinator.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, dialogs.Chosen.Count);
        Assert.Contains(Strings.Update_HashMismatch, dialogs.Chosen[1].Message);
        Assert.Empty(installer.Launched);
    }

    [Fact]
    public async Task Coordinator_WhenTheInstallerDoesNotStart_TellsTheUser()
    {
        Publish("0.8.1-beta", Installer);
        var (coordinator, dialogs, installer) = Coordinator("0.8.0-beta");
        installer.Starts = false;
        dialogs.ChooseAnswers.Enqueue(Strings.Update_Install);

        await coordinator.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, dialogs.Chosen.Count);
        Assert.Contains(Strings.Update_NotStarted, dialogs.Chosen[1].Message);
    }

    private void Publish(string version, byte[] installer, string? notes = null)
    {
        var name = $"FireStudio-Setup-{version}.exe";
        var hash = Convert.ToHexString(SHA256.HashData(installer)).ToLowerInvariant();
        var payload = System.Text.Json.JsonSerializer.Serialize(new { version, url = name, sha256 = hash, notes });
        var signed = Sign(payload, SigningKey);
        var manifest = $$"""{ "signed": "{{signed}}", "notes": "Untrusted website text" }""";
        _site["/latest.json"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes(manifest));
        _site["/" + name] = (HttpStatusCode.OK, installer);
    }

    private static string Sign(string payloadJson, Ed25519PrivateKeyParameters key)
    {
        var payload = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(payloadJson));
        var signer = new Ed25519Signer();
        signer.Init(true, key);
        var bytes = Encoding.ASCII.GetBytes(payload);
        signer.BlockUpdate(bytes, 0, bytes.Length);
        return payload + "." + Base64Url.EncodeToString(signer.GenerateSignature());
    }

    private UpdateService Service(string currentVersion) =>
        new(new HttpClient(new FakeSite(_site)), ManifestUrl, currentVersion, _folder, NullLogger<UpdateService>.Instance, PublicKey);

    private (UpdateCoordinator Coordinator, FakeDialogService Dialogs, FakeInstaller Installer) Coordinator(string currentVersion)
    {
        var dialogs = new FakeDialogService();
        var installer = new FakeInstaller();
        return (new UpdateCoordinator(Service(currentVersion), dialogs, installer, NullLogger<UpdateCoordinator>.Instance), dialogs, installer);
    }

    private sealed class FakeInstaller : IUpdateInstaller
    {
        public bool Starts { get; set; } = true;

        public List<string> Launched { get; } = [];

        public bool Launch(string installerPath)
        {
            if (Starts)
                Launched.Add(installerPath);
            return Starts;
        }
    }

    private sealed class FakeSite(Dictionary<string, (HttpStatusCode Status, byte[] Body)> files) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (status, body) = files.TryGetValue(request.RequestUri!.AbsolutePath, out var file) ? file : (HttpStatusCode.NotFound, []);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body) });
        }
    }
}
