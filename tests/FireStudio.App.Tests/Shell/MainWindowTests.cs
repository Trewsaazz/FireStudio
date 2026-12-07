using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.Output;
using FireStudio.App.Licensing;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Tests.Shell;

public sealed class MainWindowTests
{
    [Fact]
    public void RecentConnectionsMenu_HandlesMultipleAndUpdatedEntriesWithoutLogicalChildErrors() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var temp = new TempSavedConnections();
        using var logs = new CapturingLoggerProvider();
        using var loggerFactory = logs.CreateFactory();
        var connections = new ConnectionManager(loggerFactory.CreateLogger<ConnectionManager>());
        var commands = new CommandRegistry();
        var dialogs = new FakeDialogService();
        var coordinator = TestData.Coordinator(dialogs, connections, temp.Saved);
        var explorer = new ExplorerViewModel(connections, temp.Saved, coordinator);
        var output = new OutputViewModel();
        var dependencies = new DependenciesViewModel(connections);
        var recent = temp.CreateRecent(connections);

        var shell = new ShellViewModel(
            commands,
            coordinator,
            connections,
            recent,
            explorer,
            output,
            dependencies,
            dialogs,
            temp.History,
            temp.Session,
            temp.Builders,
            temp.Settings,
            temp.Saved,
            new LocalLicenseService(),
            TimeProvider.System,
            loggerFactory.CreateLogger<ShellViewModel>());

        var themes = new ThemeService(new ResourceDictionary());
        var window = new MainWindow(shell, commands, themes)
        {
            ShowActivated = false,
            Left = -10000,
            Top = -10000,
        };
        ControlGalleryTests.ApplyTheme(window.Resources, AppTheme.Merlot);

        try
        {
            window.Show();

            // Record multiple entries, then re-record an earlier one (Remove + Insert(0))
            // which previously threw "Specified element is already the logical child of another element".
            var first = connections.Add(new FakeSession("C:/data/one.fdb"));
            connections.Add(new FakeSession("C:/data/two.fdb"));
            connections.Disconnect(first);
            connections.Add(new FakeSession("C:/data/one.fdb"));

            var mainMenu = (Menu)window.FindName("MainMenu");
            var fileMenu = (MenuItem)mainMenu.Items[0];
            fileMenu.IsSubmenuOpen = true;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Render);

            var menu = (MenuItem)window.FindName("RecentConnectionsMenu");
            menu.IsSubmenuOpen = true;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Render);
            menu.UpdateLayout();

            Assert.Equal(2, menu.Items.Count);
            var containers = Enumerable.Range(0, menu.Items.Count)
                .Select(i => Assert.IsType<MenuItem>(menu.ItemContainerGenerator.ContainerFromIndex(i)))
                .ToList();

            foreach (var container in containers)
            {
                Assert.IsType<RecentConnection>(container.Header);
                Assert.Same(shell.OpenRecentCommand, container.Command);
                Assert.Same(container.Header, container.CommandParameter);
            }

            menu.IsSubmenuOpen = false;
            fileMenu.IsSubmenuOpen = false;
            Assert.Empty(errors.Messages);
        }
        finally
        {
            window.Close();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        }
    });
}
