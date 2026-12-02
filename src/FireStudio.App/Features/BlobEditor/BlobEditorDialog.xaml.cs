using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace FireStudio.App.Features.BlobEditor;

public partial class BlobEditorDialog : Window
{
    private readonly BlobEditorViewModel _viewModel;

    public BlobEditorDialog(BlobEditorViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        SelectPreferredTab();
    }

    // OK applies the value only if it changed; read-only, it just closes.
    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = _viewModel.IsEditable && _viewModel.IsChanged;

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BlobEditorViewModel.IsImage))
            SelectPreferredTab();
    }

    // Images open on their preview, anything else on the hex dump.
    private void SelectPreferredTab() => BinaryTabs.SelectedItem = _viewModel.IsImage ? ImageTab : HexTab;
}

// Decodes image bytes for display; null (nothing shown) if Windows can't decode them.
public sealed class BytesToImageConverter : IValueConverter
{
    public static BytesToImageConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not byte[] { Length: > 0 } bytes)
            return null;

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; // Decode now, so the stream can go.
            image.StreamSource = new MemoryStream(bytes, writable: false);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or InvalidOperationException or ArgumentException)
        {
            return null; // Looked like an image but isn't a valid one: the hex tab still shows it.
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
