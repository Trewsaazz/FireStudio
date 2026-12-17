using FireStudio.App.Commands;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Preferences;

// How the SQL formatter writes keywords.
public enum KeywordCase
{
    Upper,
    Lower,
    AsTyped,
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

    public AppTheme Theme { get; init; } = ThemeService.Default;

    public AppDensity Density { get; init; } = AppDensity.Comfortable;

    public bool ShowLauncherAtStartup { get; init; } = true;

    public bool ReopenLastSession { get; init; }

    // Whether the one-time welcome window has already been shown on startup.
    public bool HasSeenWelcomeWindow { get; init; }

    // Whether FireStudio looks for a newer release when it starts (the update prompt still asks before installing).
    public bool CheckForUpdatesAtStartup { get; init; } = true;

    public AppInterfaceFont InterfaceFont { get; init; } = AppInterfaceFont.GoogleSansFlex;

    public AppCodeFont CodeFont { get; init; } = AppCodeFont.GoogleSansCode;

    // The SQL editor's font size, in points; each tab can zoom from it.
    public int EditorFontSize { get; init; } = DefaultFontSize;

    public bool CheckSqlAsYouType { get; init; } = true;

    // Whether the SQL editor's completion list opens by itself while typing (Ctrl+Space always opens it).
    public bool SuggestCompletions { get; init; } = true;

    // Line numbers in the gutter of the SQL editor tabs.
    public bool EditorShowLineNumbers { get; init; } = true;

    // Long lines wrap at the edge of the SQL editor instead of scrolling sideways.
    public bool EditorWordWrap { get; init; }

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
        ShowLauncherAtStartup = ReopenLastSession ? false : ShowLauncherAtStartup,
        Density = Enum.IsDefined(Density) ? Density : AppDensity.Comfortable,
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
