using System.Collections;
using System.Text.Json;
using System.Text.Json.Serialization;
using FireStudio.App.Commands;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Preferences;

// UI language for FireStudio.
public enum AppLanguage
{
    English,
    Spanish,
}

// How the SQL formatter writes keywords.
public enum KeywordCase
{
    Upper,
    Lower,
    AsTyped,
}

// What FireStudio does when it starts without a database file argument.
public enum StartupBehavior
{
    ShowLauncher,
    RestoreLastSession,
    OpenWelcomePage,
    AutoReconnectConnections,
}

public enum GridDateFormat
{
    Iso,
    Local,
}

// Value-equated ordered set of saved connection IDs to reconnect at startup.
[JsonConverter(typeof(StartupConnectionIdsJsonConverter))]
public sealed class StartupConnectionIds : IReadOnlyList<Guid>, IEquatable<StartupConnectionIds>
{
    public static readonly StartupConnectionIds Empty = new([]);

    private readonly Guid[] _ids;

    public StartupConnectionIds(IEnumerable<Guid> ids)
    {
        _ids = ids.Where(id => id != Guid.Empty).Distinct().ToArray();
    }

    public int Count => _ids.Length;

    public Guid this[int index] => _ids[index];

    public bool Contains(Guid id) => id != Guid.Empty && Array.IndexOf(_ids, id) >= 0;

    public StartupConnectionIds With(Guid id) =>
        id == Guid.Empty || Contains(id) ? this : new([.. _ids, id]);

    public StartupConnectionIds Without(Guid id)
    {
        if (!Contains(id))
            return this;
        var remaining = _ids.Where(existing => existing != id).ToArray();
        return remaining.Length == 0 ? Empty : new(remaining);
    }

    public IEnumerator<Guid> GetEnumerator() => ((IEnumerable<Guid>)_ids).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Equals(StartupConnectionIds? other)
    {
        if (ReferenceEquals(this, other))
            return true;
        if (other is null || _ids.Length != other._ids.Length)
            return false;
        return new HashSet<Guid>(_ids).SetEquals(other._ids);
    }

    public override bool Equals(object? obj) => obj is StartupConnectionIds other && Equals(other);

    public override int GetHashCode()
    {
        var hash = 0;
        foreach (var id in _ids)
            hash ^= id.GetHashCode();
        return hash;
    }
}

internal sealed class StartupConnectionIdsJsonConverter : JsonConverter<StartupConnectionIds>
{
    public override StartupConnectionIds Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return StartupConnectionIds.Empty;
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("Expected an array of connection IDs.");

        var ids = new List<Guid>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType == JsonTokenType.String && Guid.TryParse(reader.GetString(), out var id) && id != Guid.Empty)
                ids.Add(id);
        }
        return ids.Count == 0 ? StartupConnectionIds.Empty : new(ids);
    }

    public override void Write(Utf8JsonWriter writer, StartupConnectionIds value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var id in value)
            writer.WriteStringValue(id.ToString("D"));
        writer.WriteEndArray();
    }
}

// What the user chose in Preferences (settings.json).
public sealed record AppSettings
{
    public const int MinFontSize = 8;
    public const int MaxFontSize = 32;
    public const int DefaultFontSize = 13;
    public const int MinRowsPerResult = 1;
    public const int MaxRowsPerResult = 100_000;
    public const int DefaultRowsPerResult = 1000;
    public const int MaxCommitEvery = 1_000_000;
    public const int MinDebugValueLength = 16;
    public const int MaxDebugValueLength = 4000;
    public const int MinDebugMaxEvents = 10_000;
    public const int MaxDebugMaxEvents = 20_000_000;
    public const int MaxDebugLockWaitSeconds = 3600;
    public const int MinDebugT2BufferCap = 10;
    public const int MaxDebugT2BufferCap = 950;
    public const int DefaultDebugT2BufferCap = 900;
    public const int MaxDebugAutoStopIdleMinutes = 1440;
    public const int DefaultDebugAutoStopIdleMinutes = 30;
    public const int MinTabSize = 2;
    public const int MaxTabSize = 8;
    public const int DefaultTabSize = 4;
    public const int MinTablePageSize = 50;
    public const int MaxTablePageSize = 10_000;
    public const int DefaultTablePageSize = 200;
    public const int MaxLongRunNotifySeconds = 3600;
    public const int DefaultLongRunNotifySeconds = 2;
    public const int MinObjectHistoryMaxVersions = 5;
    public const int MaxObjectHistoryMaxVersions = 500;
    public const int DefaultObjectHistoryMaxVersions = 50;

