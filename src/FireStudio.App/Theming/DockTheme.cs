using System.Windows;
using AvalonDock.Themes;
using AvalonDock.Themes.VS2013.Themes;

namespace FireStudio.App.Theming;

// AvalonDock's look: the VS2013 theme with our templates for docked panes on top (Docking.xaml:
// islands, editor-style tabs, quiet tool window headers) and its brushes taken from our palette,
// so the parts still drawn by VS2013 (floating windows, the navigator, auto-hidden panes) follow
// the app's colours too. VS2013 brushes not listed in BrushMap keep their own value.
public sealed class DockTheme : DictionaryTheme
{
    // Each VS2013 brush key we restyle and the palette key it takes its brush from.
    public static readonly IReadOnlyList<(object Key, string Token)> BrushMap =
    [
        (ResourceKeys.Background, "Brush.Dock.Background"),
        (ResourceKeys.PanelBorderBrush, "Brush.Dock.Border"),
        (ResourceKeys.ControlAccentBrushKey, "Brush.Accent"),

        // Document tabs
        (ResourceKeys.DocumentWellTabUnselectedBackground, "Brush.Dock.Background"),
        (ResourceKeys.DocumentWellTabUnselectedText, "Brush.Dock.Text"),
        (ResourceKeys.DocumentWellTabUnselectedHoveredBackground, "Brush.Accent.Hover"),
        (ResourceKeys.DocumentWellTabUnselectedHoveredText, "Brush.Text.OnAccent"),
        (ResourceKeys.DocumentWellTabSelectedActiveBackground, "Brush.Accent"),
        (ResourceKeys.DocumentWellTabSelectedActiveText, "Brush.Text.OnAccent"),
        (ResourceKeys.DocumentWellTabSelectedInactiveBackground, "Brush.Dock.TabInactive"),
        (ResourceKeys.DocumentWellTabSelectedInactiveText, "Brush.Dock.TextMuted"),

        // Tool window captions and tabs
        (ResourceKeys.ToolWindowCaptionActiveBackground, "Brush.Accent"),
        (ResourceKeys.ToolWindowCaptionActiveText, "Brush.Text.OnAccent"),
        (ResourceKeys.ToolWindowCaptionInactiveBackground, "Brush.Dock.Background"),
        (ResourceKeys.ToolWindowCaptionInactiveText, "Brush.Dock.TextSecondary"),
        (ResourceKeys.ToolWindowTabSelectedActiveBackground, "Brush.Dock.TabSelected"),
        (ResourceKeys.ToolWindowTabSelectedActiveText, "Brush.Dock.TabSelectedText"),
        (ResourceKeys.ToolWindowTabSelectedInactiveBackground, "Brush.Dock.TabSelected"),
        (ResourceKeys.ToolWindowTabSelectedInactiveText, "Brush.Dock.TabSelectedText"),
        (ResourceKeys.ToolWindowTabUnselectedBackground, "Brush.Dock.Background"),
        (ResourceKeys.ToolWindowTabUnselectedText, "Brush.Dock.TextSecondary"),
        (ResourceKeys.TabBackground, "Brush.Dock.TabSelected"),

        // Auto-hidden panels
        (ResourceKeys.AutoHideTabDefaultBackground, "Brush.Dock.Background"),
        (ResourceKeys.AutoHideTabDefaultBorder, "Brush.Dock.Border"),
        (ResourceKeys.AutoHideTabDefaultText, "Brush.Dock.TextSecondary"),
        (ResourceKeys.AutoHideTabHoveredBackground, "Brush.Dock.Background"),
        (ResourceKeys.AutoHideTabHoveredBorder, "Brush.Accent.Indicator"),
        (ResourceKeys.AutoHideTabHoveredText, "Brush.Dock.TabSelectedText"),

        // Floating windows and the window switcher (Ctrl+Tab)
        (ResourceKeys.FloatingDocumentWindowBackground, "Brush.Dock.Background"),
        (ResourceKeys.FloatingDocumentWindowBorder, "Brush.Border.Default"),
        (ResourceKeys.FloatingToolWindowBackground, "Brush.Dock.Background"),
        (ResourceKeys.FloatingToolWindowBorder, "Brush.Border.Default"),
        (ResourceKeys.NavigatorWindowBackground, "Brush.Dock.Background"),
        (ResourceKeys.NavigatorWindowSelectedBackground, "Brush.Accent"),
        (ResourceKeys.NavigatorWindowSelectedText, "Brush.Text.OnAccent"),

        // Drop targets while dragging a panel: the zone it would land in, and the buttons that pick it
        (ResourceKeys.PreviewBoxBackgroundBrushKey, "Brush.Dock.DropZone"),
        (ResourceKeys.PreviewBoxBorderBrushKey, "Brush.Accent.Indicator"),
        (ResourceKeys.DockingButtonForegroundBrushKey, "Brush.Accent.Indicator"),
        (ResourceKeys.DockingButtonForegroundArrowBrushKey, "Brush.Text.Primary"),
        (ResourceKeys.DockingButtonBackgroundBrushKey, "Brush.Surface.Overlay"),
        (ResourceKeys.DockingButtonStarBackgroundBrushKey, "Brush.Surface.Overlay"),
        (ResourceKeys.DockingButtonStarBorderBrushKey, "Brush.Border.Default"),
    ];

    private DockTheme(ResourceDictionary resources) : base(resources)
    {
    }

    public static DockTheme Create(AppTheme theme, ResourceDictionary palette)
    {
        var resources = new ResourceDictionary();
        // The base VS2013 theme follows what the palette says about itself, not the theme's name.
        resources.MergedDictionaries.Add(ThemePalettes.IsDark(palette)
            ? new Vs2013DarkTheme().ThemeResourceDictionary
            : new Vs2013LightTheme().ThemeResourceDictionary);
        resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/FireStudio;component/Theming/Docking.xaml", UriKind.Relative),
        });

        foreach (var (key, token) in BrushMap)
            resources[key] = palette[token];

        return new DockTheme(resources);
    }
}
