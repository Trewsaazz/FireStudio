using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FireStudio.App.Licensing;

// What the server signed for this machine: a license ("commercial" / "noncommercial") or the trial ("trial").
public sealed record LicenseLease(
    string Tier,
    string? Holder,
    string? Organization,
    string MachineId,
    DateTimeOffset LicenseExpiresAt,
    DateTimeOffset LeaseExpiresAt)
{
    public bool IsTrial => Tier == "trial";
}

// Lease token: "<payload>.<signature>", both unpadded base64url; the signature is Ed25519 over the
// ASCII bytes of <payload>, which is UTF-8 JSON (server/README.md in the website repo, section 8).
public static class LeaseVerifier
{
    // Null when the token is not signed by the server's key, is damaged, or was issued to another machine.
    // The caller compares the dates with its clock.
    public static LicenseLease? Verify(string? token, byte[] publicKey, string machineId)
    {
        if (Ed25519Token.Verify(token, publicKey) is not { } payload)
            return null;

        try
        {
            if (payload["tier"]?.GetValue<string>() is not { Length: > 0 } tier
                || payload["machineId"]?.GetValue<string>() != machineId)
                return null;

            return new LicenseLease(
                tier,
                payload["holder"]?.GetValue<string>(),
                payload["organization"]?.GetValue<string>(),
                machineId,
                Date(payload["licenseExpiresAt"]),
                Date(payload["leaseExpiresAt"]));
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static DateTimeOffset Date(JsonNode? node) =>
        DateTimeOffset.Parse(node!.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
}
