using System.IO;
using System.Windows;
using System.Windows.Media;
using FireStudio.App.Tests.Support;

namespace FireStudio.App.Tests.Theming;

// The bundled fonts must load from the app's resources with the right weights; if they did not,
// WPF would quietly fall back to Segoe UI or Consolas.
public class TypographyTests
{
    private static ResourceDictionary Typography() =>
        new() { Source = new Uri("/FireStudio;component/Theming/Typography.xaml", UriKind.Relative) };

    private static string FileFor(ResourceDictionary typography, string key, FontWeight weight)
    {
        var family = Assert.IsType<FontFamily>(typography[key]);
        var typeface = new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal);
        Assert.True(typeface.TryGetGlyphTypeface(out var glyphs), $"{key} {weight} did not resolve to a font file");
        return Path.GetFileName(glyphs.FontUri.LocalPath);
    }

    [Theory]
    [InlineData("Font.UI", 400, "Inter-Regular.ttf")]
    [InlineData("Font.UI", 500, "Inter-Medium.ttf")]
    [InlineData("Font.UI", 600, "Inter-SemiBold.ttf")]
    [InlineData("Font.Display", 500, "InterDisplay-Medium.ttf")]
    [InlineData("Font.Display", 600, "InterDisplay-SemiBold.ttf")]
    [InlineData("Font.Code", 400, "JetBrainsMono-Regular.ttf")]
    public void FontTokens_LoadTheBundledFiles(string key, int weight, string expectedFile) => Sta.Run(() =>
    {
        var file = FileFor(Typography(), key, FontWeight.FromOpenTypeWeight(weight));

        Assert.Equal(expectedFile, file, ignoreCase: true);
    });
}
