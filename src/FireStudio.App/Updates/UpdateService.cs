using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FireStudio.App.Licensing;
using FireStudio.App.Resources;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Updates;

// The newest release as the update site describes it (latest.json).
public sealed record UpdateManifest(string Version, Uri InstallerUrl, string Sha256, string? Notes);

// Looks for a newer FireStudio release and downloads its installer.
//
// The site publishes latest.json next to the installer with an Ed25519 "signed" token:
// { "signed": "<base64url(payload)>.<base64url(sig)>", "notes": "What changed" }
// where payload is { "version": "0.8.1-beta", "url": "FireStudio-Setup-0.8.1-beta.exe", "sha256": "<64 hex digits>" }.
// "url" may be relative to latest.json. Both files must be on https and on the same host, the signature
// must verify under the embedded update public key, and the download must match "sha256".
public sealed partial class UpdateService
{
    public static readonly Uri DefaultManifestUrl = new("https://www.easystems.pro/latest.json");

    // Base64-encoded 32-byte Ed25519 public key used only for update manifests (separate from the
    // license key). Left empty until the release keypair is generated; an empty key fails closed.
    public const string UpdatePublicKey = "";

    private readonly HttpClient _http;
    private readonly Uri _manifestUrl;
    private readonly string _downloadFolder;
    private readonly ILogger<UpdateService> _logger;
    private readonly byte[]? _publicKey;

    public UpdateService(
        HttpClient http,
        Uri manifestUrl,
        string currentVersion,
        string downloadFolder,
        ILogger<UpdateService> logger,
        byte[]? publicKey = null)
    {
        _http = http;
        _manifestUrl = manifestUrl;
        CurrentVersion = currentVersion;
        _downloadFolder = downloadFolder;
        _logger = logger;
        _publicKey = publicKey ?? TryDecodePublicKey(UpdatePublicKey);
    }

    public string CurrentVersion { get; }

    public static string DefaultDownloadFolder => Path.Combine(Path.GetTempPath(), "FireStudio-update");

    // The manifest when it describes a newer version than this one; null when up to date, when the site
    // cannot be reached or when the manifest is not usable (an update check must never get in the way).
    public async Task<UpdateManifest?> CheckAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var text = await _http.GetStringAsync(_manifestUrl, cancellationToken);
            var manifest = Parse(text, _manifestUrl, _publicKey);
            if (manifest is null)
            {
                _logger.LogWarning("Rejected update manifest from {ManifestUrl}: missing or invalid signature", _manifestUrl);
                return null;
            }
            if (!IsNewer(manifest.Version, CurrentVersion))
            {
                _logger.LogInformation("FireStudio {Version} is up to date (latest is {Latest})", CurrentVersion, manifest.Version);
                return null;
            }

            _logger.LogInformation("FireStudio {Latest} is available (this is {Version})", manifest.Version, CurrentVersion);
            return manifest;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or FormatException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            _logger.LogInformation(ex, "Could not check {ManifestUrl} for updates", _manifestUrl);
            return null;
        }
    }

    // Downloads the installer and checks its SHA-256; returns the path of the verified file.
    public async Task<string> DownloadAsync(UpdateManifest manifest, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_downloadFolder);
        var path = Path.Combine(_downloadFolder, $"FireStudio-Setup-{UnsafeFileCharacters().Replace(manifest.Version, "_")}.exe");
        var partial = path + ".part";

        _logger.LogInformation("Downloading {Url}", manifest.InstallerUrl);
        using (var response = await _http.GetAsync(manifest.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var target = File.Create(partial);
            await source.CopyToAsync(target, cancellationToken);
        }

        string hash;
        await using (var downloaded = File.OpenRead(partial))
            hash = Convert.ToHexString(await SHA256.HashDataAsync(downloaded, cancellationToken));

        if (!hash.Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(partial);
            throw new InvalidDataException(Strings.Update_HashMismatch);
        }

        File.Move(partial, path, overwrite: true);
        return path;
    }

    internal static UpdateManifest? Parse(string json, Uri manifestUrl, byte[]? publicKey)
    {
        if (publicKey is not { Length: 32 })
            return null;

        using var document = JsonDocument.Parse(json.TrimStart('﻿'));
        var root = document.RootElement;
        if (!root.TryGetProperty("signed", out var signedElement)
            || signedElement.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(signedElement.GetString()))
            return null;

        if (Ed25519Token.Verify(signedElement.GetString(), publicKey) is not { } payload)
            return null;

        var version = Required(payload, "version");
        var sha256 = Required(payload, "sha256");
        if (!Sha256Pattern().IsMatch(sha256))
            throw new FormatException("The manifest's sha256 is not 64 hex digits.");

        var installer = new Uri(manifestUrl, Required(payload, "url"));
        if (installer.Scheme != Uri.UriSchemeHttps || manifestUrl.Scheme != Uri.UriSchemeHttps)
            throw new FormatException("Updates are only taken over https.");
        if (!string.Equals(installer.Host, manifestUrl.Host, StringComparison.OrdinalIgnoreCase))
            throw new FormatException("The installer must be on the same host as the manifest.");

        var notes = payload["notes"] is JsonValue payloadNotes && payloadNotes.TryGetValue<string>(out var payloadNotesText)
            ? payloadNotesText
            : root.TryGetProperty("notes", out var notesElement) && notesElement.ValueKind == JsonValueKind.String
                ? notesElement.GetString()
                : null;
        return new UpdateManifest(version, installer, sha256, string.IsNullOrWhiteSpace(notes) ? null : notes.Trim());
    }

    private static string Required(JsonObject payload, string name) =>
        payload[name] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
            ? text.Trim()
            : throw new FormatException($"The manifest has no \"{name}\".");

    private static byte[]? TryDecodePublicKey(string base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
            return null;
        try
        {
            var bytes = Convert.FromBase64String(base64.Trim());
            return bytes.Length == 32 ? bytes : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // Semantic versions: 1.0.0 is newer than 1.0.0-beta, which is newer than 1.0.0-alpha; "+build" is ignored.
    internal static bool IsNewer(string candidate, string current)
    {
        if (!TryParse(candidate, out var next) || !TryParse(current, out var installed))
            return false;

        var core = next.Core.CompareTo(installed.Core);
        if (core != 0)
            return core > 0;
        if (next.Pre.Length == 0)
            return installed.Pre.Length > 0;
        if (installed.Pre.Length == 0)
            return false;

        for (var i = 0; i < Math.Min(next.Pre.Length, installed.Pre.Length); i++)
        {
            var a = next.Pre[i];
            var b = installed.Pre[i];
            var aNumber = long.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out var aValue);
            var bNumber = long.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out var bValue);
            var order = aNumber && bNumber ? aValue.CompareTo(bValue)
                : aNumber ? -1
                : bNumber ? 1
                : string.CompareOrdinal(a, b);
            if (order != 0)
                return order > 0;
        }

        return next.Pre.Length > installed.Pre.Length;
    }

    private static bool TryParse(string text, out (Version Core, string[] Pre) version)
    {
        version = default;
        var withoutBuild = text.Split('+')[0].Trim().TrimStart('v', 'V');
        var parts = withoutBuild.Split('-', 2);
        if (!Version.TryParse(parts[0], out var core) || core.Major < 0 || core.Minor < 0)
            return false;

        version = (new Version(core.Major, core.Minor, Math.Max(core.Build, 0)), parts.Length == 2 ? parts[1].Split('.') : []);
        return true;
    }

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256Pattern();

    [GeneratedRegex("[^A-Za-z0-9.-]")]
    private static partial Regex UnsafeFileCharacters();
}
