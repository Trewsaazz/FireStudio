using FireStudio.App.Theming;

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

    public AppTheme Theme { get; init; } = ThemeService.Default;

    // The SQL editor's font size, in points; each tab can zoom from it.
    public int EditorFontSize { get; init; } = DefaultFontSize;

    public bool CheckSqlAsYouType { get; init; } = true;

    // Whether the SQL editor's completion list opens by itself while typing (Ctrl+Space always opens it).
    public bool SuggestCompletions { get; init; } = true;

    public KeywordCase KeywordCase { get; init; } = KeywordCase.Upper;

    // The same settings with every value in its range.
    public AppSettings Normalized() => this with { EditorFontSize = Math.Clamp(EditorFontSize, MinFontSize, MaxFontSize) };
}

public sealed class AppSettingsChangedEventArgs(AppSettings previous, AppSettings current) : EventArgs
{
    public AppSettings Previous { get; } = previous;

    public AppSettings Current { get; } = current;
}
