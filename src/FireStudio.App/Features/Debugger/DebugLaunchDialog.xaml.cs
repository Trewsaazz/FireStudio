using System.Windows;

namespace FireStudio.App.Features.Debugger;

public partial class DebugLaunchDialog : Window
{
    public DebugLaunchDialog(DebugLaunchViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void OnStart(object sender, RoutedEventArgs e) => DialogResult = true;
}
