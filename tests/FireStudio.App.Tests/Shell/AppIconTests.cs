using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;

namespace FireStudio.App.Tests.Shell;

// The app icon (known-bugs #6): the exe carries it for the taskbar, Task Manager and Explorer, and
// every window shows it through Window.Base. eng/generate-app-icon.ps1 makes it from the logo.
public class AppIconTests
{
    private static readonly string Root = ThemeRulesTests.FindRepositoryRoot();
    private static readonly string AppDirectory = Path.Combine(Root, "src", "FireStudio.App");

    private static readonly int[] Sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];

    [Fact]
    public void Exe_UsesTheAppIcon()
    {
        var project = XDocument.Load(Path.Combine(AppDirectory, "FireStudio.App.csproj"));
        var icon = Assert.Single(project.Descendants("ApplicationIcon")).Value;

        Assert.Equal(Path.Combine("Assets", "FireStudio.ico"), icon.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(Path.Combine(AppDirectory, icon)));
    }

    [Fact]
    public void Icon_HasEverySizeWindowsAsksFor_WithATransparentBackground() => Sta.Run(() =>
    {
        var decoder = BitmapDecoder.Create(new Uri(Path.Combine(AppDirectory, "Assets", "FireStudio.ico")),
            BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

        Assert.Equal(Sizes, decoder.Frames.Select(frame => frame.PixelWidth).Order());
        foreach (var frame in decoder.Frames)
        {
            Assert.Equal(frame.PixelWidth, frame.PixelHeight);
            var alpha = Alpha(frame);
            var size = frame.PixelWidth;

            // The logo's black background is gone, and the flame is there.
            Assert.Equal(0, alpha[0]);
            Assert.Equal(0, alpha[size - 1]);
            Assert.Equal(0, alpha[(size - 1) * size]);
            Assert.True(alpha.Count(a => a > 128) >= size, $"The {size} px icon is nearly empty.");
        }
    });

    [Fact]
    public void StoreAssetsHaveTheirManifestSizesAndTransparentCorners() => Sta.Run(() =>
    {
        var folder = Path.Combine(Root, "logos", "MicrosoftStore");
        var package = Path.Combine(folder, "Package");
        foreach (var (name, size) in new[] { ("Square44x44Logo", 44), ("Square150x150Logo", 150), ("StoreLogo", 50) })
        {
            CheckPng(Path.Combine(package, $"{name}.png"), size);
            foreach (var scale in new[] { 125, 150, 200, 250, 300, 400 })
                CheckPng(Path.Combine(package, $"{name}.scale-{scale}.png"), (int)Math.Round(size * scale / 100.0, MidpointRounding.AwayFromZero));
        }
        foreach (var size in new[] { 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256 })
            foreach (var suffix in new[] { "", "_altform-unplated", "_altform-lightunplated" })
                CheckPng(Path.Combine(package, $"Square44x44Logo.targetsize-{size}{suffix}.png"), size);
        CheckPng(Path.Combine(folder, "StoreListing-300x300.png"), 300);
        CheckPng(Path.Combine(folder, "StoreListing-150x150.png"), 150);
    });

    [Theory]
    [InlineData("PosterArt-720x1080.png", 720, 1080)]
    [InlineData("PosterArt-1440x2160.png", 1440, 2160)]
    [InlineData("BoxArt-1080x1080.png", 1080, 1080)]
    [InlineData("BoxArt-2160x2160.png", 2160, 2160)]
    public void StoreListingArtHasExactDimensionsAndOpaqueBackground(string name, int width, int height) => Sta.Run(() =>
    {
        var path = Path.Combine(Root, "logos", "MicrosoftStore", name);
        var frame = Assert.Single(BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames);
        Assert.Equal(width, frame.PixelWidth);
        Assert.Equal(height, frame.PixelHeight);
        var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var background = new byte[4];
        converted.CopyPixels(new Int32Rect(0, 0, 1, 1), background, 4, 0);
        Assert.Equal(new byte[] { 27, 23, 24, 255 }, background);
        var center = new byte[4];
        converted.CopyPixels(new Int32Rect(width / 2, height / 2, 1, 1), center, 4, 0);
        Assert.True(center[2] > 170, $"{name} is missing the filled flame.");
    });

    private static void CheckPng(string path, int size)
    {
        var frame = Assert.Single(BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames);
        Assert.Equal(size, frame.PixelWidth);
        Assert.Equal(size, frame.PixelHeight);
        var alpha = Alpha(frame);
        Assert.Equal(0, alpha[0]);
        Assert.Equal(0, alpha[^1]);
        Assert.True(alpha.Count(a => a > 128) > size * size / 5, $"{Path.GetFileName(path)} is missing the filled flame.");
    }

    [Fact]
    public void Windows_ShowTheAppIcon() => Sta.Run(() =>
    {
        var window = new Window();
        ControlGalleryTests.ApplyTheme(window.Resources, AppTheme.Merlot);
        window.SetResourceReference(FrameworkElement.StyleProperty, "Window.Base");

        var icon = Assert.IsAssignableFrom<BitmapFrame>(window.Icon);
        Assert.Contains(icon.Decoder.Frames, frame => frame.PixelWidth == 32);
        Assert.Contains(icon.Decoder.Frames, frame => frame.PixelWidth == 16);
    });

    private static byte[] Alpha(BitmapSource frame)
    {
        var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4];
        converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
        return pixels.Where((_, index) => index % 4 == 3).ToArray();
    }
}
