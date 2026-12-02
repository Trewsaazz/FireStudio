using System.Windows;

namespace FireStudio.App.Theming;

// The colour themes the app can show (docs/theme.md, section 3).
public enum AppTheme
{
    // Warm light theme.
    Linen,

    // Dark theme, wine-tinted.
    Merlot,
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
    private const string PaletteFolder = "Theming/Palettes/";

    private readonly ResourceDictionary _resources;
    private ResourceDictionary _palette;

    // Takes over the palette already merged into the resources (App.xaml merges Linen), or adds
    // Linen if there is none.
    public ThemeService(ResourceDictionary resources)
    {
        _resources = resources;

        var existing = resources.MergedDictionaries.FirstOrDefault(IsPalette);
        if (existing is null)
        {
            existing = Load(AppTheme.Linen);
            resources.MergedDictionaries.Insert(0, existing);
        }

        _palette = existing;
        Current = existing.Source.OriginalString.EndsWith($"{AppTheme.Merlot}.xaml", StringComparison.OrdinalIgnoreCase)
            ? AppTheme.Merlot
            : AppTheme.Linen;
        DockTheme = DockTheme.Create(Current, _palette);
    }

    public AppTheme Current { get; private set; }

    public DockTheme DockTheme { get; private set; }

    public event EventHandler? Changed;

    public void Apply(AppTheme theme)
    {
        if (theme == Current)
            return;

        var palette = Load(theme);
        _resources.MergedDictionaries[_resources.MergedDictionaries.IndexOf(_palette)] = palette;
        _palette = palette;
        Current = theme;
        DockTheme = DockTheme.Create(theme, palette);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static bool IsPalette(ResourceDictionary dictionary) =>
        dictionary.Source?.OriginalString.Contains(PaletteFolder, StringComparison.OrdinalIgnoreCase) == true;

    private static ResourceDictionary Load(AppTheme theme) =>
        new() { Source = new Uri($"/FireStudio;component/{PaletteFolder}{theme}.xaml", UriKind.Relative) };
}
