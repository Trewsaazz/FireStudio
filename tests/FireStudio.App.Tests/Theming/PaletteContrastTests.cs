using FireStudio.App.Theming;
using FireStudio.DesignTokens;

namespace FireStudio.App.Tests.Theming;

// Every palette is held to the same WCAG AA rules (FireStudio.DesignTokens.ContrastRules, listed in docs/theme.md,
// section 4): text 4.5:1, marks and outlines 3:1, a floor for disabled text, and the colours that must tell
// things apart (syntax roles; the accent against error, warning and the rest). A failure names the theme, the
// pair and the ratio. The palettes are read from the committed XAML, so this tests what WPF will load.
public class PaletteContrastTests
{
    public static readonly TheoryData<AppTheme> Themes = [.. Enum.GetValues<AppTheme>()];

    [Theory]
    [MemberData(nameof(Themes))]
    public void Palette_MeetsTheContrastRules(AppTheme theme)
    {
        var failures = ContrastRules.Check(theme.ToString(), XamlPaletteReader.Read(ThemingFiles.Palette(theme))).ToList();

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    // The accent is the theme's identity: it is used as written in design-tokens.json, never adjusted to pass a
    // rule (the foreground on it, the text and mark shades beside it, are what adapt).
    [Theory]
    [MemberData(nameof(Themes))]
    public void Accent_IsTheOneInTheTokenFile(AppTheme theme)
    {
        var definition = TokenFile.Load(ThemingFiles.TokenFile)
            .Themes.Single(t => t.Name == theme.ToString());

        Assert.Equal(definition.Seeds.Accent, XamlPaletteReader.Read(ThemingFiles.Palette(theme)).Colour("Brush.Accent"));
    }
}
