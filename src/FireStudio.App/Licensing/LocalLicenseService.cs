using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Licensing;

// The license service until the Software Solutions licensing backend exists. It keeps the day the
// trial started in %APPDATA%\FireStudio\license.json:
// { "version": 1, "trialStartedOn": "2026-12-07" }
// The first start writes it. It validates no keys and holds no secrets: any key is answered with
// BackendUnavailable, and the trial's end is shown but not enforced.
public sealed class LocalLicenseService : ILicenseService
{
    private const int FormatVersion = 1;
    private const string TrialStartedOnName = "trialStartedOn";
    private const string DateFormat = "yyyy-MM-dd";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _filePath;
    private readonly ILogger<LocalLicenseService> _logger;

    public LocalLicenseService(string filePath, TimeProvider clock, ILogger<LocalLicenseService> logger)
    {
        _filePath = filePath;
        _logger = logger;

        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var started = LoadTrialStart();
        if (started is null || started > today)
        {
            // First start, a damaged file, or a start in the future (the clock was wrong then).
            started = today;
            SaveTrialStart(today);
        }

        var ends = started.Value.AddDays(LicensePolicy.TrialDays);
        Current = new LicenseStatus(today < ends ? LicenseState.Trial : LicenseState.TrialEnded, TrialEndsOn: ends);
    }

    public static string DefaultPath => Path.Combine(AppDataFolder.Path, "license.json");

    public LicenseStatus Current { get; }

    // The standing only changes through the backend; nothing here raises it.
    public event EventHandler<LicenseStatus>? Changed { add { } remove { } }

    public Task<LicenseStatus> ActivateAsync(string licenseKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(licenseKey.Trim().Length == 0
            ? new LicenseStatus(LicenseState.Invalid, Detail: Strings.License_EmptyKey)
            : new LicenseStatus(LicenseState.BackendUnavailable, Detail: Strings.License_BackendPending));
    }

    private DateOnly? LoadTrialStart()
    {
        if (!File.Exists(_filePath))
            return null;

        try
        {
            var root = JsonNode.Parse(File.ReadAllText(_filePath)) as JsonObject;
            var text = root?[TrialStartedOnName]?.GetValue<string>();
            if (DateOnly.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var started))
                return started;
            _logger.LogWarning("{File}: cannot read {Setting} ({Value}); starting the trial today", _filePath, TrialStartedOnName, text);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "{File} is damaged; starting the trial today", _filePath);
        }
        return null;
    }

    private void SaveTrialStart(DateOnly started)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var root = new JsonObject
            {
                ["version"] = FormatVersion,
                [TrialStartedOnName] = started.ToString(DateFormat, CultureInfo.InvariantCulture),
            };
            var temporary = _filePath + ".tmp";
            File.WriteAllText(temporary, root.ToJsonString(JsonOptions));
            File.Move(temporary, _filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The trial still shows for this session; the next start tries again.
            _logger.LogWarning(ex, "Could not save the trial start to {File}", _filePath);
        }
    }
}
