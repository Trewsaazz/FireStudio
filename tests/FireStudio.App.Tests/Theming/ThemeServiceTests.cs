using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AvalonDock.Themes.VS2013.Themes;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;

namespace FireStudio.App.Tests.Theming;

public class ThemeServiceTests
{
    private static ResourceDictionary LightPalette() =>
        new() { Source = new Uri("/FireStudio;component/Theming/Palettes/Light.xaml", UriKind.Relative) };

    private static Color ColorOf(object? brush) => Assert.IsType<SolidColorBrush>(brush).Color;

    [Fact]
    public void Constructor_TakesOverTheMergedPalette() => Sta.Run(() =>
    {
        var resources = new ResourceDictionary();
        resources.MergedDictionaries.Add(LightPalette());

        var themes = new ThemeService(resources);

        Assert.Equal(AppTheme.Light, themes.Current);
        Assert.Single(resources.MergedDictionaries);
    });

    [Fact]
    public void Constructor_AddsTheLightPaletteWhenThereIsNone() => Sta.Run(() =>
    {
        var resources = new ResourceDictionary();

        var themes = new ThemeService(resources);

        Assert.Equal(AppTheme.Light, themes.Current);
        Assert.Equal(Color.FromRgb(0xFF, 0xFF, 0xFF), ColorOf(resources["Brush.Surface.Window"]));
    });

    [Fact]
    public void Apply_SwapsThePaletteInPlace() => Sta.Run(() =>
    {
        var resources = new ResourceDictionary();
        var themes = new ThemeService(resources);
        var changes = 0;
        themes.Changed += (_, _) => changes++;

        themes.Apply(AppTheme.Dark);

        Assert.Equal(AppTheme.Dark, themes.Current);
        Assert.Equal(1, changes);
        Assert.Single(resources.MergedDictionaries);
        Assert.Equal(Color.FromRgb(0x1E, 0x1E, 0x1E), ColorOf(resources["Brush.Surface.Window"]));
    });

    [Fact]
    public void Apply_SameTheme_DoesNothing() => Sta.Run(() =>
    {
        var themes = new ThemeService(new ResourceDictionary());
        var changes = 0;
        themes.Changed += (_, _) => changes++;

        themes.Apply(AppTheme.Light);

        Assert.Equal(0, changes);
    });

    [Fact]
    public void Apply_UpdatesDynamicResourcesAlreadyInUse() => Sta.Run(() =>
    {
        var resources = new ResourceDictionary();
        var themes = new ThemeService(resources);
        var border = new Border { Resources = resources };
        border.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Window");
        var before = ColorOf(border.Background);

        themes.Apply(AppTheme.Dark);

        Assert.NotEqual(before, ColorOf(border.Background));
        Assert.Equal(ColorOf(resources["Brush.Surface.Window"]), ColorOf(border.Background));
    });

    [Fact]
    public void DockTheme_TakesItsBrushesFromTheCurrentPalette() => Sta.Run(() =>
    {
        var resources = new ResourceDictionary();
        var themes = new ThemeService(resources);
        var lightDock = themes.DockTheme;

        themes.Apply(AppTheme.Dark);

        Assert.NotSame(lightDock, themes.DockTheme);
        Assert.Same(resources["Brush.Dock.Background"], themes.DockTheme.ThemeResourceDictionary[ResourceKeys.Background]);
        Assert.Same(resources["Brush.Accent"], themes.DockTheme.ThemeResourceDictionary[ResourceKeys.ControlAccentBrushKey]);
    });

    [Fact]
    public void DockTheme_MapsOnlyKeysThePaletteDefines() => Sta.Run(() =>
    {
        var palette = LightPalette();

        var missing = DockTheme.BrushMap.Select(entry => entry.Token).Where(token => !palette.Contains(token)).ToList();

        Assert.Empty(missing);
    });
}