    public AppTheme Theme { get; init; } = ThemeService.Default;
    public CustomThemeColors? CustomTheme { get; init; }
    public bool UseCustomTheme { get; init; }
    public bool FollowWindowsTheme { get; init; }

    public AppLanguage Language { get; init; } = AppLanguage.English;

    public AppDensity Density { get; init; } = AppDensity.Comfortable;

    // How animated the interface is. Windows' own animation setting still caps it.
    public MotionLevel MotionLevel { get; init; } = MotionLevel.High;
    public bool ZebraRows { get; init; }
    public bool ShowValueInspector { get; init; }
    public bool FoldMenu { get; init; }

    public StartupBehavior StartupBehavior { get; init; } = StartupBehavior.ShowLauncher;

    public StartupConnectionIds AutoReconnectConnectionIds { get; init; } = StartupConnectionIds.Empty;

    // Whether the one-time welcome window has already been shown on startup.
    public bool HasSeenWelcomeWindow { get; init; }

    // Whether FireStudio looks for a newer release when it starts (the update prompt still asks before installing).
    public bool CheckForUpdatesAtStartup { get; init; } = true;

    public bool ShowToastNotifications { get; init; } = true;
    public bool SingleInstanceMode { get; init; } = true;
    public int LongRunNotifySeconds { get; init; } = DefaultLongRunNotifySeconds;
    public GridDateFormat GridDateFormat { get; init; } = GridDateFormat.Iso;
    public bool GridUseThousandsSeparator { get; init; }
    public int TablePageSize { get; init; } = DefaultTablePageSize;
    public bool RememberColumnLayout { get; init; } = true;

    public AppInterfaceFont InterfaceFont { get; init; } = AppInterfaceFont.GoogleSansFlex;

    public AppCodeFont CodeFont { get; init; } = AppCodeFont.GoogleSansCode;
    public bool CodeLigatures { get; init; }

    // The SQL editor's font size, in points; each tab can zoom from it.
    public int EditorFontSize { get; init; } = DefaultFontSize;

    public bool CheckSqlAsYouType { get; init; } = true;

    // Whether the SQL editor's completion list opens by itself while typing (Ctrl+Space always opens it).
    public bool SuggestCompletions { get; init; } = true;

    // Line numbers in the gutter of the SQL editor tabs.
    public bool EditorShowLineNumbers { get; init; } = true;

    // Long lines wrap at the edge of the SQL editor instead of scrolling sideways.
    public bool EditorWordWrap { get; init; }
    public bool EditorShowWhitespace { get; init; }
    public bool EditorAutoCloseBrackets { get; init; } = true;
    public bool EditorLiveKeywordCasing { get; init; }
    public bool EditorCodeFolding { get; init; } = true;
    public int EditorTabSize { get; init; } = DefaultTabSize;
    public bool EditorInsertSpaces { get; init; } = true;
    public bool DefaultAutoCommit { get; init; } = true;
    public TransactionIsolation DefaultTransactionIsolation { get; init; } = TransactionIsolation.ReadCommitted;

    public bool AutoSnapshotObjectHistory { get; init; } = true;
    public int ObjectHistoryMaxVersions { get; init; } = DefaultObjectHistoryMaxVersions;

    public bool WarnUnsafeDml { get; init; } = true;

    public KeywordCase KeywordCase { get; init; } = KeywordCase.Upper;

    public KeymapPreset KeymapPreset { get; init; } = KeymapPreset.FireStudio;

    public ShortcutOverrides KeymapOverrides { get; init; } = ShortcutOverrides.Empty;

    public ScriptMode ScriptMode { get; init; } = ScriptMode.IsqlCompatible;

    public ScriptOnError ScriptOnError { get; init; } = ScriptOnError.Pause;

    public bool ScriptIgnoreHarmlessErrors { get; init; } = true;

    public ScriptAtEnd ScriptAtEnd { get; init; } = ScriptAtEnd.CommitIfNoErrors;

    public int ScriptCommitEvery { get; init; }

    public TransactionIsolation ScriptIsolation { get; init; } = TransactionIsolation.Snapshot;

    public int ScriptRowsPerResult { get; init; } = DefaultRowsPerResult;

    // The debugger: how much of a string or binary value a pause shows (the trace row's column size), how many trace
    // events a run may record before it stops, and what the launch dialog starts with.
    public int DebugMaxValueLength { get; init; } = MaxDebugValueLength;

