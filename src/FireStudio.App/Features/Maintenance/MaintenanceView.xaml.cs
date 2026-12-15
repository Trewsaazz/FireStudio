using System.Windows;
using System.Windows.Controls;

namespace FireStudio.App.Features.Maintenance;

public partial class MaintenanceView : UserControl
{
    public MaintenanceView() => InitializeComponent();

    private void UpdatePassword(object sender, RoutedEventArgs args)
    {
        if (DataContext is MaintenanceViewModel model)
            model.SetPassword(ServerPassword.Password);
    }
}
