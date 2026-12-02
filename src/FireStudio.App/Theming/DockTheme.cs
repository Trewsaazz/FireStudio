using System.Windows;
using AvalonDock.Themes;
using AvalonDock.Themes.VS2013.Themes;

namespace FireStudio.App.Theming;

// AvalonDock's look: the VS2013 theme's templates, with its main brushes taken from our palette so
// the docking area follows the app's colours. VS2013 brushes not listed in BrushMap keep their
// own value. A fully custom docking look replaces the VS2013 base here.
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
        (ResourceKeys.AutoHideTabHoveredBorder, "Brush.Accent"),
        (ResourceKeys.AutoHideTabHoveredText, "Brush.Dock.TabSelectedText"),

        // Floating windows and the window switcher (Ctrl+Tab)
        (ResourceKeys.FloatingDocumentWindowBackground, "Brush.Dock.Background"),
        (ResourceKeys.FloatingDocumentWindowBorder, "Brush.Dock.Border"),
        (ResourceKeys.FloatingToolWindowBackground, "Brush.Dock.Background"),
        (ResourceKeys.FloatingToolWindowBorder, "Brush.Dock.Border"),
        (ResourceKeys.NavigatorWindowBackground, "Brush.Dock.Background"),
        (ResourceKeys.NavigatorWindowSelectedBackground, "Brush.Accent"),
        (ResourceKeys.NavigatorWindowSelectedText, "Brush.Text.OnAccent"),

        // Drop targets while dragging a panel
        (ResourceKeys.DockingButtonForegroundBrushKey, "Brush.Accent"),
        (ResourceKeys.PreviewBoxBorderBrushKey, "Brush.Accent"),
    ];

    private DockTheme(ResourceDictionary resources) : base(resources)
    {
    }

    public static DockTheme Create(AppTheme theme, ResourceDictionary palette)
    {
        var resources = new ResourceDictionary();
        resources.MergedDictionaries.Add(theme == AppTheme.Merlot
            ? new Vs2013DarkTheme().ThemeResourceDictionary
            : new Vs2013LightTheme().ThemeResourceDictionary);

        foreach (var (key, token) in BrushMap)
            resources[key] = palette[token];

        return new DockTheme(resources);
    }
}
