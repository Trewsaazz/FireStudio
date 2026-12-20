using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Theming;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Features.Preferences;

// The user's settings, kept in %APPDATA%\FireStudio\settings.json:
// { "version": 1, "theme": "Merlot", "editorFontSize": 13, ... }
// Read once at startup; every change is saved at once (atomically) and announced. A value that
// cannot be read (a theme this version does not know, say) falls back to its default alone.
public sealed class SettingsStore
{
    private const int FormatVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly ILogger<SettingsStore> _logger;

    public SettingsStore(string filePath, ILogger<SettingsStore> logger)
    {
        FilePath = filePath;
        _logger = logger;
        Current = Load();
    }

    public static string DefaultPath => Path.Combine(AppDataFolder.Path, "settings.json");

    public static bool ReadSingleInstanceMode(string filePath)
    {
        if (!File.Exists(filePath))
            return true;

        try
        {
            if (JsonNode.Parse(File.ReadAllText(filePath)) is JsonObject root
                && root["singleInstanceMode"] is { } node)
            {
                return node.Deserialize<bool>(JsonOptions);
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            // Fall back to default single-instance behavior.
        }
        return true;
    }

    public string FilePath { get; }

    public AppSettings Current { get; private set; }

    public event EventHandler<AppSettingsChangedEventArgs>? Changed;

    // Changes the settings, saves them and announces the change (nothing happens if nothing changed).
    public void Update(Func<AppSettings, AppSettings> change)
    {
        var previous = Current;
        var current = change(previous).Normalized();
        if (current == previous)
            return;

        Current = current;
        Save(current);
        Changed?.Invoke(this, new AppSettingsChangedEventArgs(previous, current));
    }

    private AppSettings Load()
    {
        if (!File.Exists(FilePath))
            return new AppSettings();

        JsonObject root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(FilePath)) as JsonObject ?? throw new JsonException("Expected a JSON object.");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            var backup = FilePath + ".bad";
            _logger.LogWarning(ex, "{File} is damaged; moved it to {Backup}", FilePath, backup);
            try
            {
                File.Move(FilePath, backup, overwrite: true);
            }
            catch (Exception moveError) when (moveError is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(moveError, "Could not move {File} aside", FilePath);
            }
            return new AppSettings();
        }

