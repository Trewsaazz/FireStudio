using System.IO;
using System.Windows;
using System.Windows.Media;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;
using FireStudio.DesignTokens;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.Preferences;

public sealed class CustomThemeTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("firestudio-custom-theme-");

    private SettingsStore OpenStore() =>
        new(Path.Combine(_directory.FullName, "settings.json"), NullLogger<SettingsStore>.Instance);

    public void Dispose() => _directory.Delete(recursive: true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ValidColorsAreSavedAndRestoredAndTheBuiltInThemeRemainsAvailable(bool dark) => Sta.Run(() =>
    {
        var store = OpenStore();
        var model = new CustomThemeViewModel(store);
        model.Starter = model.Starters.Single(choice => choice.Value == dark);
        var expected = CustomThemeColors.Starter(dark);
        if (dark)
        {
            expected = expected with { Canvas = "#181A1F" };
            model.Colors[0].Hex = expected.Canvas;
        }
        Assert.Null(model.Error);
        Assert.NotNull(model.Preview);
        Assert.True(model.ApplyCommand.CanExecute(null));

        model.ApplyCommand.Execute(null);

        Assert.True(model.IsActive);
        var reopened = OpenStore();
        Assert.True(reopened.Current.UseCustomTheme);
        Assert.Equal(expected, reopened.Current.CustomTheme);
        Assert.Equal(ThemeService.Default, reopened.Current.Theme);
        Assert.Equal(model.Colors.Select(input => input.Hex), new CustomThemeViewModel(reopened).Colors.Select(input => input.Hex));
        model.UseBuiltInThemeCommand.Execute(null);
        Assert.False(OpenStore().Current.UseCustomTheme);
        Assert.NotNull(OpenStore().Current.CustomTheme);
    });

    [Fact]
    public void InvalidHexAndLowContrastPreventApplyingTheDraft() => Sta.Run(() =>
    {
        var store = OpenStore();
        var model = new CustomThemeViewModel(store);
        model.Colors[0].Hex = "#000";
        Assert.NotNull(model.Error);
        Assert.Null(model.Preview);
        Assert.False(model.ApplyCommand.CanExecute(null));
        model.ResetColorsCommand.Execute(null);
        model.Colors[1].Hex = model.Colors[0].Hex;
        Assert.NotNull(model.Error);
        Assert.NotNull(model.Preview);
        Assert.False(model.ApplyCommand.CanExecute(null));
        Assert.False(store.Current.UseCustomTheme);
    });

    [Fact]
    public void ThemeServiceAppliesEverySharedTokenAndFallsBackForInvalidSavedValues() => Sta.Run(() =>
    {
        var resources = new ResourceDictionary();
        var themes = new ThemeService(resources);
        var draft = CustomThemeColors.Starter(isDark: false);
        var dark = themes.Current;
        var oldPalette = resources.MergedDictionaries.Single();
        var changed = 0;
        themes.Changed += (_, _) => changed++;

        themes.Apply(dark, draft);

        var custom = Assert.Single(resources.MergedDictionaries);
        Assert.False(ThemePalettes.IsDark(custom));
        Assert.All(PaletteLayout.Entries, entry => Assert.True(custom.Contains(entry.Key), entry.Key));
        var accent = Assert.IsType<SolidColorBrush>(custom["Brush.Accent"]);
        Assert.Equal(draft.Accent, $"#{accent.Color.R:X2}{accent.Color.G:X2}{accent.Color.B:X2}");
        Assert.Equal(1, changed);
        Assert.NotSame(oldPalette, custom);

        themes.Apply(dark, draft with { Panel = "invalid" });

        var fallback = Assert.Single(resources.MergedDictionaries);
        Assert.Equal(dark, ThemePalettes.ThemeOf(fallback));
        Assert.Equal(2, changed);
    });
}
