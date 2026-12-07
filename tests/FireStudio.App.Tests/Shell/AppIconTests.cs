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
    private static readonly string AppDirectory = Path.Combine(ThemeRulesTests.FindRepositoryRoot(), "src", "FireStudio.App");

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
