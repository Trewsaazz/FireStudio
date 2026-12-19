using System.Windows;

namespace FireStudio.App.Features.DataTransfer;

public partial class DataPumpDialog : Window
{
    public DataPumpDialog(DataPumpViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