    public int DebugMaxEvents { get; init; } = 2_000_000;

    public bool DebugContainAutonomous { get; init; } = true;

    public bool DebugBreakOnHandled { get; init; }

    // Seconds a debug run waits for a lock another transaction holds; 0 fails at once.
    public int DebugLockWaitSeconds { get; init; }

    // Maximum USER_TRANSACTION context variables used by recorded (T2) frames.
    public int DebugT2BufferCap { get; init; } = DefaultDebugT2BufferCap;

    // Minutes a paused debug run may sit idle before auto-stopping and rolling back (0 disables).
    public int DebugAutoStopIdleMinutes { get; init; } = DefaultDebugAutoStopIdleMinutes;

    // The same settings with every value in its range.
    public AppSettings Normalized() => this with
    {
        Theme = Enum.IsDefined(Theme) ? Theme : ThemeService.Default,
        UseCustomTheme = UseCustomTheme && CustomTheme is not null,
        StartupBehavior = Enum.IsDefined(StartupBehavior) ? StartupBehavior : StartupBehavior.ShowLauncher,
        Language = Enum.IsDefined(Language) ? Language : AppLanguage.English,
        AutoReconnectConnectionIds = AutoReconnectConnectionIds ?? StartupConnectionIds.Empty,
        Density = Enum.IsDefined(Density) ? Density : AppDensity.Comfortable,
        MotionLevel = Enum.IsDefined(MotionLevel) ? MotionLevel : MotionLevel.High,
        InterfaceFont = Enum.IsDefined(InterfaceFont) ? InterfaceFont : AppInterfaceFont.GoogleSansFlex,
        CodeFont = Enum.IsDefined(CodeFont) ? CodeFont : AppCodeFont.GoogleSansCode,
        KeymapPreset = Enum.IsDefined(KeymapPreset) ? KeymapPreset : KeymapPreset.FireStudio,
        KeymapOverrides = KeymapOverrides ?? ShortcutOverrides.Empty,
        EditorFontSize = Math.Clamp(EditorFontSize, MinFontSize, MaxFontSize),
        ScriptCommitEvery = Math.Clamp(ScriptCommitEvery, 0, MaxCommitEvery),
        ScriptRowsPerResult = Math.Clamp(ScriptRowsPerResult, MinRowsPerResult, MaxRowsPerResult),
        DebugMaxValueLength = Math.Clamp(DebugMaxValueLength, MinDebugValueLength, MaxDebugValueLength),
        DebugMaxEvents = Math.Clamp(DebugMaxEvents, MinDebugMaxEvents, MaxDebugMaxEvents),
        DebugLockWaitSeconds = Math.Clamp(DebugLockWaitSeconds, 0, MaxDebugLockWaitSeconds),
        DebugT2BufferCap = Math.Clamp(DebugT2BufferCap, MinDebugT2BufferCap, MaxDebugT2BufferCap),
        DebugAutoStopIdleMinutes = Math.Clamp(DebugAutoStopIdleMinutes, 0, MaxDebugAutoStopIdleMinutes),
        LongRunNotifySeconds = Math.Clamp(LongRunNotifySeconds, 0, MaxLongRunNotifySeconds),
        EditorTabSize = Math.Clamp(EditorTabSize, MinTabSize, MaxTabSize),
        DefaultTransactionIsolation = Enum.IsDefined(DefaultTransactionIsolation) ? DefaultTransactionIsolation : TransactionIsolation.ReadCommitted,
        GridDateFormat = Enum.IsDefined(GridDateFormat) ? GridDateFormat : GridDateFormat.Iso,
        TablePageSize = Math.Clamp(TablePageSize, MinTablePageSize, MaxTablePageSize),
        ObjectHistoryMaxVersions = Math.Clamp(ObjectHistoryMaxVersions, MinObjectHistoryMaxVersions, MaxObjectHistoryMaxVersions),
    };

    public ScriptOptions ToScriptOptions() => new()
    {
        Mode = ScriptMode,
        OnError = ScriptOnError,
        IgnoreHarmlessErrors = ScriptIgnoreHarmlessErrors,
        AtEnd = ScriptAtEnd,
        CommitEvery = ScriptCommitEvery,
        Isolation = ScriptIsolation,
        RowsPerResult = ScriptRowsPerResult,
    };
}

public sealed class AppSettingsChangedEventArgs(AppSettings previous, AppSettings current) : EventArgs
{
    public AppSettings Previous { get; } = previous;

    public AppSettings Current { get; } = current;
}
