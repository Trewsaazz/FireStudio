using System.Windows;
using FireStudio.App.Features.Preferences;

namespace FireStudio.App.Theming;

// Puts the appearance settings into effect: the theme, and the SQL editor's font size (FontSize.Code,
// which every editor reads with DynamicResource, so open tabs change at once).
public static class AppearanceSettings
{
    public const string CodeFontSizeKey = "FontSize.Code";

    // previous is what was applied before (null at startup). The theme is switched only when it
    // changed, so FIRESTUDIO_THEME's choice for this session stays while other settings change.
    public static void Apply(AppSettings settings, AppSettings? previous, IThemeService themes, ResourceDictionary resources)
    {
        if (previous is null || previous.Theme != settings.Theme)
            themes.Apply(settings.Theme);
        resources[CodeFontSizeKey] = (double)settings.EditorFontSize;
    }
}
