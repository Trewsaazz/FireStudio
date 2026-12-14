using System.IO;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Theming;
using FireStudio.DesignTokens;

namespace FireStudio.App.Tests.Theming;

// The palettes and Metrics.xaml are generated from design-tokens.json (eng/generate-tokens.ps1). These check
// that the committed files are what the JSON says, that Merlot and Linen kept every colour they had, and that
// the enum, the JSON, the palette files and the display names agree.
public class DesignTokensTests
{
    private static string ThemingDirectory => ThemingFiles.Directory;

    private static TokenFile Tokens => TokenFile.Load(ThemingFiles.TokenFile);

    private static string Normalised(string path) => File.ReadAllText(path).Replace("\r\n", "\n");

    [Fact]
    public void TheCommittedFiles_AreWhatTheJsonGenerates()
    {
        foreach (var (relativePath, content) in Generator.Generate(Tokens))
            Assert.True(content == Normalised(Path.Combine(ThemingDirectory, relativePath)),
                $"Theming/{relativePath} is out of date: run eng/generate-tokens.ps1 and commit the result.");
    }

    // Preserve the original Merlot and Linen colours apart from the documented contrast adjustments.
    private static readonly Dictionary<string, string[]> DeliberateChanges = new()
    {
        // Comments just under AA on the current line's band (4.45:1 and 4.48:1); dark tooltips moved to Surface.Overlay + Text.Primary; light shadow opacity 0.12.
        ["Merlot"] = ["Brush.Syntax.Comment", "Brush.Tooltip.Background", "Brush.Tooltip.Text"],
        ["Linen"] = ["Brush.Syntax.Comment", "Opacity.Shadow"],
    };

    [Theory]
    [InlineData("Merlot")]
    [InlineData("Linen")]
    public void MerlotAndLinen_KeepEveryColourTheyHad(string name)
    {
        var before = XamlPaletteReader.Read(Path.Combine(AppContext.BaseDirectory, "Theming", "Fixtures", $"{name}.before-tokens.xaml"));
        var now = XamlPaletteReader.Read(Path.Combine(ThemingDirectory, "Palettes", $"{name}.xaml"));

        var changed = before.Keys.Where(key => !before[key].SameAs(now[key])).ToList();
        Assert.Equal(DeliberateChanges[name].Order(), changed.Order());
        Assert.Empty(before.Keys.Except(now.Keys));
    }

