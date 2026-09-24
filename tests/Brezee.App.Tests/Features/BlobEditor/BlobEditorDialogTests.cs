using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Brezee.App.Features.BlobEditor;
using Brezee.App.Tests.Support;
using Brezee.Bridge;

namespace Brezee.App.Tests.Features.BlobEditor;

// Builds the real dialog, so XAML and binding mistakes fail here instead of in the app.
public class BlobEditorDialogTests
{
    private static void OnStaThread(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private static byte[] TinyPng()
    {
        var bitmap = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgr32, null, new byte[2 * 2 * 4], 2 * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static ResultColumn Binary => new() { Name = "PHOTO", TypeName = "BLOB SUB_TYPE BINARY", Kind = ResultColumnKind.Binary, IsNullable = true };

    [Fact]
    public void Image_OpensOnItsPreview() => OnStaThread(() =>
    {
        var png = TinyPng();
        var dialog = new BlobEditorDialog(new BlobEditorViewModel(new FakeDialogService(), Binary, png, canEdit: true));

        var tabs = (TabControl)dialog.FindName("BinaryTabs");
        Assert.Same(dialog.FindName("ImageTab"), tabs.SelectedItem);
        var image = Assert.IsAssignableFrom<BitmapSource>(BytesToImageConverter.Instance.Convert(png, typeof(ImageSource), null, null!));
        Assert.Equal(2, image.PixelWidth);
    });

    [Fact]
    public void OtherBytes_OpenOnTheHexDump() => OnStaThread(() =>
    {
        var dialog = new BlobEditorDialog(new BlobEditorViewModel(new FakeDialogService(), Binary, new byte[] { 1, 2, 3 }, canEdit: false));

        var tabs = (TabControl)dialog.FindName("BinaryTabs");
        Assert.Same(dialog.FindName("HexTab"), tabs.SelectedItem);
    });

    [Fact]
    public void BrokenImage_ShowsNothingInsteadOfFailing() => OnStaThread(() =>
    {
        byte[] notReallyPng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0xFF, 0xFF];

        Assert.Null(BytesToImageConverter.Instance.Convert(notReallyPng, typeof(ImageSource), null, null!));
    });
}
