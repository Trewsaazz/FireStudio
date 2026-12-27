namespace FireStudio.App.Licensing;

// Where the licensing server is and which key its leases are signed with. Null until both are set
// (LicensePolicy, or the FIRESTUDIO_LICENSE_* environment variables), so a build without them keeps
// using LocalLicenseService.
public sealed record LicenseServerOptions(Uri BaseAddress, byte[] PublicKey)
{
    public static LicenseServerOptions? Resolve(Func<string, string?> environment)
    {
        var url = Pick(environment("FIRESTUDIO_LICENSE_URL"), LicensePolicy.ServerUrl);
        var key = Pick(environment("FIRESTUDIO_LICENSE_PUBLIC_KEY"), LicensePolicy.PublicKey);
        if (url is null || key is null || !Uri.TryCreate(url.TrimEnd('/') + "/", UriKind.Absolute, out var address))
            return null;
        if (address.Scheme != "https" && !(address.Scheme == "http" && address.IsLoopback))
            return null;

        try
        {
            var bytes = Convert.FromBase64String(key);
            return bytes.Length == 32 ? new LicenseServerOptions(address, bytes) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string? Pick(string? fromEnvironment, string builtIn) =>
        !string.IsNullOrWhiteSpace(fromEnvironment) ? fromEnvironment.Trim()
        : !string.IsNullOrWhiteSpace(builtIn) ? builtIn.Trim()
        : null;
}
