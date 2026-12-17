using System.Buffers.Text;
using System.Text;
using System.Text.Json.Nodes;
using FireStudio.App.Licensing;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace FireStudio.App.Tests.Licensing;

// Signs leases the way the server does (server/eas_server/signing.py), so the service can be driven
// through every standing without the network. One test checks a lease made by the real Python code.
internal sealed class TestSigner(byte seed = 7)
{
    private readonly Ed25519PrivateKeyParameters _private = new(Enumerable.Repeat(seed, 32).ToArray(), 0);

    public byte[] PublicKey => _private.GeneratePublicKey().GetEncoded();

    public string Lease(string tier, string machineId, DateTimeOffset licenseExpiresAt, DateTimeOffset leaseExpiresAt, string? holder = "Ana Test")
    {
        var payload = new JsonObject
        {
            ["v"] = 1,
            ["tier"] = tier,
            ["machineId"] = machineId,
            ["licenseExpiresAt"] = licenseExpiresAt.ToString("o"),
            ["leaseExpiresAt"] = leaseExpiresAt.ToString("o"),
        };
        if (tier != "trial")
        {
            payload["holder"] = holder;
            payload["organization"] = "ACME";
            payload["seats"] = 2;
        }
        var body = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(payload.ToJsonString()));
        var signer = new Ed25519Signer();
        signer.Init(true, _private);
        var bytes = Encoding.ASCII.GetBytes(body);
        signer.BlockUpdate(bytes, 0, bytes.Length);
        return body + "." + Base64Url.EncodeToString(signer.GenerateSignature());
    }
}

internal sealed class MovableClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}

// Answers with what the test sets; the default is "no connection".
internal sealed class FakeLicenseApi : ILicenseApi
{
    public Func<TrialAnswer> OnTrial { get; set; } = () => throw Offline;

    public Func<string, ActivationAnswer> OnActivate { get; set; } = _ => throw Offline;

    public int TrialCalls { get; private set; }

    public int ActivateCalls { get; private set; }

    public static LicenseApiException Offline => new(LicenseState.NetworkError, "offline");

    public Task<TrialAnswer> StartTrialAsync(string machineId, string appVersion, CancellationToken cancellationToken)
    {
        TrialCalls++;
        return Task.FromResult(OnTrial());
    }

    public Task<ActivationAnswer> ActivateAsync(string key, string machineId, string appVersion, CancellationToken cancellationToken)
    {
        ActivateCalls++;
        return Task.FromResult(OnActivate(key));
    }
}

// A license service with a fixed standing; a Valid or Expired answer to an activation becomes the standing.
internal sealed class FakeLicense(LicenseStatus current) : ILicenseService
{
    public LicenseStatus Current { get; private set; } = current;

    public Func<string, LicenseStatus> OnActivate { get; set; } = _ => new LicenseStatus(LicenseState.BackendUnavailable);

    public string? LastKey { get; private set; }

    public event EventHandler<LicenseStatus>? Changed { add { } remove { } }

    public Task<LicenseStatus> ActivateAsync(string licenseKey, CancellationToken cancellationToken = default)
    {
        LastKey = licenseKey;
        var result = OnActivate(licenseKey);
        if (result.State is LicenseState.Valid or LicenseState.Expired)
            Current = result;
        return Task.FromResult(result);
    }
}

// A PreferencesViewModel whose License page shows a trial.
internal static class PreferencesFactory
{
    public static FireStudio.App.Features.Preferences.PreferencesViewModel Create(FireStudio.App.Features.Preferences.SettingsStore store) =>
        new(store, new FireStudio.App.Features.Preferences.LicensePageViewModel(
            new FakeLicense(new LicenseStatus(LicenseState.Trial)), TimeProvider.System));
}
