using System.Windows;
using System.Windows.Controls;
using FireStudio.App.Connections;
using FireStudio.App.Shell;

namespace FireStudio.App.Features.Welcome;

public partial class EmptyWorkspaceView : UserControl
{
    public EmptyWorkspaceView()
    {
        InitializeComponent();
    }

    private void OnRecentSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RecentDropdown.SelectedItem is RecentConnection recent && DataContext is ShellViewModel shell)
        {
            RecentDropdown.SelectedItem = null;
            shell.OpenRecentCommand.Execute(recent);
        }
    }

    private void OnTrialBannerClick(object sender, RoutedEventArgs e)
    {
        var open = LicensePanel.Visibility != Visibility.Visible;
        LicensePanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open)
            LicenseKeyBox.Focus();
    }
}
