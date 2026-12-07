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

    // Merlot and Linen are written with every colour they had as overrides. Only what a step deliberately
    // changed may differ from the files before design-tokens.json existed (docs/theme.md lists them).
    private static readonly Dictionary<string, string[]> DeliberateChanges = new()
    {
        // Comments just under AA on the current line's band (4.45:1 and 4.48:1).
        ["Merlot"] = ["Brush.Syntax.Comment"],
        ["Linen"] = ["Brush.Syntax.Comment"],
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
    public void Metrics_KeepEveryValueTheyHad()
    {
        static Dictionary<string, string> Values(string text) =>
            System.Text.RegularExpressions.Regex.Matches(text, "x:Key=\"(?<key>[^\"]+)\">(?<value>[^<]+)<")
                .ToDictionary(m => m.Groups["key"].Value, m => m.Groups["value"].Value);

        var before = Values(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Theming", "Fixtures", "Metrics.before-tokens.xaml")));
        var now = Values(File.ReadAllText(Path.Combine(ThemingDirectory, "Metrics.xaml")));

        Assert.NotEmpty(before);
        Assert.Equal(before.OrderBy(p => p.Key), now.OrderBy(p => p.Key));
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
