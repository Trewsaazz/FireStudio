using System.Windows;

namespace FireStudio.App.Features.Metadata;

public partial class MetadataDialog : Window
{
    private readonly Action<string> _copy;

    public MetadataDialog(MetadataViewModel preview) : this(preview, Clipboard.SetText) { }

    internal MetadataDialog(MetadataViewModel preview, Action<string> copy)
    {
        InitializeComponent();
        DataContext = preview;
        _copy = copy;
    }

    private void OnCopyObjectDdl(object sender, RoutedEventArgs e)
    {
        if (DataContext is MetadataViewModel preview)
            preview.CopyObjectDdl(_copy);
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