    [Fact]
    public void Metrics_PreserveOriginalValuesExceptForTheRedesign()
    {
        static Dictionary<string, string> Values(string text) =>
            System.Text.RegularExpressions.Regex.Matches(text, "x:Key=\"(?<key>[^\"]+)\">(?<value>[^<]+)<")
                .ToDictionary(m => m.Groups["key"].Value, m => m.Groups["value"].Value);

        var before = Values(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Theming", "Fixtures", "Metrics.before-tokens.xaml")));
        var now = Values(File.ReadAllText(Path.Combine(ThemingDirectory, "Metrics.xaml")));

        Assert.NotEmpty(before);
        before["Radius.Control"] = "8";
        before["Radius.Menu"] = "12";
        before["Radius.Panel"] = "16";
        before["Radius.Pill"] = "16";
        before["Height.Control"] = "32";
        before["Padding.Button"] = "16,0";
        foreach (var (key, value) in before)
            Assert.Equal(value, now[key]);
    }

    [Fact]
    public void EveryAppTheme_HasAJsonEntryAPaletteFileADisplayNameAndTheRightKind()
    {
        var themes = Tokens.Themes.ToDictionary(t => t.Name);
        Assert.Equal(Enum.GetNames<AppTheme>().Order(), themes.Keys.Order());

        foreach (var theme in Enum.GetValues<AppTheme>())
        {
            var file = Path.Combine(ThemingDirectory, "Palettes", $"{theme}.xaml");
            Assert.True(File.Exists(file), $"{theme} has no palette file.");
            Assert.Equal(themes[theme.ToString()].IsDark, AppThemes.IsDark(theme));
            Assert.Equal(themes[theme.ToString()].IsDark, XamlPaletteReader.Read(file).IsDark);
            Assert.False(string.IsNullOrWhiteSpace(ThemeChoice.Create(theme).Label));
            Assert.NotEqual(theme.ToString(), ThemeChoice.Create(theme).Group);
        }

        // Every palette file belongs to a theme.
        Assert.Equal(Enum.GetNames<AppTheme>().Order(),
            Directory.GetFiles(Path.Combine(ThemingDirectory, "Palettes"), "*.xaml").Select(Path.GetFileNameWithoutExtension).Order());
    }

    [Fact]
    public void EveryPalette_HasExactlyTheLayoutsKeys()
    {
        var expected = PaletteLayout.Entries.Select(e => e.Key).Order().ToList();
        foreach (var file in Directory.GetFiles(Path.Combine(ThemingDirectory, "Palettes"), "*.xaml"))
            Assert.Equal(expected, XamlPaletteReader.Read(file).Keys.Order().ToList());
    }

    [Theory]
    [InlineData("Brush.Surface.Window", "#101012")]
    [InlineData("Brush.Surface.Panel", "#18181B")]
    [InlineData("Brush.Surface.Input", "#202024")]
    [InlineData("Brush.Surface.Hover", "#242429")]
    [InlineData("Brush.Surface.Overlay", "#27272A")]
    [InlineData("Brush.Border.Subtle", "#2C2C32")]
    [InlineData("Brush.Border.Default", "#2E2E33")]
    [InlineData("Brush.Border.Control", "#6E6E78")]
    [InlineData("Brush.Text.Primary", "#F5F5F6")]
    [InlineData("Brush.Text.Secondary", "#B4B4BC")]
    [InlineData("Brush.Text.Muted", "#9A9AA3")]
    [InlineData("Brush.Accent", "#F7531E")]
    [InlineData("Color.Flame.Start", "#E5162B")]
    [InlineData("Color.Flame.Mid", "#F7531E")]
    [InlineData("Color.Flame.End", "#FFB800")]
    public void ForgePalette_UsesTheSpecifiedColours(string key, string colour) =>
        Assert.Equal(Rgba.Parse(colour), XamlPaletteReader.Read(ThemingFiles.Palette(AppTheme.Forge)).Colour(key));

    [Theory]
    [InlineData("Brush.Surface.Window", "#F2F2F3")]
    [InlineData("Brush.Surface.Panel", "#FFFFFF")]
    [InlineData("Brush.Text.Primary", "#0A0A0B")]
    [InlineData("Brush.Text.Secondary", "#5C5C63")]
    [InlineData("Color.Flame.Start", "#E5162B")]
    [InlineData("Color.Flame.Mid", "#F7531E")]
    [InlineData("Color.Flame.End", "#FFB800")]
    public void IgnitionPalette_UsesTheSpecifiedColours(string key, string colour) =>
        Assert.Equal(Rgba.Parse(colour), XamlPaletteReader.Read(ThemingFiles.Palette(AppTheme.Ignition)).Colour(key));

    [Fact]
    public void ForgeAndIgnition_LeadDefaultThemesGroup_AndForgeIsDefault()
    {
        Assert.Equal(AppTheme.Forge, ThemeChoice.All[0].Value);
        Assert.Equal(AppTheme.Ignition, ThemeChoice.All[1].Value);
        Assert.Equal("Default themes", ThemeChoice.All[0].Group);
        Assert.Equal("Default themes", ThemeChoice.All[1].Group);
        Assert.Equal(AppTheme.Forge, ThemeService.Default);
    }

    [Fact]
    public void TheTokenFile_RejectsWhatItCannotUse()
    {
        const string metrics = "\"metrics\": []";
        const string seeds = "\"seeds\": { \"canvas\": \"#000000\", \"panel\": \"#111111\", \"elevated\": \"#222222\", \"border\": \"#333333\", \"text\": \"#EEEEEE\", \"muted\": \"#999999\", \"accent\": \"#3366FF\" }";

        string Theme(string extra = "", string name = "T", string kind = "dark", string seedsText = seeds) =>
            $"{{ {metrics}, \"themes\": [ {{ \"name\": \"{name}\", \"kind\": \"{kind}\", {seedsText}{extra} }} ] }}";

        Assert.Single(TokenFile.Parse(Theme()).Themes);
        Assert.Throws<FormatException>(() => TokenFile.Parse(Theme(kind: "grey")));
        Assert.Throws<FormatException>(() => TokenFile.Parse(Theme(seedsText: seeds.Replace("\"muted\": \"#999999\", ", string.Empty))));
        Assert.Throws<FormatException>(() => TokenFile.Parse(Theme(", \"overrides\": { \"Brush.No.Such\": \"#FFFFFF\" }")));
        Assert.Throws<FormatException>(() => TokenFile.Parse(Theme(", \"overrides\": { \"Brush.Accent\": \"blue\" }")));
        Assert.Throws<FormatException>(() => TokenFile.Parse(Theme(", \"overrides\": { \"Opacity.Shadow\": \"0.4\" }")));
        Assert.Throws<FormatException>(() => TokenFile.Parse(
            $"{{ {metrics}, \"themes\": [ {{ \"name\": \"T\", \"kind\": \"dark\", {seeds} }}, {{ \"name\": \"t\", \"kind\": \"dark\", {seeds} }} ] }}"));
    }
}
