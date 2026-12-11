using System.Windows.Controls;
using System.Windows.Threading;
using FireStudio.App.Connections;
using FireStudio.App.Features.Connect;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features;

// Shows the real Connect dialog and connects through it, the way a click on Connect does.
public class ConnectDialogTests
{
    // Like a real connector, it completes later, on the UI thread's message loop.
    private sealed class SlowConnector : IDatabaseConnector
    {
        public async Task<IDatabaseSession> ConnectAsync(ConnectionSettings settings, CancellationToken cancellationToken = default)
        {
            await Task.Delay(50, cancellationToken);
            return new FakeSession(settings.Database, settings.Host);
        }

        public Task<IDatabaseSession> CreateDatabaseAsync(
            ConnectionSettings settings, int pageSize, string? defaultCharset, CancellationToken cancellationToken = default) =>
            ConnectAsync(settings, cancellationToken);
    }

    [Fact]
    public void Connecting_ClosesTheDialogWithTheSession() => Sta.Run(() =>
    {
        var viewModel = new ConnectDialogViewModel(new SlowConnector(), new FakeProtector())
        {
            IsLocal = true,
            Database = @"C:\data\employee.fdb",
            User = "SYSDBA",
        };
        var dialog = new ConnectDialog(viewModel) { ShowActivated = false, Left = -10000, Top = -10000 };
        dialog.Loaded += (_, _) => viewModel.ConnectCommand.Execute(null);

        // Fail rather than hang if the dialog never closes.
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        timeout.Tick += (_, _) => { timeout.Stop(); dialog.Close(); };
        timeout.Start();

        var result = dialog.ShowDialog();
        timeout.Stop();

        Assert.True(result);
        Assert.NotNull(viewModel.Session);
    });

    [Fact]
    public void Placeholders_SwitchWithMode_AndHideWhenPopulated() => Sta.Run(() =>
    {
        var viewModel = new ConnectDialogViewModel(new SlowConnector(), new FakeProtector());
        var dialog = new ConnectDialog(viewModel) { ShowActivated = false, Left = -10000, Top = -10000 };
        try
        {
            dialog.Show();
            dialog.UpdateLayout();

            var database = Assert.IsType<TextBox>(dialog.FindName("DatabaseBox"));
            var password = Assert.IsType<PasswordBox>(dialog.FindName("PasswordBox"));
            var role = Assert.IsType<TextBox>(dialog.FindName("RoleBox"));
            var connectionName = Assert.IsType<TextBox>(dialog.FindName("ConnectionNameBox"));

            Assert.Equal(Strings.Connect_DatabasePlaceholder, Placeholder.GetText(database));
            Assert.Equal(Strings.Connect_PasswordPlaceholder, Placeholder.GetText(password));
            Assert.Equal(Strings.Connect_RolePlaceholder, Placeholder.GetText(role));
            Assert.Equal(Strings.Connect_SaveAsPlaceholder, Placeholder.GetText(connectionName));
            Assert.True(Placeholder.GetIsVisible(database));
            Assert.True(Placeholder.GetIsVisible(password));

            viewModel.IsLocal = true;
            dialog.UpdateLayout();
            Assert.Equal(Strings.Connect_LocalDatabasePlaceholder, Placeholder.GetText(database));
            Assert.Equal(Strings.Connect_LocalPasswordPlaceholder, Placeholder.GetText(password));

            database.Text = @"C:\data\employee.fdb";
            Assert.False(Placeholder.GetIsVisible(database));
        }
        finally
        {
            dialog.Close();
        }
    });
}
