using System.Windows;

namespace FireStudio.App.Theming;

// The colour themes the app can show (docs/theme.md, section 3). Each is a palette file in Theming/Palettes,
// generated from design-tokens.json, whose name is the enum value's; the values are saved by name in
// settings.json, so they are never renamed.
public enum AppTheme
{
    // Warm light theme.
    Linen,

    // Dark theme, wine-tinted.
    Merlot,

    // Dark theme: charcoal and steel with an electric blue accent.
    Obsidian,

    // Dark theme: night blue and indigo with a soft violet accent.
    Nocturne,

    // Dark theme: forest green with an emerald accent.
    Evergreen,

    // Light theme: ivory with a soft gold accent.
    Champagne,

    // Dark theme: industrial grey with a muted lime accent.
    Graphite,

    // Dark theme: ocean blue with a cyan accent.
    Abyss,

    // Dark theme: blue-grey with an ice-green accent.
    Nord,

    // Dark theme: charcoal and brown with a copper accent.
    Ember,

    // Dark theme: violet black with a lavender accent.
    Amethyst,

    // Dark theme: warm black and bronze with a champagne-gold accent.
    Sovereign,

    // Dark theme: cherry black with a pastel pink accent.
    Sakura,

    // Light theme: cool porcelain with a steel-blue accent.
    Porcelain,

    // Light theme: warm sandstone with a terracotta accent.
    Sandstone,

    // Light theme: natural white with a sage-green accent.
    Sage,

    // Light theme: rose-tinted white with a muted rose accent.
    Rosewater,
}

public interface IThemeService
{
    AppTheme Current { get; }

    // AvalonDock's theme for the current palette, for the DockingManager.
    DockTheme DockTheme { get; }

    // Raised after a different theme is applied.
    event EventHandler? Changed;

    void Apply(AppTheme theme);
}

// Swaps the palette dictionary in the application resources. Everything that uses a palette key
// through DynamicResource updates immediately, without reopening windows.
public sealed class ThemeService : IThemeService
{
    private readonly ResourceDictionary _resources;
    private ResourceDictionary _palette;

    // The theme the app starts in (docs/theme.md, section 3). App.xaml merges its palette.
    public const AppTheme Default = AppTheme.Merlot;

    // Takes over the palette already merged into the resources (App.xaml merges the default one),
    // or adds the default palette if there is none.
    public ThemeService(ResourceDictionary resources)
    {
        _resources = resources;

        var existing = resources.MergedDictionaries.FirstOrDefault(ThemePalettes.IsPalette);
        if (existing is null)
        {
            existing = ThemePalettes.Load(Default);
            resources.MergedDictionaries.Insert(0, existing);
        }

        _palette = existing;
        Current = ThemePalettes.ThemeOf(existing) ?? Default;
        DockTheme = DockTheme.Create(Current, _palette);
    }

    public AppTheme Current { get; private set; }

    public DockTheme DockTheme { get; private set; }

    public event EventHandler? Changed;

    // Environment variable that picks the theme at startup, for development until Preferences exist.
    public const string PreviewVariable = "FIRESTUDIO_THEME";

    // The theme named by text such as "merlot" (any case), or null if it names none.
    public static AppTheme? Parse(string? name) =>
        Enum.GetValues<AppTheme>().Cast<AppTheme?>()
            .FirstOrDefault(theme => string.Equals(theme.ToString(), name?.Trim(), StringComparison.OrdinalIgnoreCase));

    public void Apply(AppTheme theme)
    {
        if (theme == Current)
            return;

        var palette = ThemePalettes.Load(theme);
        _resources.MergedDictionaries[_resources.MergedDictionaries.IndexOf(_palette)] = palette;
        _palette = palette;
        Current = theme;
        DockTheme = DockTheme.Create(theme, palette);
        Changed?.Invoke(this, EventArgs.Empty);
    }

}
