using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;

namespace FireStudio.App.Tests.Theming;

// Resolve the real font file so these checks detect a quiet fallback to a Windows font.
public class TypographyTests
{
    [Theory]
    [InlineData("Font.UI", "GoogleSansFlex-Regular.ttf", 400)]
    [InlineData("Font.UI", "GoogleSansFlex-Medium.ttf", 500)]
    [InlineData("Font.UI", "GoogleSansFlex-SemiBold.ttf", 600)]
    [InlineData("Font.Display", "GoogleSansFlexDisplay-Medium.ttf", 500)]
    [InlineData("Font.Display", "GoogleSansFlexDisplay-SemiBold.ttf", 600)]
    [InlineData("Font.Code", "GoogleSansCode-Regular.ttf", 400)]
    public void BundledGoogleSansFlex_UsesTheRequestedStaticFace(string key, string file, int weight) => Sta.Run(() =>
    {
        var typeface = new Typeface(Font(key), FontStyles.Normal, FontWeight.FromOpenTypeWeight(weight), FontStretches.Normal);
        Assert.True(typeface.TryGetGlyphTypeface(out var face));
        Assert.Equal(file, Path.GetFileName(face.FontUri.LocalPath), ignoreCase: true);
        Assert.Equal(weight, face.Weight.ToOpenTypeWeight());
        Assert.Equal(StyleSimulations.None, face.StyleSimulations);
    });

    [Theory]
    [InlineData(AppInterfaceFont.Geist, "Geist-Regular.ttf", 400)]
    [InlineData(AppInterfaceFont.Geist, "Geist-Medium.ttf", 500)]
    [InlineData(AppInterfaceFont.Geist, "Geist-SemiBold.ttf", 600)]
    [InlineData(AppInterfaceFont.Inter, "Inter-Regular.ttf", 400)]
    [InlineData(AppInterfaceFont.Inter, "Inter-Medium.ttf", 500)]
    [InlineData(AppInterfaceFont.Inter, "Inter-SemiBold.ttf", 600)]
    [InlineData(AppInterfaceFont.Manrope, "Manrope-Regular.ttf", 400)]
    [InlineData(AppInterfaceFont.Manrope, "Manrope-Medium.ttf", 500)]
    [InlineData(AppInterfaceFont.Manrope, "Manrope-SemiBold.ttf", 600)]
    [InlineData(AppInterfaceFont.PlusJakartaSans, "PlusJakartaSans-Regular.ttf", 400)]
    [InlineData(AppInterfaceFont.PlusJakartaSans, "PlusJakartaSans-Medium.ttf", 500)]
    [InlineData(AppInterfaceFont.PlusJakartaSans, "PlusJakartaSans-SemiBold.ttf", 600)]
    [InlineData(AppInterfaceFont.Figtree, "Figtree-Regular.ttf", 400)]
    [InlineData(AppInterfaceFont.Figtree, "Figtree-Medium.ttf", 500)]
    [InlineData(AppInterfaceFont.Figtree, "Figtree-SemiBold.ttf", 600)]
    [InlineData(AppInterfaceFont.DmSans, "DMSans-Regular.ttf", 400)]
    [InlineData(AppInterfaceFont.DmSans, "DMSans-Medium.ttf", 500)]
    [InlineData(AppInterfaceFont.DmSans, "DMSans-SemiBold.ttf", 600)]
    [InlineData(AppInterfaceFont.IbmPlexSans, "IBMPlexSans-Regular.ttf", 400)]
    [InlineData(AppInterfaceFont.IbmPlexSans, "IBMPlexSans-Medium.ttf", 500)]
    [InlineData(AppInterfaceFont.IbmPlexSans, "IBMPlexSans-SemiBold.ttf", 600)]
    [InlineData(AppInterfaceFont.MonaSans, "MonaSans-Regular.ttf", 400)]
    [InlineData(AppInterfaceFont.MonaSans, "MonaSans-Medium.ttf", 500)]
    [InlineData(AppInterfaceFont.MonaSans, "MonaSans-SemiBold.ttf", 600)]
    [InlineData(AppInterfaceFont.InstrumentSans, "InstrumentSans-Regular.ttf", 400)]
    [InlineData(AppInterfaceFont.InstrumentSans, "InstrumentSans-Medium.ttf", 500)]
    [InlineData(AppInterfaceFont.InstrumentSans, "InstrumentSans-SemiBold.ttf", 600)]
    [InlineData(AppInterfaceFont.AtkinsonHyperlegibleNext, "AtkinsonHyperlegibleNext-Regular.ttf", 400)]
    [InlineData(AppInterfaceFont.AtkinsonHyperlegibleNext, "AtkinsonHyperlegibleNext-Medium.ttf", 500)]
    [InlineData(AppInterfaceFont.AtkinsonHyperlegibleNext, "AtkinsonHyperlegibleNext-SemiBold.ttf", 600)]
    public void BundledInterfaceFonts_UseTheRequestedStaticFace(AppInterfaceFont choice, string file, int weight) => Sta.Run(() =>
    {
        var host = new StackPanel();
        ControlGalleryTests.ApplyTheme(host.Resources, AppTheme.Forge);
        var defaults = new FireStudio.App.Features.Preferences.AppSettings();
        AppearanceSettings.Apply(defaults with { InterfaceFont = choice }, defaults, new StubThemes(), host.Resources);

        var typeface = new Typeface((FontFamily)host.Resources["Font.UI"], FontStyles.Normal, FontWeight.FromOpenTypeWeight(weight), FontStretches.Normal);
        Assert.True(typeface.TryGetGlyphTypeface(out var face));
        Assert.Equal(file, Path.GetFileName(face.FontUri.LocalPath), ignoreCase: true);
        Assert.Equal(weight, face.Weight.ToOpenTypeWeight());
        Assert.Equal(StyleSimulations.None, face.StyleSimulations);
    });

