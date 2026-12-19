using System.Windows;
using System.Windows.Controls;
using AvalonDock.Controls;
using AvalonDock.Themes.VS2013.Themes;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;
using Microsoft.Windows.Shell;
using Xunit;

namespace FireStudio.App.Tests.Theming;

public sealed class FloatingWindowTests
{
    [Fact]
    public void DockTheme_MapsFloatingWindowBordersToDefaultBorderBrush()
    {
        var map = DockTheme.BrushMap.ToDictionary(entry => entry.Key, entry => entry.Token);
        Assert.Equal("Brush.Border.Default", map[ResourceKeys.FloatingDocumentWindowBorder]);
        Assert.Equal("Brush.Border.Default", map[ResourceKeys.FloatingToolWindowBorder]);
        Assert.Equal("Brush.Dock.Background", map[ResourceKeys.FloatingDocumentWindowBackground]);
        Assert.Equal("Brush.Dock.Background", map[ResourceKeys.FloatingToolWindowBackground]);
    }

    [Theory]
    [InlineData(typeof(LayoutDocumentFloatingWindowControl))]
    [InlineData(typeof(LayoutAnchorableFloatingWindowControl))]
    public void DockingDictionary_DefinesCustomFloatingWindowStyleWithChromeAndParts(Type targetType) => Sta.Run(() =>
    {
        var dict = DockTheme.Create(AppTheme.Forge, ThemePalettes.Load(AppTheme.Forge)).ThemeResourceDictionary;

        var style = Assert.IsType<Style>(dict[targetType]);
        var chromeSetter = Assert.Single(
            style.Setters.OfType<Setter>(),
            s => s.Property == WindowChrome.WindowChromeProperty);
        var chrome = Assert.IsType<WindowChrome>(chromeSetter.Value);
        Assert.Equal(36d, chrome.CaptionHeight);

        var templateSetter = Assert.Single(
            style.Setters.OfType<Setter>(),
            s => s.Property == Control.TemplateProperty);
        var template = Assert.IsType<ControlTemplate>(templateSetter.Value);
        var root = template.LoadContent();
        Assert.NotNull(root);

        var buttons = FindLogicalDescendants<Button>(root)
            .Where(b => !string.IsNullOrEmpty(b.Name))
            .ToDictionary(b => b.Name, b => b);

        foreach (var partName in new[] { "PART_PinMinimize", "PART_PinMaximize", "PART_PinRestore", "PART_PinClose" })
        {
            Assert.True(buttons.TryGetValue(partName, out var button), $"Missing {partName} in floating window template");
            Assert.True(WindowChrome.GetIsHitTestVisibleInChrome(button));
        }
    });

    private static IEnumerable<T> FindLogicalDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject dep)
                continue;
            if (dep is T match)
                yield return match;
            foreach (var nested in FindLogicalDescendants<T>(dep))
                yield return nested;
        }
    }
}
