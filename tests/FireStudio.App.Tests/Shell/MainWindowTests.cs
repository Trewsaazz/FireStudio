using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.Output;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Tests.Shell;

public sealed class MainWindowTests
{
    // Builds the real main window over fakes, shown off screen, in Merlot.
    private sealed class Harness : IDisposable
    {
        private readonly TempSavedConnections _temp = new();
        private readonly CapturingLoggerProvider _logs = new();
        private readonly ILoggerFactory _loggerFactory;

        public Harness()
        {
            _loggerFactory = _logs.CreateFactory();
            Connections = new ConnectionManager(_loggerFactory.CreateLogger<ConnectionManager>());
            Dialogs = new FakeDialogService();
            var commands = new CommandRegistry();
            var coordinator = TestData.Coordinator(Dialogs, Connections, _temp.Saved);
            var explorer = new ExplorerViewModel(Connections, _temp.Saved, coordinator);
            var output = new OutputViewModel();
            var dependencies = new DependenciesViewModel(Connections);
            var recent = _temp.CreateRecent(Connections);

            Shell = new ShellViewModel(
                commands,
                coordinator,
                Connections,
                recent,
                explorer,
                output,
                dependencies,
                Dialogs,
                _temp.History,
                _temp.Session,
                _temp.Builders,
                _temp.Settings,
                _temp.Saved,
                _temp.License(),
                TimeProvider.System,
                _loggerFactory.CreateLogger<ShellViewModel>());

            Window = new MainWindow(Shell, commands, new ThemeService(new ResourceDictionary()))
            {
                ShowActivated = false,
                Left = -10000,
                Top = -10000,
            };
            ControlGalleryTests.ApplyTheme(Window.Resources, AppTheme.Merlot);
            Window.Show();
        }

        public ConnectionManager Connections { get; }

        public FakeDialogService Dialogs { get; }

        public ShellViewModel Shell { get; }

        public MainWindow Window { get; }

        public void Render() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Render);

        public void Dispose()
        {
            Window.Close();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            _loggerFactory.Dispose();
            _logs.Dispose();
            _temp.Dispose();
        }
    }

    [Fact]
    public void RecentConnectionsMenu_HandlesMultipleAndUpdatedEntriesWithoutLogicalChildErrors() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var harness = new Harness();
        var window = harness.Window;
        var connections = harness.Connections;

        // Record multiple entries, then re-record an earlier one (Remove + Insert(0))
        // which previously threw "Specified element is already the logical child of another element".
        var first = connections.Add(new FakeSession("C:/data/one.fdb"));
        connections.Add(new FakeSession("C:/data/two.fdb"));
        connections.Disconnect(first);
        connections.Add(new FakeSession("C:/data/one.fdb"));

        var mainMenu = (Menu)window.FindName("MainMenu");
        var fileMenu = (MenuItem)mainMenu.Items[0];
        fileMenu.IsSubmenuOpen = true;
        harness.Render();

        var menu = (MenuItem)window.FindName("RecentConnectionsMenu");
        menu.IsSubmenuOpen = true;
        harness.Render();
        menu.UpdateLayout();

        Assert.Equal(2, menu.Items.Count);
        var containers = Enumerable.Range(0, menu.Items.Count)
            .Select(i => Assert.IsType<MenuItem>(menu.ItemContainerGenerator.ContainerFromIndex(i)))
            .ToList();

        foreach (var container in containers)
        {
            Assert.IsType<RecentConnection>(container.Header);
            Assert.Same(harness.Shell.OpenRecentCommand, container.Command);
            Assert.Same(container.Header, container.CommandParameter);
        }

        menu.IsSubmenuOpen = false;
        fileMenu.IsSubmenuOpen = false;
        Assert.Empty(errors.Messages);
    });

    // Known bug #10: the connection chip was a pill, which WPF draws as an ellipse on a wide, short border.
    // It is a rounded rectangle with the app's 6 px control corners.
    [Fact]
    public void ActiveConnectionChip_IsARoundedRectangle_NotAPill() => Sta.Run(() =>
    {
        using var harness = new Harness();
        harness.Connections.Add(new FakeSession("C:/data/one.fdb"));
        harness.Render();
        harness.Window.UpdateLayout();

        var chip = Assert.IsType<Border>(harness.Window.FindName("ActiveConnectionChip"));
        Assert.Equal(Visibility.Visible, chip.Visibility);
        Assert.True(chip.ActualWidth > 0 && chip.ActualHeight > 0, "The chip was not laid out.");
        Assert.Equal((CornerRadius)harness.Window.FindResource("Radius.Control"), chip.CornerRadius);
        Assert.True(chip.CornerRadius.TopLeft < chip.ActualHeight / 2, "The chip is drawn as a pill.");
    });
}
