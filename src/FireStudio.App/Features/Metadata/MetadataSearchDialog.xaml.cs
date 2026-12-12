using System.Windows;

namespace FireStudio.App.Features.Metadata;

public partial class MetadataSearchDialog : Window
{
    public MetadataSearchDialog(MetadataSearchViewModel search)
    {
        InitializeComponent();
        DataContext = search;
        search.CloseRequested += OnCloseRequested;
        Closed += (_, _) => search.CloseRequested -= OnCloseRequested;
    }

    private void OnCloseRequested(object? sender, EventArgs e) => Close();

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
