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

    public AppTheme Theme { get; init; } = ThemeService.Default;

    // The SQL editor's font size, in points; each tab can zoom from it.
    public int EditorFontSize { get; init; } = DefaultFontSize;

    public bool CheckSqlAsYouType { get; init; } = true;

    // Whether the SQL editor's completion list opens by itself while typing (Ctrl+Space always opens it).
    public bool SuggestCompletions { get; init; } = true;

    public KeywordCase KeywordCase { get; init; } = KeywordCase.Upper;

    public ScriptMode ScriptMode { get; init; } = ScriptMode.IsqlCompatible;

    public ScriptOnError ScriptOnError { get; init; } = ScriptOnError.Pause;

    public bool ScriptIgnoreHarmlessErrors { get; init; } = true;

    public ScriptAtEnd ScriptAtEnd { get; init; } = ScriptAtEnd.CommitIfNoErrors;

    public int ScriptCommitEvery { get; init; }

    public TransactionIsolation ScriptIsolation { get; init; } = TransactionIsolation.Snapshot;

    public int ScriptRowsPerResult { get; init; } = DefaultRowsPerResult;

    // The same settings with every value in its range.
    public AppSettings Normalized() => this with
    {
        EditorFontSize = Math.Clamp(EditorFontSize, MinFontSize, MaxFontSize),
        ScriptCommitEvery = Math.Clamp(ScriptCommitEvery, 0, MaxCommitEvery),
        ScriptRowsPerResult = Math.Clamp(ScriptRowsPerResult, MinRowsPerResult, MaxRowsPerResult),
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
