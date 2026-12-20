using System.Windows;

namespace FireStudio.App.Features.SqlEditor;

public partial class ResultSetCompareDialog : Window
{
    public ResultSetCompareDialog(ResultSetCompareViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
