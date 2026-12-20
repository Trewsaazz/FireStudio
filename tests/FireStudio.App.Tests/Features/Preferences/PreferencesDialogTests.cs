using System.IO;
using System.Windows;
using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FireStudio.App.Commands;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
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
            var dialog = new PreferencesDialog(FireStudio.App.Tests.Licensing.PreferencesFactory.Create(store)) { ShowActivated = false, Left = -10000, Top = -10000 };
            dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(() =>
            {
                Assert.Equal(Visibility.Visible, ((FrameworkElement)dialog.FindName("AppearancePage")).Visibility);
                ((ComboBox)dialog.FindName("InterfaceFontBox")).SelectedValue = AppInterfaceFont.Inter;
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
        Assert.Equal(AppInterfaceFont.Inter, store.Current.InterfaceFont);
        Assert.Equal(16, store.Current.EditorFontSize);
        Assert.False(store.Current.SuggestCompletions);
    }

    // Known bug #8: the Editor page was taller than the window and could not be scrolled, so the
    // lowest settings could not be reached.
    private static readonly string[] EditorSettings = ["CodeFontBox", "FontSizeBox", "CheckBox", "SuggestBox", "KeywordCaseBox"];

    [Fact]
    public void Appearance_CustomThemeEditorCanOpenApplyAndRestoreTheBuiltInPalette()
    {
        var store = NewStore();
        Sta.Run(() => Show(store, dialog =>
        {
            using var errors = new BindingErrors();
            dialog.ShowPage(0);
            dialog.UpdateLayout();
            var pages = Assert.IsType<ListBox>(dialog.FindName("Pages"));
            Assert.Equal(6, pages.Items.Count);
            var section = Assert.IsType<Border>(dialog.FindName("CustomThemeSection"));
            Assert.True(section.IsVisible);
            section.BringIntoView();
            dialog.UpdateLayout();
            var open = Assert.IsType<Button>(dialog.FindName("OpenCustomThemeButton"));
            dialog.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                var editor = Assert.Single(dialog.OwnedWindows.OfType<CustomThemeDialog>());
                try
                {
                    ControlGalleryTests.ApplyTheme(editor.Resources, AppTheme.Merlot);
                    var apply = Assert.IsType<Button>(editor.FindName("ApplyButton"));
                    Assert.True(apply.Command.CanExecute(null));
                    apply.Command.Execute(null);
                }
                finally { if (editor.IsVisible) editor.Close(); }
            });
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(store.Current.UseCustomTheme);
            dialog.ShowPage(1);
            Assert.False(section.IsVisible);
            dialog.ShowPage(0);
            Assert.True(section.IsVisible);
            var builtIn = Assert.IsType<Button>(dialog.FindName("UseBuiltInThemeButton"));
            Assert.True(builtIn.IsEnabled);
            builtIn.Command.Execute(null);
            Assert.False(store.Current.UseCustomTheme);
            Assert.Empty(errors.Messages);
        }));
    }

    [Fact]
    public void Appearance_ActiveCustomThemeControlsFitTheSmallWindow()
    {
        var store = NewStore();
        store.Update(settings => settings with { UseCustomTheme = true, CustomTheme = CustomThemeColors.Starter(isDark: true) });
        Sta.Run(() => Show(store, dialog =>
        {
            dialog.Width = dialog.MinWidth;
            dialog.Height = dialog.MinHeight;
            dialog.UpdateLayout();
            var scroller = Assert.IsType<ScrollViewer>(dialog.FindName("PageScroller"));
            foreach (var name in new[] { "OpenCustomThemeButton", "UseBuiltInThemeButton" })
            {
                var control = Assert.IsAssignableFrom<FrameworkElement>(dialog.FindName(name));
                control.BringIntoView();
                dialog.UpdateLayout();
                var bounds = control.TransformToAncestor(scroller).TransformBounds(new Rect(control.RenderSize));
                Assert.True(control.IsVisible && bounds.Top >= -0.5 && bounds.Bottom <= scroller.ActualHeight + 0.5
                    && bounds.Left >= -0.5 && bounds.Right <= scroller.ActualWidth + 0.5, $"{name} is clipped: {bounds}");
            }
        }));
    }

    [Fact]
    public void EditorPage_EverySettingCanBeReachedAndChanged()
    {
        var store = NewStore();

        Sta.Run(() => Show(store, dialog =>
        {
            dialog.ShowPage(1);
            var scroller = (ScrollViewer)dialog.FindName("PageScroller");

            foreach (var name in EditorSettings)
            {
                var setting = (FrameworkElement)dialog.FindName(name);
                setting.BringIntoView();
                dialog.UpdateLayout();

                var bounds = setting.TransformToAncestor(scroller).TransformBounds(new Rect(setting.RenderSize));
                Assert.True(bounds.Top >= -0.5 && bounds.Bottom <= scroller.ActualHeight + 0.5,
                    $"{name} is outside the visible page: {bounds} in a {scroller.ActualHeight} px viewport.");
                Assert.True(setting.IsEnabled && setting.IsVisible);
            }

            ((ComboBox)dialog.FindName("KeywordCaseBox")).SelectedIndex = 1;
            ((ComboBox)dialog.FindName("FontSizeBox")).SelectedItem = 18;
            ((CheckBox)dialog.FindName("SuggestBox")).IsChecked = false;
            ((CheckBox)dialog.FindName("ShowWhitespaceBox")).IsChecked = true;
        }));

        Assert.Equal(KeywordCase.Lower, store.Current.KeywordCase);
        Assert.Equal(18, store.Current.EditorFontSize);
        Assert.False(store.Current.SuggestCompletions);
        Assert.True(store.Current.EditorShowWhitespace);
    }

    // The Editor page fits the default window. The Appearance page grows with the number of themes, so it may
    // scroll, but every theme tile can be brought into the visible page.
    [Fact]
    public void EditorPageFits_AndEveryThemeTileCanBeReached() => Sta.Run(() => Show(NewStore(), dialog =>
    {
        var scroller = (ScrollViewer)dialog.FindName("PageScroller");

        dialog.ShowPage(1);
        dialog.UpdateLayout();
        Assert.Equal(0, scroller.ScrollableHeight);

        dialog.ShowPage(0);
        dialog.UpdateLayout();
        var tiles = (ListBox)dialog.FindName("ThemeTiles");
        foreach (var item in tiles.Items)
        {
            var tile = (FrameworkElement)tiles.ItemContainerGenerator.ContainerFromItem(item);
            tile.BringIntoView();
            dialog.UpdateLayout();
            var bounds = tile.TransformToAncestor(scroller).TransformBounds(new Rect(tile.RenderSize));
            Assert.True(bounds.Top >= -0.5 && bounds.Bottom <= scroller.ActualHeight + 0.5,
                $"{item} is outside the visible page: {bounds} in a {scroller.ActualHeight} px viewport.");
        }
    }));

    [Fact]
    public void SmallWindow_ScrollsEachPageFromItsTop() => Sta.Run(() => Show(NewStore(), dialog =>
    {
        dialog.Height = dialog.MinHeight;
        dialog.ShowPage(1);
        dialog.UpdateLayout();
        var scroller = (ScrollViewer)dialog.FindName("PageScroller");
        Assert.True(scroller.ScrollableHeight > 0, "The Editor page should scroll in the smallest window.");

        var keywordCase = (FrameworkElement)dialog.FindName("KeywordCaseBox");
        keywordCase.BringIntoView();
        dialog.UpdateLayout();
        Assert.True(scroller.VerticalOffset > 0);
        var bounds = keywordCase.TransformToAncestor(scroller).TransformBounds(new Rect(keywordCase.RenderSize));
        Assert.True(bounds.Bottom <= scroller.ActualHeight + 0.5);

        dialog.ShowPage(0);
        dialog.UpdateLayout();
        Assert.Equal(0, scroller.VerticalOffset);
    }));

    [Fact]
    public void ScriptsPage_BindsWithoutErrors_AndEverySettingCanBeReachedAndChanged()
    {
        var store = NewStore();

        var messages = Sta.Run(() =>
        {
            using var errors = new BindingErrors();
            Show(store, dialog =>
            {
                dialog.ShowPage(2);
                dialog.UpdateLayout();
                Assert.Equal(Visibility.Visible, ((FrameworkElement)dialog.FindName("ScriptsPage")).Visibility);
                var scroller = (ScrollViewer)dialog.FindName("PageScroller");

                string[] names =
                [
                    "ScriptModeBox", "ScriptIsolationBox", "ScriptOnErrorBox",
                    "ScriptIgnoreHarmlessBox", "ScriptAtEndBox", "ScriptCommitEveryBox", "ScriptRowsPerResultBox",
                ];
                foreach (var name in names)
                {
                    var setting = (FrameworkElement)dialog.FindName(name);
                    setting.BringIntoView();
                    dialog.UpdateLayout();
                    var bounds = setting.TransformToAncestor(scroller).TransformBounds(new Rect(setting.RenderSize));
                    Assert.True(bounds.Top >= -0.5 && bounds.Bottom <= scroller.ActualHeight + 0.5,
                        $"{name} is outside the visible page: {bounds} in a {scroller.ActualHeight} px viewport.");
                }

                ((ComboBox)dialog.FindName("ScriptModeBox")).SelectedIndex = 1; // OneTransaction
                ((ComboBox)dialog.FindName("ScriptOnErrorBox")).SelectedIndex = 2; // Continue
                ((CheckBox)dialog.FindName("ScriptIgnoreHarmlessBox")).IsChecked = false;
                ((TextBox)dialog.FindName("ScriptCommitEveryBox")).Text = "100";
                ((TextBox)dialog.FindName("ScriptRowsPerResultBox")).Text = "500";
            });
            return errors.Messages.ToList();
        });

        Assert.Empty(messages);
        Assert.Equal(ScriptMode.OneTransaction, store.Current.ScriptMode);
        Assert.Equal(ScriptOnError.Continue, store.Current.ScriptOnError);
        Assert.False(store.Current.ScriptIgnoreHarmlessErrors);
        Assert.Equal(100, store.Current.ScriptCommitEvery);
        Assert.Equal(500, store.Current.ScriptRowsPerResult);
    }

    [Fact]
    public void DebuggerPage_BindsWithoutErrors_AndEverySettingCanBeReachedAndChanged()
    {
        var store = NewStore();

        var messages = Sta.Run(() =>
        {
            using var errors = new BindingErrors();
            Show(store, dialog =>
            {
                dialog.ShowPage(3);
                dialog.UpdateLayout();
                Assert.Equal(Visibility.Visible, ((FrameworkElement)dialog.FindName("DebuggerPage")).Visibility);
                var scroller = (ScrollViewer)dialog.FindName("PageScroller");

                foreach (var name in new[] { "DebugContainAutonomousBox", "DebugBreakOnHandledBox", "DebugLockWaitBox", "DebugMaxValueLengthBox", "DebugMaxEventsBox" })
                {
                    var setting = (FrameworkElement)dialog.FindName(name);
                    setting.BringIntoView();
                    dialog.UpdateLayout();
                    var bounds = setting.TransformToAncestor(scroller).TransformBounds(new Rect(setting.RenderSize));
                    Assert.True(bounds.Top >= -0.5 && bounds.Bottom <= scroller.ActualHeight + 0.5,
                        $"{name} is outside the visible page: {bounds} in a {scroller.ActualHeight} px viewport.");
                }

                ((CheckBox)dialog.FindName("DebugContainAutonomousBox")).IsChecked = false;
                ((CheckBox)dialog.FindName("DebugBreakOnHandledBox")).IsChecked = true;
                ((TextBox)dialog.FindName("DebugLockWaitBox")).Text = "30";
                ((TextBox)dialog.FindName("DebugMaxValueLengthBox")).Text = "200";
                ((TextBox)dialog.FindName("DebugMaxEventsBox")).Text = "50000";
            });
            return errors.Messages.ToList();
        });

        Assert.Empty(messages);
        Assert.False(store.Current.DebugContainAutonomous);
        Assert.True(store.Current.DebugBreakOnHandled);
        Assert.Equal(30, store.Current.DebugLockWaitSeconds);
        Assert.Equal(200, store.Current.DebugMaxValueLength);
        Assert.Equal(50_000, store.Current.DebugMaxEvents);
    }

    // A number out of its range is not applied (the box keeps what was typed; the setting keeps its last good value).
    [Fact]
    public void DebuggerNumbers_OutOfRange_AreNotApplied()
    {
        var store = NewStore();
        var preferences = FireStudio.App.Tests.Licensing.PreferencesFactory.Create(store);
        preferences.DebugMaxValueLengthText = "5";
        preferences.DebugMaxEventsText = "99999999999";
        preferences.DebugLockWaitText = "-1";
        preferences.DebugT2BufferCapText = "5";
        preferences.DebugAutoStopIdleMinutesText = "2000";

        Assert.Equal(AppSettings.MaxDebugValueLength, store.Current.DebugMaxValueLength);
        Assert.Equal(2_000_000, store.Current.DebugMaxEvents);
        Assert.Equal(0, store.Current.DebugLockWaitSeconds);
        Assert.Equal(AppSettings.DefaultDebugT2BufferCap, store.Current.DebugT2BufferCap);
        Assert.Equal(AppSettings.DefaultDebugAutoStopIdleMinutes, store.Current.DebugAutoStopIdleMinutes);

        preferences.DebugMaxValueLengthText = "16";
        preferences.DebugT2BufferCapText = "200";
        preferences.DebugAutoStopIdleMinutesText = "15";
        Assert.Equal(16, store.Current.DebugMaxValueLength);
        Assert.Equal(200, store.Current.DebugT2BufferCap);
        Assert.Equal(15, store.Current.DebugAutoStopIdleMinutes);
    }

    // The theme picker: one tile per theme, listed under Dark and Light, each a swatch drawn from its own
    // palette; choosing a tile saves the theme (the view model applies it).
    [Fact]
    public void ThemePicker_ListsEveryTheme_InTwoGroups_AndChoosingOneSavesIt() => Sta.Run(() => Show(NewStore(), dialog =>
    {
        var tiles = (ListBox)dialog.FindName("ThemeTiles");
        dialog.UpdateLayout();

        Assert.Equal(Enum.GetValues<AppTheme>().Length, tiles.Items.Count);
        var groups = ((ICollectionView)tiles.Items).Groups!.Cast<CollectionViewGroup>().ToList();
        Assert.Equal(["Default themes", "Dark", "Light"], groups.Select(g => g.Name).ToArray());
        Assert.Equal([AppTheme.Forge, AppTheme.Ignition], groups[0].Items.Cast<ThemeChoice>().Select(c => c.Value).ToArray());
        Assert.All(groups[1].Items.Cast<ThemeChoice>(), choice => Assert.True(AppThemes.IsDark(choice.Value)));
        Assert.All(groups[2].Items.Cast<ThemeChoice>(), choice => Assert.False(AppThemes.IsDark(choice.Value)));

        // Every tile has drawn a swatch.
        var swatches = Descendants<ThemeSwatch>(tiles).ToList();
        Assert.Equal(tiles.Items.Count, swatches.Count);
        Assert.All(swatches, swatch => Assert.True(swatch.ActualWidth > 100 && swatch.ActualHeight > 40));

        // The current theme is the selected tile.
        Assert.Equal(ThemeService.Default, ((ThemeChoice)tiles.SelectedItem).Value);

        var other = tiles.Items.Cast<ThemeChoice>().First(choice => choice.Value != ThemeService.Default);
        tiles.SelectedItem = other;
        Assert.Equal(other.Value, ((PreferencesViewModel)dialog.DataContext).Theme.Value);

        ControlGalleryTests.Save(dialog, "preferences-appearance.png");
    }));

    [Fact]
    public void FollowWindowsThemeDisablesManualThemeControls()
    {
        var store = NewStore();
        var messages = Sta.Run(() =>
        {
            using var errors = new BindingErrors();
            Show(store, dialog =>
            {
                var follow = (CheckBox)dialog.FindName("FollowWindowsThemeBox");
                var themes = (ListBox)dialog.FindName("ThemeTiles");
                var custom = (FrameworkElement)dialog.FindName("CustomThemeSection");
                Assert.True(themes.IsEnabled);
                Assert.False(store.Current.FollowWindowsTheme);
                follow.IsChecked = true;
                Assert.True(store.Current.FollowWindowsTheme);
                Assert.False(themes.IsEnabled);
                Assert.False(custom.IsEnabled);
                follow.IsChecked = false;
                Assert.False(store.Current.FollowWindowsTheme);
                Assert.True(themes.IsEnabled);
                Assert.True(custom.IsEnabled);
            });
            return errors.Messages.ToList();
        });
        Assert.Empty(messages);
    }

    // Known bug #11: the page scrolled with its scrollbar but not with the mouse wheel over the theme tiles,
    // because the list's own ScrollViewer marked the wheel event as handled. The wheel over a tile, a swatch or
    // the gap between groups now reaches the page.
    [Fact]
    public void MouseWheel_OverTheThemeTiles_ScrollsThePage() => Sta.Run(() => Show(NewStore(), dialog =>
    {
        dialog.Height = dialog.MinHeight;
        dialog.ShowPage(0);
        dialog.UpdateLayout();
        var scroller = (ScrollViewer)dialog.FindName("PageScroller");
        Assert.True(scroller.ScrollableHeight > 0, "The Appearance page should scroll in the smallest window.");
        Assert.Equal(0, scroller.VerticalOffset);

        var tiles = (ListBox)dialog.FindName("ThemeTiles");
        var tile = (FrameworkElement)tiles.ItemContainerGenerator.ContainerFromIndex(0);
        var swatch = Descendants<ThemeSwatch>(tile).First();

        foreach (var origin in new FrameworkElement[] { tile, swatch, tiles })
        {
            var before = scroller.VerticalOffset;
            origin.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, -120)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = origin,
            });
            dialog.UpdateLayout(); // the offset is read back from the layout pass
            Assert.True(scroller.VerticalOffset > before, $"The wheel over {origin.GetType().Name} did not scroll the page.");
        }

        // And back up.
        var down = scroller.VerticalOffset;
        tile.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, 120)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = tile,
        });
        dialog.UpdateLayout();
        Assert.True(scroller.VerticalOffset < down);
    }));

    // The page scrolls, not the list: the tile list has no ScrollViewer of its own to swallow the wheel.
    [Fact]
    public void ThemeTiles_HaveNoScrollViewerOfTheirOwn() => Sta.Run(() => Show(NewStore(), dialog =>
    {
        dialog.UpdateLayout();
        var tiles = (ListBox)dialog.FindName("ThemeTiles");
        Assert.Empty(Descendants<ScrollViewer>(tiles));
    }));

    [Fact]
    public void ShortcutsPage_BindsCleanly_SwitchesPresets_AndResolvesConflicts()
    {
        var store = NewStore();

        var messages = Sta.Run(() =>
        {
            using var errors = new BindingErrors();
            Show(store, dialog =>
            {
                dialog.ShowPage(4);
                dialog.UpdateLayout();
                Assert.Equal(Visibility.Visible, ((FrameworkElement)dialog.FindName("ShortcutsPage")).Visibility);

                var presetBox = (ComboBox)dialog.FindName("KeymapPresetBox");
                presetBox.SelectedItem = ((PreferencesViewModel)dialog.DataContext).KeymapPresets.Single(p => p.Value == KeymapPreset.IbExpert);
                dialog.UpdateLayout();

                var filterBox = (TextBox)dialog.FindName("ShortcutFilterBox");
                filterBox.Text = "Format";
                dialog.UpdateLayout();

                var list = (ListBox)dialog.FindName("ShortcutList");
                Assert.Single(list.Items);
                list.SelectedIndex = 0;
                dialog.UpdateLayout();

                var preferences = (PreferencesViewModel)dialog.DataContext;
                preferences.CaptureShortcut(KeyGestures.Create(Key.S, ModifierKeys.Control));
                dialog.UpdateLayout();

                var conflictText = (TextBlock)dialog.FindName("ShortcutConflictText");
                Assert.Equal(Visibility.Visible, conflictText.Visibility);
                ((Button)dialog.FindName("ReplaceConflictButton")).Command.Execute(null);
                dialog.UpdateLayout();
            });
            return errors.Messages.ToList();
        });

        Assert.Empty(messages);
        Assert.Equal(KeymapPreset.IbExpert, store.Current.KeymapPreset);
        Assert.Equal("Ctrl+S", store.Current.KeymapOverrides["sql.format"]);
        Assert.Null(store.Current.KeymapOverrides["file.save"]);
    }

    [Fact]
    public void StartupBehavior_BindsCleanly_AndShowsSavedConnectionsOnlyForAutoReconnect()
    {
        var store = NewStore();
        using var temp = new TempSavedConnections();
        var dev = TestData.Saved("Dev", "C:/db/dev.fdb");
        temp.Saved.Add(dev);

        var messages = Sta.Run(() =>
        {
            using var errors = new BindingErrors();
            var vm = new PreferencesViewModel(store,
                new FireStudio.App.Features.Preferences.LicensePageViewModel(
                    new FireStudio.App.Tests.Licensing.FakeLicense(new FireStudio.App.Licensing.LicenseStatus(FireStudio.App.Licensing.LicenseState.Trial)), TimeProvider.System),
                new CommandRegistry(),
                temp.Saved);
            var dialog = new PreferencesDialog(vm) { ShowActivated = false, Left = -10000, Top = -10000 };
            ControlGalleryTests.ApplyTheme(dialog.Resources, AppTheme.Merlot);
            try
            {
                dialog.Show();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

                var startupBox = (ComboBox)dialog.FindName("StartupBehaviorBox");
                var autoPanel = (FrameworkElement)dialog.FindName("AutoReconnectPanel");
                Assert.Equal(Visibility.Collapsed, autoPanel.Visibility);

                startupBox.SelectedItem = vm.StartupBehaviors.Single(b => b.Value == StartupBehavior.AutoReconnectConnections);
                dialog.UpdateLayout();
                Assert.Equal(Visibility.Visible, autoPanel.Visibility);

                var list = (ItemsControl)dialog.FindName("AutoReconnectConnectionsList");
                var container = list.ItemContainerGenerator.ContainerFromIndex(0);
                var checkbox = Descendants<CheckBox>(container).Single();
                checkbox.IsChecked = true;
                dialog.UpdateLayout();
            }
            finally
            {
                dialog.Close();
            }
            return errors.Messages.ToList();
        });

        Assert.Empty(messages);
        Assert.Equal(StartupBehavior.AutoReconnectConnections, store.Current.StartupBehavior);
        Assert.Equal([dev.Id], store.Current.AutoReconnectConnectionIds);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                yield return match;
            foreach (var nested in Descendants<T>(child))
                yield return nested;
        }
    }

    private SettingsStore NewStore() => new(Path.Combine(_directory, "settings.json"), NullLogger<SettingsStore>.Instance);

    // Shows the real window off screen, in Merlot, and runs the checks.
    private static void Show(SettingsStore store, Action<PreferencesDialog> check)
    {
        var dialog = new PreferencesDialog(FireStudio.App.Tests.Licensing.PreferencesFactory.Create(store)) { ShowActivated = false, Left = -10000, Top = -10000 };
        ControlGalleryTests.ApplyTheme(dialog.Resources, AppTheme.Merlot);
        try
        {
            dialog.Show();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            check(dialog);
        }
        finally
        {
            dialog.Close();
        }
    }
}