    [Theory]
    [InlineData(AppCodeFont.GoogleSansCode, "GoogleSansCode-Regular.ttf")]
    [InlineData(AppCodeFont.GeistMono, "GeistMono-Regular.ttf")]
    [InlineData(AppCodeFont.CascadiaCode, "CascadiaCode-Regular.ttf")]
    [InlineData(AppCodeFont.FiraCode, "FiraCode-Regular.ttf")]
    [InlineData(AppCodeFont.IbmPlexMono, "IBMPlexMono-Regular.ttf")]
    [InlineData(AppCodeFont.MonaspaceNeon, "MonaspaceNeon-Regular.otf")]
    [InlineData(AppCodeFont.CommitMono, "CommitMono-Regular.otf")]
    [InlineData(AppCodeFont.Iosevka, "Iosevka-Regular.ttf")]
    [InlineData(AppCodeFont.SourceCodePro, "SourceCodePro-Regular.ttf")]
    [InlineData(AppCodeFont.IntelOneMono, "IntelOneMono-Regular.ttf")]
    [InlineData(AppCodeFont.JetBrainsMono, "JetBrainsMono-Regular.ttf")]
    public void BundledCodeFonts_UseTheRequestedStaticFace(AppCodeFont choice, string file) => Sta.Run(() =>
    {
        var host = new StackPanel();
        ControlGalleryTests.ApplyTheme(host.Resources, AppTheme.Forge);
        var defaults = new FireStudio.App.Features.Preferences.AppSettings();
        AppearanceSettings.Apply(defaults with { CodeFont = choice }, defaults, new StubThemes(), host.Resources);

        var typeface = new Typeface((FontFamily)host.Resources["Font.Code"], FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        Assert.True(typeface.TryGetGlyphTypeface(out var face));
        Assert.Equal(file, Path.GetFileName(face.FontUri.LocalPath), ignoreCase: true);
        Assert.Equal(400, face.Weight.ToOpenTypeWeight());
        Assert.Equal(StyleSimulations.None, face.StyleSimulations);
    });

    [Theory]
    [InlineData("Font.UI", 400)]
    [InlineData("Font.Display", 500)]
    public void TabularFigures_HaveTheSameWidth(string key, int weight) => Sta.Run(() =>
    {
        var font = Font(key);
        double Width(string text, FontNumeralAlignment alignment)
        {
            var sample = new TextBlock { Text = text, FontFamily = font, FontSize = 20, FontWeight = FontWeight.FromOpenTypeWeight(weight) };
            Typography.SetNumeralAlignment(sample, alignment);
            sample.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return sample.DesiredSize.Width;
        }

        Assert.NotEqual(Width("1111", FontNumeralAlignment.Proportional), Width("8888", FontNumeralAlignment.Proportional));
        Assert.Equal(Width("1111", FontNumeralAlignment.Tabular), Width("8888", FontNumeralAlignment.Tabular), precision: 3);
    });

    [Fact]
    public void DocumentSectionTitles_OutrankGridHeaders() => Sta.Run(() =>
    {
        var title = new TextBlock();
        var header = new DataGridColumnHeader();
        var host = new StackPanel { Children = { title, header } };
        ControlGalleryTests.ApplyTheme(host.Resources, AppTheme.Forge);
        title.SetResourceReference(FrameworkElement.StyleProperty, "Text.Lead");
        host.Measure(new Size(300, 150));

        Assert.Equal(14, title.FontSize);
        Assert.Equal(FontWeights.Medium, title.FontWeight);
        Assert.Same(host.FindResource("Brush.Text.Primary"), title.Foreground);
        Assert.Equal(12, header.FontSize);
    });

    [Fact]
    public void ParagraphLineHeightIsOptIn() => Sta.Run(() =>
    {
        var paragraph = new TextBlock { Text = "First line\nSecond line" };
        var label = new TextBlock { Text = "Single line" };
        var host = new StackPanel { Children = { paragraph, label } };
        ControlGalleryTests.ApplyTheme(host.Resources, AppTheme.Forge);
        paragraph.SetResourceReference(FrameworkElement.StyleProperty, "Text.Paragraph");
        host.Measure(new Size(300, 150));
        Assert.Equal(1.4 * paragraph.FontSize, paragraph.LineHeight, precision: 3);
        Assert.Equal(TextWrapping.Wrap, paragraph.TextWrapping);
        Assert.True(double.IsNaN(label.LineHeight));
    });

    [Fact]
    public void CodeLigaturesChangeTheActualEditorGlyphsWithoutChangingText() => Sta.Run(() =>
    {
        const string text = "a >= b AND a != b";
        var editor = new FireStudio.App.Features.SqlEditor.SqlTextEditor { Text = text };
        var host = new Border { Child = editor };
        ControlGalleryTests.ApplyTheme(host.Resources, AppTheme.Forge);
        var defaults = new FireStudio.App.Features.Preferences.AppSettings();
        var selected = defaults with { CodeFont = AppCodeFont.FiraCode };
        AppearanceSettings.Apply(selected, defaults, new StubThemes(), host.Resources);
        host.Measure(new Size(500, 200));
        host.Arrange(new Rect(0, 0, 500, 200));
        host.UpdateLayout();
        ushort[] Glyphs()
        {
            var view = editor.TextArea.TextView;
            view.EnsureVisualLines();
            return view.VisualLines[0].TextLines.SelectMany(line => line.GetIndexedGlyphRuns())
                .SelectMany(run => run.GlyphRun.GlyphIndices).ToArray();
        }
        var without = Glyphs();
        var enabled = selected with { CodeLigatures = true };
        AppearanceSettings.Apply(enabled, selected, new StubThemes(), host.Resources);
        host.UpdateLayout();
        Assert.True(editor.CodeLigatures);
        Assert.False(without.SequenceEqual(Glyphs()));
        Assert.Equal(text, editor.Text);
        AppearanceSettings.Apply(selected, enabled, new StubThemes(), host.Resources);
        host.UpdateLayout();
        Assert.Equal(without, Glyphs());
    });

    private static FontFamily Font(string key) => (FontFamily)new ResourceDictionary
    {
        Source = new Uri("/FireStudio;component/Theming/Typography.xaml", UriKind.Relative),
    }[key];

    private sealed class StubThemes : IThemeService
    {
        public AppTheme Current => ThemeService.Default;
        public DockTheme DockTheme => throw new NotSupportedException();
        public event EventHandler? Changed { add { } remove { } }
        public void Apply(AppTheme theme, CustomThemeColors? custom = null) { }
    }
}
