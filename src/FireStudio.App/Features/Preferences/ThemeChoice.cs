using FireStudio.App.Resources;
using FireStudio.App.Theming;

namespace FireStudio.App.Features.Preferences;

// A theme in the Preferences picker: its name and the group (Dark or Light) it is listed under. Each is
// drawn as a swatch of its own palette by the ThemeSwatch control.
public sealed record ThemeChoice(AppTheme Value, string Label, string Group)
{
    public static ThemeChoice Create(AppTheme theme) => new(
        theme,
        Strings.ResourceManager.GetString($"Preferences_Theme{theme}") ?? theme.ToString(),
        AppThemes.IsDark(theme) ? Strings.Preferences_ThemesDark : Strings.Preferences_ThemesLight);

    // Every theme, dark ones first, each group in the order of the AppTheme enum.
    public static IReadOnlyList<ThemeChoice> All { get; } =
        Enum.GetValues<AppTheme>().OrderByDescending(AppThemes.IsDark).Select(Create).ToList();

    public override string ToString() => Label;
}
