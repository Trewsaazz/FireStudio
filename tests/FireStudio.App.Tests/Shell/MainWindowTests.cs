using System.Windows;
using System.Windows.Controls;
using System.Windows.Shell;
using System.Windows.Threading;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.Output;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;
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

    // Preferences is a gear at the foot of the activity bar, like VS Code's, not a menu entry: below the panel
    // toggles, a ghost-style icon button that runs the same command as Ctrl+, and says so in its tooltip.
    [Fact]
    public void PreferencesGear_SitsAtTheBottomOfTheActivityBar_AndOpensPreferences() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var harness = new Harness();
        var window = harness.Window;
        window.UpdateLayout();

        var bar = Assert.IsType<DockPanel>(window.FindName("ActivityBar"));
        var gear = Assert.IsType<Button>(window.FindName("PreferencesButton"));
        var toggles = Assert.IsType<ItemsControl>(window.FindName("PanelToggles"));
        Assert.True(gear.IsVisible && gear.ActualWidth > 0, "The gear was not laid out.");

        // At the bottom of the bar, in the same column as the panel toggles, below the last of them.
        var gearBounds = gear.TransformToAncestor(bar).TransformBounds(new Rect(gear.RenderSize));
        Assert.True(bar.ActualHeight - gearBounds.Bottom <= 12, $"The gear is not at the bottom of the activity bar: {gearBounds} in {bar.ActualHeight} px.");
        var lastToggle = Enumerable.Range(0, toggles.Items.Count)
            .Select(i => (FrameworkElement)toggles.ItemContainerGenerator.ContainerFromIndex(i))
            .Select(container => container.TransformToAncestor(bar).TransformBounds(new Rect(container.RenderSize)))
            .MaxBy(bounds => bounds.Bottom);
        Assert.True(toggles.Items.Count > 0);
        Assert.True(gearBounds.Top >= lastToggle.Bottom, "The gear overlaps the panel toggles.");
        Assert.Equal(36, gear.ActualWidth);
        Assert.Equal(36, gear.ActualHeight);

        // Its icon is the settings gear, and it says what it does and how to do it from the keyboard.
        var icon = Assert.IsType<Icon>(gear.Content);
        Assert.Same(window.FindResource("Icon.Settings"), icon.Glyph);
        Assert.Equal("Preferences (Ctrl+,)", gear.ToolTip);
        Assert.Equal("Preferences (Ctrl+,)", System.Windows.Automation.AutomationProperties.GetName(gear));

        // It runs the Preferences command.
        Assert.Same(harness.Shell.Commands["tools.preferences"], gear.Command);
        Assert.Empty(harness.Dialogs.PreferencesShown);
        var invoke = (System.Windows.Automation.Provider.IInvokeProvider)
            new System.Windows.Automation.Peers.ButtonAutomationPeer(gear).GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!;
        invoke.Invoke(); // automation clicks are queued on the dispatcher
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Assert.Single(harness.Dialogs.PreferencesShown);

        ControlGalleryTests.Save(window, "main-window-preferences-gear.png");
        Assert.Empty(errors.Messages);
    });

    // Preferences left the Tools menu, and Tools with it (it had no other item).
    [Fact]
    public void MainMenu_HasNoToolsMenu_AndNoPreferencesEntry() => Sta.Run(() =>
    {
        using var harness = new Harness();
        var menu = (Menu)harness.Window.FindName("MainMenu");

        IEnumerable<MenuItem> All(ItemsControl parent) =>
            parent.Items.OfType<MenuItem>().SelectMany(item => new[] { item }.Concat(All(item)));
        var items = All(menu).ToList();

        Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => item.Header is string header && header.Replace("_", "") == "Tools");
        Assert.DoesNotContain(items, item => ReferenceEquals(item.Command, harness.Shell.Commands["tools.preferences"]));
    });

    [Fact]
    public void QueryMenu_ContainsScriptCommands_WithoutBindingErrors() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var harness = new Harness();
        var menu = (Menu)harness.Window.FindName("MainMenu");
        var queryMenu = menu.Items.OfType<MenuItem>().ElementAt(1);
        queryMenu.IsSubmenuOpen = true;
        harness.Render();

        var boundCommands = queryMenu.Items.OfType<MenuItem>().Select(i => i.Command).ToList();
        Assert.Contains(harness.Shell.Commands["sql.run"], boundCommands);
        Assert.Contains(harness.Shell.Commands["sql.runScript"], boundCommands);
        Assert.Contains(harness.Shell.Commands["sql.runScriptFile"], boundCommands);
        Assert.Contains(harness.Shell.Commands["sql.runFromCaret"], boundCommands);
        Assert.Contains(harness.Shell.Commands["sql.continueScript"], boundCommands);
        Assert.Contains(harness.Shell.Commands["sql.format"], boundCommands);

        queryMenu.IsSubmenuOpen = false;
        Assert.Empty(errors.Messages);
    });

    [Fact]
    public void TaskbarItemInfo_MirrorsWindowProgressState_WhileScriptPausesAndCompletes() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var harness = new Harness();
        var editorSession = new FakeSession
        {
            Query = (sql, _) => sql.Contains("bad", StringComparison.Ordinal)
                ? throw new CoreException("Table unknown", CoreErrorKind.Database, [335544580L], -204, "42S02")
                : new QueryResultData { Columns = [], Rows = [] },
        };
        harness.Connections.Add(new FakeSession { Another = editorSession });
        harness.Shell.Commands["sql.new"].Execute(null);
        var editor = Assert.IsType<SqlEditorViewModel>(harness.Shell.ActiveDocument);
        editor.ScriptMode = ScriptMode.EachStatement;
        editor.ScriptOnError = ScriptOnError.Pause;
        editor.Text = "select 1;\nselect * from bad;";

        var taskbar = Assert.IsType<TaskbarItemInfo>(harness.Window.FindName("TaskbarProgress"));
        Assert.Equal(TaskbarItemProgressState.None, taskbar.ProgressState);

        var run = editor.RunScriptCommand.ExecuteAsync(null);
        while (!editor.IsPaused)
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

        Assert.Equal(TaskbarItemProgressState.Paused, taskbar.ProgressState);

        editor.SkipCommand.Execute(null);
        while (!run.IsCompleted)
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        run.GetAwaiter().GetResult();

        Assert.Equal(TaskbarItemProgressState.None, taskbar.ProgressState);
        Assert.Empty(errors.Messages);
    });
}
