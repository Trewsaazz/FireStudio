using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.Preferences;

// Shows the real Preferences window: both pages bind cleanly, a change applies at once, Close closes.
public sealed class PreferencesDialogTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"firestudio-tests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void BothPages_Bind_AndAChangeAppliesWhileItIsOpen()
    {
        var store = new SettingsStore(Path.Combine(_directory, "settings.json"), NullLogger<SettingsStore>.Instance);

        var messages = Sta.Run(() =>
        {
            using var errors = new BindingErrors();
            var dialog = new PreferencesDialog(new PreferencesViewModel(store)) { ShowActivated = false, Left = -10000, Top = -10000 };
            dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(() =>
            {
                Assert.Equal(Visibility.Visible, ((FrameworkElement)dialog.FindName("AppearancePage")).Visibility);
                dialog.ShowPage(1);
                Assert.Equal(Visibility.Visible, ((FrameworkElement)dialog.FindName("EditorPage")).Visibility);
                Assert.Equal(Visibility.Collapsed, ((FrameworkElement)dialog.FindName("AppearancePage")).Visibility);

                ((ComboBox)dialog.FindName("FontSizeBox")).SelectedItem = 16;
                ((CheckBox)dialog.FindName("SuggestBox")).IsChecked = false;
                ((Button)dialog.FindName("CloseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }, DispatcherPriority.Background);

            // Fail rather than hang if the window never closes.
            var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            timeout.Tick += (_, _) => { timeout.Stop(); dialog.Close(); };
            timeout.Start();
            dialog.ShowDialog();
            timeout.Stop();
            return errors.Messages.ToList();
        });

        Assert.Empty(messages);
        Assert.Equal(16, store.Current.EditorFontSize);
        Assert.False(store.Current.SuggestCompletions);
    }
}
