using System.Windows;
using System.Windows.Controls;

namespace FireStudio.App.Features.Security;

public partial class SecurityView : UserControl
{
    public SecurityView()
    {
        InitializeComponent();
        NewPassword.IsVisibleChanged += (_, _) =>
        {
            if (!NewPassword.IsVisible)
                NewPassword.Clear();
        };
    }

    private async void SaveAccount(object sender, RoutedEventArgs args)
    {
        if (DataContext is not SecurityViewModel { IsBusy: false } model)
            return;
        var password = NewPassword.Password;
        NewPassword.Clear();
        await model.SaveAccountAsync(password);
    }

    private void MembersVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is TabItem { Visibility: Visibility.Collapsed, IsSelected: true })
            SecurityTabs.SelectedIndex = 0;
    }
}
