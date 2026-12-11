using System.IO;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FireStudio.App.Features.BlobEditor;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.BlobEditor;

// Builds the real dialog, so XAML and binding mistakes fail here instead of in the app.
public class BlobEditorDialogTests
{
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
    public void Image_OpensOnItsPreview() => Sta.Run(() =>
    {
        var png = TinyPng();
        var dialog = new BlobEditorDialog(new BlobEditorViewModel(new FakeDialogService(), Binary, png, canEdit: true));

        var tabs = (TabControl)dialog.FindName("BinaryTabs");
        Assert.Same(dialog.FindName("ImageTab"), tabs.SelectedItem);
        var image = Assert.IsAssignableFrom<BitmapSource>(BytesToImageConverter.Instance.Convert(png, typeof(ImageSource), null, null!));
        Assert.Equal(2, image.PixelWidth);
    });

    [Fact]
    public void OtherBytes_OpenOnTheHexDump() => Sta.Run(() =>
    {
        var dialog = new BlobEditorDialog(new BlobEditorViewModel(new FakeDialogService(), Binary, new byte[] { 1, 2, 3 }, canEdit: false));

        var tabs = (TabControl)dialog.FindName("BinaryTabs");
        Assert.Same(dialog.FindName("HexTab"), tabs.SelectedItem);
    });

    [Fact]
    public void BrokenImage_ShowsNothingInsteadOfFailing() => Sta.Run(() =>
    {
        byte[] notReallyPng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0xFF, 0xFF];

        Assert.Null(BytesToImageConverter.Instance.Convert(notReallyPng, typeof(ImageSource), null, null!));
    });

    [Fact]
    public void Placeholders_ReflectNullAndEditableState() => Sta.Run(() =>
    {
        var textColumn = new ResultColumn { Name = "NOTES", TypeName = "BLOB SUB_TYPE TEXT", Kind = ResultColumnKind.Text, IsNullable = true };
        var viewModel = new BlobEditorViewModel(new FakeDialogService(), textColumn, null, canEdit: true);
        var dialog = new BlobEditorDialog(viewModel) { ShowActivated = false, Left = -10000, Top = -10000 };
        try
        {
            dialog.Show();
            dialog.UpdateLayout();
            var textEditor = Assert.IsType<TextBox>(dialog.FindName("TextEditor"));

            Assert.Equal(Strings.Blob_TextPlaceholderNull, Placeholder.GetText(textEditor));
            Assert.True(Placeholder.GetIsVisible(textEditor));

            textEditor.Text = "hello";
            Assert.False(Placeholder.GetIsVisible(textEditor));

            viewModel.SetNullCommand.Execute(null);
            dialog.UpdateLayout();
            Assert.Equal(Strings.Blob_TextPlaceholderNull, Placeholder.GetText(textEditor));
            Assert.True(Placeholder.GetIsVisible(textEditor));
        }
        finally
        {
            dialog.Close();
        }

        var binaryDialog = new BlobEditorDialog(new BlobEditorViewModel(new FakeDialogService(), Binary, null, canEdit: false))
        {
            ShowActivated = false,
            Left = -10000,
            Top = -10000,
        };
        try
        {
            binaryDialog.Show();
            binaryDialog.UpdateLayout();
            var hexEditor = Assert.IsType<TextBox>(binaryDialog.FindName("HexEditor"));
            Assert.Equal(Strings.Blob_Null, Placeholder.GetText(hexEditor));
            Assert.True(Placeholder.GetIsVisible(hexEditor));
        }
        finally
        {
            binaryDialog.Close();
        }
    });
}
