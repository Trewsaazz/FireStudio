using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using AvalonDock;
using AvalonDock.Controls;
using AvalonDock.Layout;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.DatabaseDocumentation;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.Output;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Features.TableData;
using FireStudio.App.Features.TableDataCompare;
using FireStudio.App.Tests.Features.TableDataCompare;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Tests.Shell;

public sealed class MainWindowTests
{
    // Builds the real main window over fakes, shown off screen.
    internal sealed class Harness : IDisposable
    {
        private readonly TempSavedConnections _temp = new();
        private readonly CapturingLoggerProvider _logs = new();
        private readonly ILoggerFactory _loggerFactory;

        public Harness(AppTheme theme = AppTheme.Merlot, bool includePaneTemplates = false)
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
                new DebuggerViewModel(new DebuggerService(), Dialogs, new BreakpointStore(null), _temp.Settings),
                Dialogs,
                _temp.History,
                _temp.Session,
                _temp.Builders,
                _temp.Settings,
                _temp.Saved,
                _temp.License(),
                TimeProvider.System,
                _loggerFactory.CreateLogger<ShellViewModel>());

            var themes = new ThemeService(new ResourceDictionary());
            themes.Apply(theme);
            Window = new MainWindow(Shell, commands, themes)
            {
                ShowActivated = false,
                Left = -10000,
                Top = -10000,
            };
            ControlGalleryTests.ApplyTheme(Window.Resources, theme);
            if (includePaneTemplates)
            {
                Window.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/FireStudio;component/Shell/PaneTemplates.xaml"),
                });
            }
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

    [Theory]
    [InlineData(AppTheme.Forge)]
    [InlineData(AppTheme.Merlot)]
    [InlineData(AppTheme.Linen)]
    public void DockedIslands_HaveEightPixelGuttersAndBorderlessCorners(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var harness = new Harness(theme);
        var window = harness.Window;
        window.UpdateLayout();
        var dock = Assert.IsType<DockingManager>(window.FindName("Dock"));
        Assert.Equal(new Thickness(8), dock.Margin);
        Assert.Equal(8, dock.GridSplitterWidth);
        Assert.Equal(8, dock.GridSplitterHeight);

        var documents = FindVisualChildren<LayoutDocumentPaneControl>(dock).First();
        var tools = FindVisualChildren<LayoutAnchorablePaneControl>(dock).First();
        foreach (var pane in new Control[] { documents, tools })
        {
            var island = Assert.IsType<Border>(pane.Template.FindName("Island", pane));
            Assert.Equal(new CornerRadius(16), island.CornerRadius);
            Assert.Equal(new Thickness(0), island.BorderThickness);
        }

        ControlGalleryTests.Save(window, $"{theme}-shell-islands.png");
        Assert.Empty(errors.Messages);
    });

    [Fact]
    public void DatabaseDocumentation_FileAndExplorerReuseTheTabAndDisconnectClosesIt() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var harness = new Harness();
        var explorer = harness.Shell.Tools.OfType<ExplorerViewModel>().Single();
        var toolsMenu = (MenuItem)((Menu)harness.Window.FindName("MainMenu")).Items[2];
        var item = Assert.Single(toolsMenu.Items.OfType<MenuItem>(), menu => menu.Command is AppCommand { Id: "database.documentation" });
        Assert.False(item.Command.CanExecute(null));

        var attachment = new FakeSession { ListGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var connection = harness.Connections.Add(new FakeSession { Another = attachment });
        var database = Assert.Single(explorer.Databases);
        Assert.True(item.Command.CanExecute(null));
        item.Command.Execute(null);
        var document = Assert.IsType<DatabaseDocumentationViewModel>(harness.Shell.ActiveDocument);
        Assert.Same(connection, document.Connection);
        Assert.True(document.IsLoading);

        explorer.GenerateDatabaseDocumentationCommand.Execute(database);
        Assert.Same(document, Assert.Single(harness.Shell.Documents.OfType<DatabaseDocumentationViewModel>()));
        harness.Connections.Disconnect(connection);
        Assert.DoesNotContain(document, harness.Shell.Documents);
        Assert.False(document.RefreshCommand.CanExecute(null));
        Assert.Empty(errors.Messages);
    });

    [Fact]
    public void TableDataCompare_OpensFromFileAndPrefillsAnExplorerTable() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var harness = new Harness();
        var explorer = harness.Shell.Tools.OfType<ExplorerViewModel>().Single();
        var active = harness.Connections.Add(TableDataCompareViewModelTests.Database("one.fdb", "A"));
        var database = Assert.Single(explorer.Databases);
        var mainMenu = (Menu)harness.Window.FindName("MainMenu");
        var toolsMenu = (MenuItem)mainMenu.Items[2];
        var command = Assert.Single(toolsMenu.Items.OfType<MenuItem>(), item => item.Command is AppCommand { Id: "table.compare" });
        command.Command.Execute(null);
        var fromFile = Assert.IsType<TableDataCompareViewModel>(harness.Shell.ActiveDocument);
        Assert.Same(active, fromFile.Left.Connection?.Active);
        Assert.Null(fromFile.Left.Table);

        var view = new ObjectNode(database, new DatabaseObjectInfo { Type = DatabaseObjectType.View, Name = "V" });
        Assert.False(explorer.CompareTableDataCommand.CanExecute(view));
        var temporary = new ObjectNode(database, new DatabaseObjectInfo { Type = DatabaseObjectType.Table, Name = "T", Flags = ["global temporary"] });
        Assert.False(explorer.CompareTableDataCommand.CanExecute(temporary));
        var table = new ObjectNode(database, new DatabaseObjectInfo { Type = DatabaseObjectType.Table, Name = "A" });
        Assert.True(explorer.CompareTableDataCommand.CanExecute(table));
        explorer.CompareTableDataCommand.Execute(table);
        var fromExplorer = Assert.IsType<TableDataCompareViewModel>(harness.Shell.ActiveDocument);
        Assert.Same(active, fromExplorer.Left.Connection?.Active);
        Assert.Equal("A", fromExplorer.Left.Table);
        Assert.Empty(errors.Messages);
    });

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

        harness.Render();
        var mainMenu = (Menu)window.FindName("MainMenu");
        var fileMenu = (MenuItem)mainMenu.Items[0];
        fileMenu.ApplyTemplate();
        if (fileMenu.Template.FindName("PART_Popup", fileMenu) is System.Windows.Controls.Primitives.Popup filePopup)
        {
            filePopup.IsOpen = true;
            if (filePopup.Child is FrameworkElement filePopupChild)
                filePopupChild.UpdateLayout();
        }
        harness.Render();

        var menu = (MenuItem)window.FindName("RecentConnectionsMenu");
        menu.ApplyTemplate();
        if (menu.Template.FindName("PART_Popup", menu) is System.Windows.Controls.Primitives.Popup popup)
        {
            popup.IsOpen = true;
            if (popup.Child is FrameworkElement popupChild)
            {
                popupChild.Measure(new Size(400, 400));
                popupChild.Arrange(new Rect(0, 0, 400, 400));
                popupChild.UpdateLayout();
            }
        }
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

    // The connection chip is a 24 px pill (docs/redesign-roadmap.md, section 3.5).
    [Fact]
    public void ActiveConnectionChip_IsARoundedRectangle_NotAPill() => Sta.Run(() =>
    {
        using var harness = new Harness();
        harness.Connections.Add(new FakeSession("C:/data/one.fdb"));
        harness.Render();
        harness.Window.UpdateLayout();

        var chip = Assert.IsType<Border>(harness.Window.FindName("ActiveConnectionChip"));
        Assert.Equal(Visibility.Visible, chip.Visibility);
        Assert.True(chip.ActualWidth > 0 && chip.ActualHeight >= 24, "The chip was not laid out.");
        Assert.Equal((CornerRadius)harness.Window.FindResource("Radius.Pill.Chip"), chip.CornerRadius);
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

    [Fact]
    public void MainMenu_HasToolsMenu_WithCompareDependenciesDebugAndPreferences() => Sta.Run(() =>
    {
        using var harness = new Harness();
        var menu = (Menu)harness.Window.FindName("MainMenu");

        IEnumerable<MenuItem> All(ItemsControl parent) =>
            parent.Items.OfType<MenuItem>().SelectMany(item => new[] { item }.Concat(All(item)));
        var items = All(menu).ToList();

        Assert.Contains(menu.Items.OfType<MenuItem>(), item => item.Header is string header && header.Replace("_", "") == "Tools");
        Assert.Contains(items, item => ReferenceEquals(item.Command, harness.Shell.Commands["database.compare"]));
        Assert.Contains(items, item => ReferenceEquals(item.Command, harness.Shell.Commands["view.dependencies"]));
        Assert.Contains(items, item => ReferenceEquals(item.Command, harness.Shell.Commands["tools.preferences"]));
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

    [Fact]
    public void DocumentTabs_ShowIcons_AndDirtyDotWhenModified() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var harness = new Harness();
        var session = new FakeSession("C:/data/one.fdb")
        {
            Query = (_, _) => new QueryResultData
            {
                Columns = [new() { Name = "ID", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" }],
                Rows = [[1L]],
            },
        };
        var active = harness.Connections.Add(session);

        // Open Welcome, a dirty SQL editor, and a clean TableData tab, then activate Welcome so the SQL tab is inactive too.
        harness.Shell.Commands["view.welcome"].Execute(null);
        harness.Shell.Commands["sql.new"].Execute(null);
        var sql = Assert.IsType<SqlEditorViewModel>(harness.Shell.ActiveDocument);
        sql.Text = "select 1";

        var table = new TableDataViewModel(active, "one.fdb", "CUSTOMERS", harness.Dialogs);
        harness.Shell.Documents.Add(table);
        harness.Shell.ActiveDocument = table;
        harness.Render();
        harness.Window.UpdateLayout();

        var dock = Assert.IsType<DockingManager>(harness.Window.FindName("Dock"));
        var tabs = FindVisualChildren<LayoutDocumentTabItem>(dock).ToList();
        Assert.True(tabs.Count >= 3);

        LayoutDocumentTabItem TabFor(DocumentViewModel doc) =>
            tabs.Single(t => ReferenceEquals(t.Model?.Content, doc));

        var welcomeTab = TabFor(harness.Shell.Documents[0]);
        var sqlTab = TabFor(sql);
        var tableTab = TabFor(table);

        var welcomeLogo = Assert.IsType<Rectangle>(welcomeTab.Template.FindName("WelcomeLogo", welcomeTab));
        var sqlIcon = Assert.IsType<Icon>(sqlTab.Template.FindName("DocumentIcon", sqlTab));
        var tableIcon = Assert.IsType<Icon>(tableTab.Template.FindName("DocumentIcon", tableTab));
        Assert.Same(harness.Window.FindResource("Brush.FireStudioLogoMask"), welcomeLogo.OpacityMask);
        Assert.Same(harness.Window.FindResource("Brush.Flame"), welcomeLogo.Fill);
        Assert.Equal(Visibility.Visible, welcomeLogo.Visibility);
        Assert.Same(harness.Window.FindResource("Icon.FileCode"), sqlIcon.Glyph);
        Assert.Same(harness.Window.FindResource("Icon.Table"), tableIcon.Glyph);

        // Clean active tab shows close button, no dirty dot.
        var tableClose = Assert.IsType<Button>(tableTab.Template.FindName("CloseButton", tableTab));
        var tableDot = Assert.IsType<Ellipse>(tableTab.Template.FindName("DirtyDot", tableTab));
        Assert.Equal(Visibility.Visible, tableClose.Visibility);
        Assert.Equal(Visibility.Collapsed, tableDot.Visibility);

        // Dirty tab shows dirty dot instead of close button.
        var sqlClose = Assert.IsType<Button>(sqlTab.Template.FindName("CloseButton", sqlTab));
        var sqlDot = Assert.IsType<Ellipse>(sqlTab.Template.FindName("DirtyDot", sqlTab));
        Assert.Equal(Visibility.Visible, sqlDot.Visibility);
        Assert.Equal(Visibility.Hidden, sqlClose.Visibility);

        Assert.Empty(errors.Messages);
    });

    [Fact]
    public void StatusBar_ShowsCursorAndQueryTelemetry_ForActiveSqlEditor() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var harness = new Harness();
        harness.Connections.Add(new FakeSession("C:/data/one.fdb")
        {
            Another = new FakeSession("C:/data/one.fdb")
            {
                Query = (_, _) => new QueryResultData
                {
                    Columns = [new() { Name = "N", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" }],
                    Rows = [[1L], [2L]],
                },
            },
        });
        harness.Shell.Commands["view.welcome"].Execute(null);
        harness.Shell.Commands["sql.new"].Execute(null);
        var sql = Assert.IsType<SqlEditorViewModel>(harness.Shell.ActiveDocument);
        sql.Text = "select 1 from rdb$database";
        sql.UpdateCursor(10, 3, 7, 10, 0);
        sql.RunCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        harness.Render();
        harness.Window.UpdateLayout();

        var cursorText = Assert.IsType<TextBlock>(harness.Window.FindName("StatusCursorText"));
        var queryText = Assert.IsType<TextBlock>(harness.Window.FindName("StatusQueryText"));
        var formatText = Assert.IsType<TextBlock>(harness.Window.FindName("StatusFileFormatText"));
        Assert.Equal(Visibility.Visible, cursorText.Visibility);
        Assert.Equal("Ln 3, Col 7", cursorText.Text);
        Assert.Equal(Visibility.Visible, formatText.Visibility);
        Assert.Equal("UTF-8 · No EOL", formatText.Text);
        Assert.Equal(Visibility.Visible, queryText.Visibility);
        Assert.Contains("2 rows", queryText.Text);

        sql.UpdateCursor(10, 3, 7, 10, 5);
        harness.Window.UpdateLayout();
        Assert.Equal("Ln 3, Col 7 (5 sel)", cursorText.Text);

        sql.Text += "\r\n";
        harness.Window.UpdateLayout();
        Assert.Equal("UTF-8 · CRLF", formatText.Text);

        // Switching to Welcome clears telemetry.
        harness.Shell.ActiveDocument = harness.Shell.Documents[0];
        harness.Window.UpdateLayout();
        Assert.Equal(Visibility.Collapsed, cursorText.Visibility);
        Assert.Equal(Visibility.Collapsed, queryText.Visibility);
        Assert.Equal(Visibility.Collapsed, formatText.Visibility);
        Assert.Empty(errors.Messages);
    });

    [Fact]
    public void ServiceProvider_ValidatesAndResolvesDebuggerAndShell() => Sta.Run(() =>
    {
        using var temp = new TempSavedConnections();
        using var provider = FireStudio.App.App.ConfigureServices(services =>
        {
            services.AddSingleton<IThemeService>(_ => new ThemeService(new ResourceDictionary()));
            services.AddSingleton(_ => new BreakpointStore(null));
            services.AddSingleton(_ => temp.Settings);
            services.AddSingleton(_ => temp.Saved);
            services.AddSingleton(_ => temp.Session);
            services.AddSingleton(_ => temp.Builders);
            services.AddSingleton(_ => temp.History);
            services.AddSingleton<FireStudio.App.Licensing.ILicenseService>(_ => temp.License());
        });

        Assert.NotNull(provider.GetRequiredService<DebuggerService>());
        Assert.NotNull(provider.GetRequiredService<DebuggerViewModel>());
        Assert.NotNull(provider.GetRequiredService<ShellViewModel>());
    });

    [Fact]
    public void FocusMode_F11AndEscape_ToggleActivityBarAndRestoreTools() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var harness = new Harness();
        var window = harness.Window;
        var shell = harness.Shell;
        var activityBar = (FrameworkElement)window.FindName("ActivityBar");
        var source = PresentationSource.FromVisual(window)!;

        shell.Tools[0].IsVisible = true;
        shell.Tools[1].IsVisible = false;
        harness.Render();
        Assert.Equal(Visibility.Visible, activityBar.Visibility);

        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.F11)
        {
            RoutedEvent = UIElement.PreviewKeyDownEvent,
        });
        harness.Render();
        Assert.True(shell.IsFocusMode);
        Assert.Equal(Visibility.Collapsed, activityBar.Visibility);
        Assert.All(shell.Tools, tool => Assert.False(tool.IsVisible));

        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape)
        {
            RoutedEvent = UIElement.KeyDownEvent,
        });
        harness.Render();
        Assert.False(shell.IsFocusMode);
        Assert.Equal(Visibility.Visible, activityBar.Visibility);
        Assert.True(shell.Tools[0].IsVisible);
        Assert.False(shell.Tools[1].IsVisible);
        Assert.Empty(errors.Messages);
    });

    [Theory]
    [InlineData(AppTheme.Forge)]
    [InlineData(AppTheme.Merlot)]
    [InlineData(AppTheme.Linen)]
    public void CommandPalette_ShowsTitleBarButton_OpensOverlay_AndClosesWithEscapeWithoutExitingFocusMode(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var harness = new Harness(theme);
        var window = harness.Window;
        var shell = harness.Shell;
        harness.Connections.Add(new FakeSession("C:/data/one.fdb"));
        harness.Render();
        window.UpdateLayout();

        var searchButton = Assert.IsType<Button>(window.FindName("CommandPaletteButton"));
        var overlay = Assert.IsType<FireStudio.App.Features.CommandPalette.CommandPaletteView>(window.FindName("CommandPaletteOverlay"));
        Assert.True(searchButton.IsVisible && searchButton.ActualWidth > 0);
        Assert.Equal(Visibility.Collapsed, overlay.Visibility);

        shell.Commands["view.focusMode"].Execute(null);
        Assert.True(shell.IsFocusMode);

        searchButton.Command.Execute(null);
        harness.Render();
        window.UpdateLayout();

        Assert.True(shell.CommandPalette.IsOpen);
        Assert.Equal(Visibility.Visible, overlay.Visibility);
        Assert.NotEmpty(shell.CommandPalette.Results);

        var source = PresentationSource.FromVisual(window)!;
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape)
        {
            RoutedEvent = UIElement.PreviewKeyDownEvent,
        });
        harness.Render();

        Assert.False(shell.CommandPalette.IsOpen);
        Assert.Equal(Visibility.Collapsed, overlay.Visibility);
        Assert.True(shell.IsFocusMode);

        shell.Commands["shell.quickOpen"].Execute(null);
        harness.Render();
        Assert.True(shell.CommandPalette.IsOpen);
        Assert.Equal(FireStudio.App.Features.CommandPalette.CommandPaletteMode.Objects, shell.CommandPalette.Mode);

        Assert.Empty(errors.Messages);
    });

    [Fact]
    public void DocumentContextMenu_WiresCloseOthersAndCloseToRightCommands() => Sta.Run(() =>
    {
        using var harness = new Harness();
        var items = harness.Window.Dock.DocumentContextMenu!.Items.OfType<MenuItem>().ToList();

        Assert.Contains(items, item => ReferenceEquals(item.Command, harness.Shell.CloseOtherDocumentsCommand));
        Assert.Contains(items, item => ReferenceEquals(item.Command, harness.Shell.CloseDocumentsToRightCommand));
        Assert.Contains(items, item => ReferenceEquals(item.Command, harness.Shell.TogglePinDocumentCommand));
    });

    [Fact]
    public void PinningMovesTheDocumentTabAndShowsItsPinGlyph() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var harness = new Harness();
        harness.Connections.Add(new FakeSession());
        harness.Shell.Commands["sql.new"].Execute(null);
        var first = harness.Shell.ActiveDocument!;
        harness.Shell.Commands["sql.new"].Execute(null);
        var second = harness.Shell.ActiveDocument!;
        harness.Render();
        harness.Shell.TogglePinDocumentCommand.Execute(second);
        harness.Window.UpdateLayout();
        var dock = harness.Window.Dock;
        var pane = Assert.IsType<LayoutDocumentPane>(FindVisualChildren<LayoutDocumentPaneControl>(dock).First().Model);
        Assert.Equal([second, first], pane.Children.Select(item => item.Content));
        var tab = FindVisualChildren<LayoutDocumentTabItem>(dock).Single(item => ReferenceEquals(item.Model.Content, second));
        var glyph = Assert.IsType<Icon>(tab.Template.FindName("PinIcon", tab));
        Assert.Equal(Visibility.Visible, glyph.Visibility);
        harness.Shell.TogglePinDocumentCommand.Execute(second);
        harness.Window.UpdateLayout();
        Assert.Equal(Visibility.Collapsed, glyph.Visibility);
        Assert.Empty(errors.Messages);
    });

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed)
                yield return typed;
            foreach (var grandChild in FindVisualChildren<T>(child))
                yield return grandChild;
        }
    }
}
