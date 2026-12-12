using System.Windows;

namespace FireStudio.App.Features.Metadata;

public partial class MetadataDialog : Window
{
    public MetadataDialog(MetadataViewModel preview)
    {
        InitializeComponent();
        DataContext = preview;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
