using System.Windows;
using System.Windows.Controls;
using FireStudio.App.Resources;
using Microsoft.Win32;

namespace FireStudio.App.Features.Connect;

public partial class ConnectionSecurityEditor : UserControl
{
    private bool _changing;

    public ConnectionSecurityEditor()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            _changing = true;
            SshPasswordBox.Password = (DataContext as ConnectDialogViewModel)?.SshSecret ?? string.Empty;
            _changing = false;
        };
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (!_changing && DataContext is ConnectDialogViewModel model)
            model.SshSecret = SshPasswordBox.Password;
    }

    private void OnBrowseKey(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ConnectDialogViewModel model)
            return;
        var picker = new OpenFileDialog { Title = Strings.Connect_PrivateKeyBrowse, CheckFileExists = true };
        if (picker.ShowDialog(Window.GetWindow(this)) == true)
            model.SshKeyFile = picker.FileName;
    }
}