        var defaults = new AppSettings();
        return new AppSettings
        {
            Theme = Read(root, "theme", defaults.Theme),
            CustomTheme = Read(root, "customTheme", defaults.CustomTheme),
            UseCustomTheme = Read(root, "useCustomTheme", defaults.UseCustomTheme),
            FollowWindowsTheme = Read(root, "followWindowsTheme", defaults.FollowWindowsTheme),
            Language = Read(root, "language", defaults.Language),
            Density = Read(root, "density", defaults.Density),
            MotionLevel = Read(root, "motionLevel", defaults.MotionLevel),
            ZebraRows = Read(root, "zebraRows", defaults.ZebraRows),
            ShowValueInspector = Read(root, "showValueInspector", defaults.ShowValueInspector),
            FoldMenu = Read(root, "foldMenu", defaults.FoldMenu),
            StartupBehavior = ReadStartupBehavior(root, defaults.StartupBehavior),
            AutoReconnectConnectionIds = Read(root, "autoReconnectConnectionIds", defaults.AutoReconnectConnectionIds),
            HasSeenWelcomeWindow = Read(root, "hasSeenWelcomeWindow", defaults.HasSeenWelcomeWindow),
            CheckForUpdatesAtStartup = Read(root, "checkForUpdatesAtStartup", defaults.CheckForUpdatesAtStartup),
            ShowToastNotifications = Read(root, "showToastNotifications", defaults.ShowToastNotifications),
            SingleInstanceMode = Read(root, "singleInstanceMode", defaults.SingleInstanceMode),
            LongRunNotifySeconds = Read(root, "longRunNotifySeconds", defaults.LongRunNotifySeconds),
            GridDateFormat = Read(root, "gridDateFormat", defaults.GridDateFormat),
            GridUseThousandsSeparator = Read(root, "gridUseThousandsSeparator", defaults.GridUseThousandsSeparator),
            TablePageSize = Read(root, "tablePageSize", defaults.TablePageSize),
            RememberColumnLayout = Read(root, "rememberColumnLayout", defaults.RememberColumnLayout),
            InterfaceFont = Read(root, "interfaceFont", defaults.InterfaceFont),
            CodeFont = Read(root, "codeFont", defaults.CodeFont),
            CodeLigatures = Read(root, "codeLigatures", defaults.CodeLigatures),
            EditorFontSize = Read(root, "editorFontSize", defaults.EditorFontSize),
            CheckSqlAsYouType = Read(root, "checkSqlAsYouType", defaults.CheckSqlAsYouType),
            SuggestCompletions = Read(root, "suggestCompletions", defaults.SuggestCompletions),
            EditorShowLineNumbers = Read(root, "editorShowLineNumbers", defaults.EditorShowLineNumbers),
            EditorWordWrap = Read(root, "editorWordWrap", defaults.EditorWordWrap),
            EditorShowWhitespace = Read(root, "editorShowWhitespace", defaults.EditorShowWhitespace),
            EditorAutoCloseBrackets = Read(root, "editorAutoCloseBrackets", defaults.EditorAutoCloseBrackets),
            EditorLiveKeywordCasing = Read(root, "editorLiveKeywordCasing", defaults.EditorLiveKeywordCasing),
            EditorCodeFolding = Read(root, "editorCodeFolding", defaults.EditorCodeFolding),
            EditorTabSize = Read(root, "editorTabSize", defaults.EditorTabSize),
            EditorInsertSpaces = Read(root, "editorInsertSpaces", defaults.EditorInsertSpaces),
            DefaultAutoCommit = Read(root, "defaultAutoCommit", defaults.DefaultAutoCommit),
            DefaultTransactionIsolation = Read(root, "defaultTransactionIsolation", defaults.DefaultTransactionIsolation),
            AutoSnapshotObjectHistory = Read(root, "autoSnapshotObjectHistory", defaults.AutoSnapshotObjectHistory),
            ObjectHistoryMaxVersions = Read(root, "objectHistoryMaxVersions", defaults.ObjectHistoryMaxVersions),
            WarnUnsafeDml = Read(root, "warnUnsafeDml", defaults.WarnUnsafeDml),
            KeywordCase = Read(root, "keywordCase", defaults.KeywordCase),
            KeymapPreset = Read(root, "keymapPreset", defaults.KeymapPreset),
            KeymapOverrides = Read(root, "keymapOverrides", defaults.KeymapOverrides),
            ScriptMode = Read(root, "scriptMode", defaults.ScriptMode),
            ScriptOnError = Read(root, "scriptOnError", defaults.ScriptOnError),
            ScriptIgnoreHarmlessErrors = Read(root, "scriptIgnoreHarmlessErrors", defaults.ScriptIgnoreHarmlessErrors),
            ScriptAtEnd = Read(root, "scriptAtEnd", defaults.ScriptAtEnd),
            ScriptCommitEvery = Read(root, "scriptCommitEvery", defaults.ScriptCommitEvery),
            ScriptIsolation = Read(root, "scriptIsolation", defaults.ScriptIsolation),
            ScriptRowsPerResult = Read(root, "scriptRowsPerResult", defaults.ScriptRowsPerResult),
            DebugMaxValueLength = Read(root, "debugMaxValueLength", defaults.DebugMaxValueLength),
            DebugMaxEvents = Read(root, "debugMaxEvents", defaults.DebugMaxEvents),
            DebugContainAutonomous = Read(root, "debugContainAutonomous", defaults.DebugContainAutonomous),
            DebugBreakOnHandled = Read(root, "debugBreakOnHandled", defaults.DebugBreakOnHandled),
            DebugLockWaitSeconds = Read(root, "debugLockWaitSeconds", defaults.DebugLockWaitSeconds),
            DebugT2BufferCap = Read(root, "debugT2BufferCap", defaults.DebugT2BufferCap),
            DebugAutoStopIdleMinutes = Read(root, "debugAutoStopIdleMinutes", defaults.DebugAutoStopIdleMinutes),
        }.Normalized();
    }

    private StartupBehavior ReadStartupBehavior(JsonObject root, StartupBehavior fallback)
    {
        if (root["startupBehavior"] is not null)
            return Read(root, "startupBehavior", fallback);
        // Migrate the two older boolean startup flags from earlier settings.json files.
        if (Read(root, "reopenLastSession", false))
            return StartupBehavior.RestoreLastSession;
        if (root["showLauncherAtStartup"] is not null && !Read(root, "showLauncherAtStartup", true))
            return StartupBehavior.OpenWelcomePage;
        return fallback;
    }

    private T Read<T>(JsonObject root, string name, T fallback)
    {
        if (root[name] is not { } node)
            return fallback;
        try
        {
            return node.Deserialize<T>(JsonOptions) ?? fallback;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            _logger.LogWarning("{File}: cannot read {Setting} ({Value}); using {Default}", FilePath, name, node.ToJsonString(), fallback);
            return fallback;
        }
    }

    private void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var root = new JsonObject { ["version"] = FormatVersion };
            foreach (var (name, value) in JsonSerializer.SerializeToNode(settings, JsonOptions)!.AsObject().ToList())
                root[name] = value?.DeepClone();

            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, root.ToJsonString(JsonOptions));
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The change still applies for this session.
            _logger.LogWarning(ex, "Could not save the settings to {File}", FilePath);
        }
    }
}
