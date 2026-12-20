using System.Windows;

namespace FireStudio.App.Features.ObjectEditor;

public partial class ObjectHistoryDialog : Window
{
    public ObjectHistoryDialog(ObjectHistoryViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void OnRestoreClick(object sender, RoutedEventArgs e) => Close();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
