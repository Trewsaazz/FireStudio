using System.Windows;

namespace FireStudio.App.Features.SqlEditor;

public partial class SqlTextCompareDialog : Window
{
    public SqlTextCompareDialog(SqlTextCompareViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
