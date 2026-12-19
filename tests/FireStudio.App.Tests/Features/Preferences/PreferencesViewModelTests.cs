using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.Preferences;

public sealed class PreferencesViewModelTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"firestudio-tests-{Guid.NewGuid():N}");
    private readonly SettingsStore _store;

    public PreferencesViewModelTests() => _store = new SettingsStore(Path.Combine(_directory, "settings.json"), NullLogger<SettingsStore>.Instance);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void ItShowsTheCurrentSettings()
    {
        _store.Update(settings => settings with { Theme = AppTheme.Linen, EditorFontSize = 15 });

        var preferences = FireStudio.App.Tests.Licensing.PreferencesFactory.Create(_store);

        Assert.Equal(AppTheme.Linen, preferences.Theme.Value);
        Assert.Equal(15, preferences.EditorFontSize);
        Assert.True(preferences.CheckSqlAsYouType);
        Assert.True(preferences.SuggestCompletions);
        Assert.Equal(KeywordCase.Upper, preferences.KeywordCase.Value);
    }

    [Fact]
    public void TheEditorAndUpdateChoices_StartAsStoredAndApplyAtOnce()
    {
        var preferences = FireStudio.App.Tests.Licensing.PreferencesFactory.Create(_store);
        Assert.True(preferences.EditorShowLineNumbers);
        Assert.False(preferences.EditorWordWrap);
        Assert.False(preferences.EditorShowWhitespace);
        Assert.True(preferences.CheckForUpdatesAtStartup);

        preferences.EditorShowLineNumbers = false;
        preferences.EditorWordWrap = true;
        preferences.EditorShowWhitespace = true;
        preferences.CheckForUpdatesAtStartup = false;

        Assert.False(_store.Current.EditorShowLineNumbers);
        Assert.True(_store.Current.EditorWordWrap);
        Assert.True(_store.Current.EditorShowWhitespace);
        Assert.False(_store.Current.CheckForUpdatesAtStartup);
        var reopened = FireStudio.App.Tests.Licensing.PreferencesFactory.Create(_store);
        Assert.False(reopened.EditorShowLineNumbers);
        Assert.True(reopened.EditorWordWrap);
        Assert.True(reopened.EditorShowWhitespace);
        Assert.False(reopened.CheckForUpdatesAtStartup);
    }

    [Fact]
    public void EachChange_AppliesAtOnce()
    {
        var preferences = FireStudio.App.Tests.Licensing.PreferencesFactory.Create(_store);

        preferences.Theme = preferences.Themes.Single(choice => choice.Value == AppTheme.Linen);
        preferences.EditorFontSize = 18;
        preferences.CheckSqlAsYouType = false;
        preferences.SuggestCompletions = false;
        preferences.KeywordCase = preferences.KeywordCases.Single(choice => choice.Value == KeywordCase.Lower);

        Assert.Equal(new AppSettings
        {
            Theme = AppTheme.Linen,
            EditorFontSize = 18,
            CheckSqlAsYouType = false,
            SuggestCompletions = false,
            KeywordCase = KeywordCase.Lower,
        }, _store.Current);
    }

    [Fact]
    public void FontSizes_OfferTheWholeRange()
    {
        var preferences = FireStudio.App.Tests.Licensing.PreferencesFactory.Create(_store);

        Assert.Equal(AppSettings.MinFontSize, preferences.FontSizes[0]);
        Assert.Equal(AppSettings.MaxFontSize, preferences.FontSizes[^1]);
    }

    [Fact]
    public void FontChoices_SurviveReloadAndOfferInstalledCodeFonts() => Sta.Run(() =>
    {
        var preferences = FireStudio.App.Tests.Licensing.PreferencesFactory.Create(_store);
        var installed = Fonts.SystemFontFamilies.Select(font => font.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains(preferences.CodeFonts, choice => choice.Value == AppCodeFont.CascadiaCode);
        Assert.Equal(installed.Contains("Cascadia Mono"), preferences.CodeFonts.Any(choice => choice.Value == AppCodeFont.CascadiaMono));
        Assert.Equal(AppInterfaceFont.GoogleSansFlex, preferences.InterfaceFonts[0].Value);
        Assert.Equal(AppCodeFont.GoogleSansCode, preferences.CodeFonts[0].Value);

        preferences.InterfaceFont = AppInterfaceFont.Inter;
        preferences.CodeFont = preferences.CodeFonts[^1].Value;
        var reopenedStore = new SettingsStore(_store.FilePath, NullLogger<SettingsStore>.Instance);
        var reopened = FireStudio.App.Tests.Licensing.PreferencesFactory.Create(reopenedStore);
        Assert.Equal(AppInterfaceFont.Inter, reopened.InterfaceFont);
        Assert.Equal(preferences.CodeFont, reopened.CodeFont);
    });

    [Fact]
    public void FontChoices_ChangeOpenContentAndRestoreTheBundledDefaults() => Sta.Run(() =>
    {
        var ui = new TextBlock();
        var display = new TextBlock();
        var code = new TextBlock();
        var host = new StackPanel { Children = { ui, display, code } };
        ControlGalleryTests.ApplyTheme(host.Resources, AppTheme.Forge);
        ui.SetResourceReference(TextBlock.FontFamilyProperty, "Font.UI");
        display.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Display");
        code.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Code");
        var themes = new RecordingThemes();
        var defaults = new AppSettings();
        var choices = FireStudio.App.Tests.Licensing.PreferencesFactory.Create(_store).CodeFonts;
        var changed = defaults with { InterfaceFont = AppInterfaceFont.Inter, CodeFont = choices[^1].Value };
        var originalUi = ui.FontFamily;
        var originalDisplay = display.FontFamily;
        var originalCode = code.FontFamily;

        AppearanceSettings.Apply(changed, defaults, themes, host.Resources);

        Assert.Contains("#Inter,", ui.FontFamily.Source);
        Assert.Contains("#Inter Display,", display.FontFamily.Source);
        var typeface = new Typeface(display.FontFamily, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
        Assert.True(typeface.TryGetGlyphTypeface(out var glyphs));
        Assert.Equal("InterDisplay-Medium.ttf", Path.GetFileName(glyphs.FontUri.LocalPath), ignoreCase: true);
        if (changed.CodeFont == AppCodeFont.CascadiaMono)
            Assert.Equal(choices[^1].Label, code.FontFamily.Source);
        else if (changed.CodeFont != AppCodeFont.GoogleSansCode)
            Assert.Contains($"#{choices[^1].Label},", code.FontFamily.Source);

        AppearanceSettings.Apply(defaults, changed, themes, host.Resources);

        Assert.Same(originalUi, ui.FontFamily);
        Assert.Same(originalDisplay, display.FontFamily);
        Assert.Same(originalCode, code.FontFamily);
    });

    [Fact]
    public void ShowWhitespaceUpdatesEveryOpenCodeEditor() => Sta.Run(() =>
    {
        var editor = new FireStudio.App.Features.SqlEditor.SqlTextEditor { Text = "select\t1;\n" };
        var host = new StackPanel { Children = { editor } };
        ControlGalleryTests.ApplyTheme(host.Resources, AppTheme.Forge);
        var defaults = new AppSettings();
        var changed = defaults with { EditorShowWhitespace = true };
        var themes = new RecordingThemes();
        host.Measure(new Size(400, 200));
        Assert.False(editor.Options.ShowSpaces);
        AppearanceSettings.Apply(changed, defaults, themes, host.Resources);
        Assert.True(editor.Options.ShowSpaces);
        Assert.True(editor.Options.ShowTabs);
        Assert.True(editor.Options.ShowEndOfLine);
        Assert.Equal("select\t1;\n", editor.Text);
        AppearanceSettings.Apply(defaults, changed, themes, host.Resources);
        Assert.False(editor.Options.ShowSpaces);
        Assert.False(editor.Options.ShowTabs);
        Assert.False(editor.Options.ShowEndOfLine);
    });

    [Fact]
    public void ZebraRowsUpdateLiveAndPreserveSelectionAndStagedEditColors() => Sta.Run(() =>
    {
        var grid = new DataGrid
        {
            ItemsSource = new[] { "one", "two", "three" },
            AutoGenerateColumns = false,
            SelectionUnit = DataGridSelectionUnit.FullRow,
        };
        grid.Columns.Add(new DataGridTextColumn { Binding = new System.Windows.Data.Binding() });
        var host = new Border { Child = grid };
        ControlGalleryTests.ApplyTheme(host.Resources, AppTheme.Forge);
        var defaults = new AppSettings();
        var changed = defaults with { ZebraRows = true };
        var themes = new RecordingThemes();
        host.Measure(new Size(400, 200));
        host.Arrange(new Rect(0, 0, 400, 200));
        host.UpdateLayout();
        var first = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(0));
        var second = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(1));
        Assert.Equal(0, grid.AlternationCount);
        AppearanceSettings.Apply(changed, defaults, themes, host.Resources);
        host.UpdateLayout();
        Assert.Equal(2, grid.AlternationCount);
        Assert.NotSame(host.FindResource("Brush.Grid.RowAlternate"), first.Background);
        Assert.Same(host.FindResource("Brush.Grid.RowAlternate"), second.Background);
        grid.SelectedIndex = 1;
        Assert.Same(host.FindResource("Brush.Surface.Selection"), second.Background);
        GridRow.SetState(second, RowEditState.Modified);
        Assert.Same(host.FindResource("Brush.Row.Modified"), second.Background);
        grid.SelectedIndex = -1;
        GridRow.SetState(second, RowEditState.None);
        AppearanceSettings.Apply(defaults, changed, themes, host.Resources);
        Assert.Equal(0, grid.AlternationCount);
        Assert.NotSame(host.FindResource("Brush.Grid.RowAlternate"), second.Background);
    });

    [Fact]
    public void ZebraRowsPreferencePersists()
    {
        var preferences = FireStudio.App.Tests.Licensing.PreferencesFactory.Create(_store);
        Assert.False(preferences.ZebraRows);
        preferences.ZebraRows = true;
        Assert.True(_store.Current.ZebraRows);
        Assert.True(FireStudio.App.Tests.Licensing.PreferencesFactory.Create(_store).ZebraRows);
    }

    [Fact]
    public void CodeLigaturesPreferencePersists()
    {
        var preferences = FireStudio.App.Tests.Licensing.PreferencesFactory.Create(_store);
        Assert.False(preferences.CodeLigatures);
        preferences.CodeLigatures = true;
        Assert.True(_store.Current.CodeLigatures);
        Assert.True(FireStudio.App.Tests.Licensing.PreferencesFactory.Create(_store).CodeLigatures);
    }

    [Fact]
    public void FollowingWindowsTemporarilyOverridesTheManualTheme()
    {
        _store.Update(settings => settings with
        {
            Theme = AppTheme.Merlot,
            UseCustomTheme = true,
            CustomTheme = CustomThemeColors.Starter(isDark: true),
        });
        var preferences = FireStudio.App.Tests.Licensing.PreferencesFactory.Create(_store);
        Assert.True(preferences.UseManualTheme);
        Assert.True(preferences.CustomTheme.IsActive);
        preferences.FollowWindowsTheme = true;
        Assert.False(preferences.UseManualTheme);
        Assert.False(preferences.CustomTheme.IsActive);
        Assert.False(preferences.CustomTheme.ApplyCommand.CanExecute(null));
        Assert.Equal(AppTheme.Merlot, _store.Current.Theme);
        Assert.True(_store.Current.UseCustomTheme);
        var reopened = FireStudio.App.Tests.Licensing.PreferencesFactory.Create(_store);
        Assert.True(reopened.FollowWindowsTheme);
        reopened.FollowWindowsTheme = false;
        Assert.True(reopened.UseManualTheme);
        Assert.True(reopened.CustomTheme.IsActive);
    }

    [Fact]
    public void WindowsThemeMonitorAppliesSystemChangesOnlyWhenFollowing() => Sta.Run(() =>
    {
        var settings = new AppSettings { Theme = AppTheme.Merlot, FollowWindowsTheme = true };
        var light = true;
        var resources = new ResourceDictionary();
        var themes = new ThemeService(resources);
        using var monitor = new WindowsThemeMonitor(System.Windows.Threading.Dispatcher.CurrentDispatcher,
            () => settings, themes, () => light);
        monitor.Refresh();
        Assert.Equal(AppTheme.Ignition, themes.Current);
        light = false;
        monitor.Refresh();
        Assert.Equal(AppTheme.Forge, themes.Current);

        settings = settings with { FollowWindowsTheme = false };
        AppearanceSettings.ApplyPalette(settings, themes, () => light);
        Assert.Equal(AppTheme.Merlot, themes.Current);
        light = true;
        monitor.Refresh();
        Assert.Equal(AppTheme.Merlot, themes.Current);

        var custom = CustomThemeColors.Starter(isDark: false);
        settings = settings with { Theme = AppTheme.Forge, UseCustomTheme = true, CustomTheme = custom, FollowWindowsTheme = false };
        AppearanceSettings.ApplyPalette(settings, themes, () => light);
        var customAccent = Assert.IsType<SolidColorBrush>(resources["Brush.Accent"]).Color;
        Assert.Equal(custom.Accent, $"#{customAccent.R:X2}{customAccent.G:X2}{customAccent.B:X2}");

        settings = settings with { FollowWindowsTheme = true };
        light = false;
        AppearanceSettings.ApplyPalette(settings, themes, () => light);
        Assert.Equal(AppTheme.Forge, themes.Current);
        Assert.NotEqual(customAccent, Assert.IsType<SolidColorBrush>(resources["Brush.Accent"]).Color);

        settings = settings with { FollowWindowsTheme = false };
        AppearanceSettings.ApplyPalette(settings, themes, () => light);
        Assert.Equal(customAccent, Assert.IsType<SolidColorBrush>(resources["Brush.Accent"]).Color);

        monitor.Dispose();
        settings = settings with { FollowWindowsTheme = true };
        light = true;
        monitor.Refresh();
        Assert.Equal(AppTheme.Forge, themes.Current);
    });

    [Fact]
    public void Appearance_AppliesTheThemeAndTheCodeFontSize()
    {
        var resources = new ResourceDictionary();
        var themes = new RecordingThemes();

        AppearanceSettings.Apply(new AppSettings { Theme = AppTheme.Linen, EditorFontSize = 17 }, previous: null, themes, resources);

        Assert.Equal(AppTheme.Linen, themes.Current);
        Assert.Equal(17.0, resources["FontSize.Code"]);
    }

    [Fact]
    public void Appearance_LeavesTheThemeAlone_WhenOnlyTheFontSizeChanged()
    {
        // FIRESTUDIO_THEME may have picked another theme than the saved one: only a theme change switches it.
        var resources = new ResourceDictionary();
        var themes = new RecordingThemes { Current = AppTheme.Merlot };

        AppearanceSettings.Apply(new AppSettings { Theme = AppTheme.Linen, EditorFontSize = 14 }, new AppSettings { Theme = AppTheme.Linen }, themes, resources);

        Assert.Equal(AppTheme.Merlot, themes.Current);
        Assert.Equal(14.0, resources["FontSize.Code"]);
    }

    [Fact]
    public void ScriptSettings_ApplyAtOnce_AndDisableTransactionOptionsInEachStatementMode()
    {
        var preferences = FireStudio.App.Tests.Licensing.PreferencesFactory.Create(_store);
        Assert.True(preferences.ScriptUsesTransaction);

        preferences.ScriptMode = preferences.ScriptModes.Single(c => c.Value == ScriptMode.EachStatement);
        preferences.ScriptIsolation = preferences.ScriptIsolations.Single(c => c.Value == TransactionIsolation.ReadCommitted);
        preferences.ScriptOnError = preferences.ScriptOnErrors.Single(c => c.Value == ScriptOnError.Stop);
        preferences.ScriptIgnoreHarmlessErrors = false;
        preferences.ScriptAtEnd = preferences.ScriptAtEnds.Single(c => c.Value == ScriptAtEnd.Ask);
        preferences.ScriptCommitEveryText = "50";
        preferences.ScriptRowsPerResultText = "250";

        Assert.False(preferences.ScriptUsesTransaction);
        Assert.Equal(ScriptMode.EachStatement, _store.Current.ScriptMode);
        Assert.Equal(TransactionIsolation.ReadCommitted, _store.Current.ScriptIsolation);
        Assert.Equal(ScriptOnError.Stop, _store.Current.ScriptOnError);
        Assert.False(_store.Current.ScriptIgnoreHarmlessErrors);
        Assert.Equal(ScriptAtEnd.Ask, _store.Current.ScriptAtEnd);
        Assert.Equal(50, _store.Current.ScriptCommitEvery);
        Assert.Equal(250, _store.Current.ScriptRowsPerResult);
    }

    [Fact]
    public void StartupOptions_DefaultToLauncher_AndPersistEachBehaviorAndSelection()
    {
        using var temp = new TempSavedConnections();
        var first = TestData.Saved("Dev", "C:/db/dev.fdb");
        var second = TestData.Saved("Prod", "C:/db/prod.fdb");
        temp.Saved.Add(first);
        temp.Saved.Add(second);

        var preferences = new PreferencesViewModel(_store,
            new LicensePageViewModel(new FireStudio.App.Tests.Licensing.FakeLicense(new FireStudio.App.Licensing.LicenseStatus(FireStudio.App.Licensing.LicenseState.Trial)), TimeProvider.System),
            new CommandRegistry(),
            temp.Saved);

        Assert.Equal(StartupBehavior.ShowLauncher, preferences.StartupBehavior.Value);
        Assert.False(preferences.IsAutoReconnectSelected);
        Assert.True(preferences.HasSavedConnections);
        Assert.Equal(2, preferences.StartupConnections.Count);

        preferences.StartupBehavior = preferences.StartupBehaviors.Single(c => c.Value == StartupBehavior.RestoreLastSession);
        Assert.Equal(StartupBehavior.RestoreLastSession, _store.Current.StartupBehavior);

        preferences.StartupBehavior = preferences.StartupBehaviors.Single(c => c.Value == StartupBehavior.OpenWelcomePage);
        Assert.Equal(StartupBehavior.OpenWelcomePage, _store.Current.StartupBehavior);

        preferences.StartupBehavior = preferences.StartupBehaviors.Single(c => c.Value == StartupBehavior.AutoReconnectConnections);
        Assert.True(preferences.IsAutoReconnectSelected);
        Assert.Equal(StartupBehavior.AutoReconnectConnections, _store.Current.StartupBehavior);

        preferences.StartupConnections[0].IsSelected = true;
        preferences.StartupConnections[1].IsSelected = true;
        Assert.Equal([first.Id, second.Id], _store.Current.AutoReconnectConnectionIds);

        preferences.StartupConnections[0].IsSelected = false;
        Assert.Equal([second.Id], _store.Current.AutoReconnectConnectionIds);

        var reloadedStore = new SettingsStore(_store.FilePath, NullLogger<SettingsStore>.Instance);
        var reopened = new PreferencesViewModel(reloadedStore,
            new LicensePageViewModel(new FireStudio.App.Tests.Licensing.FakeLicense(new FireStudio.App.Licensing.LicenseStatus(FireStudio.App.Licensing.LicenseState.Trial)), TimeProvider.System),
            new CommandRegistry(),
            temp.Saved);
        Assert.Equal(StartupBehavior.AutoReconnectConnections, reopened.StartupBehavior.Value);
        Assert.False(reopened.StartupConnections[0].IsSelected);
        Assert.True(reopened.StartupConnections[1].IsSelected);
    }

    [Fact]
    public void Density_DefaultsToComfortable_AndLiveSwitchesMetrics() => Support.Sta.Run(() =>
    {
        var preferences = FireStudio.App.Tests.Licensing.PreferencesFactory.Create(_store);
        Assert.Equal(AppDensity.Comfortable, preferences.Density);

        var resources = new System.Windows.ResourceDictionary();
        resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/FireStudio;component/Theming/Theme.xaml"),
        });
        var themes = new RecordingThemes();

        AppearanceSettings.Apply(_store.Current, previous: null, themes, resources);
        Assert.Equal(32d, resources["Height.Control"]);
        Assert.Equal(28d, resources["Height.GridRow"]);

        var previous = _store.Current;
        preferences.Density = AppDensity.Compact;
        Assert.Equal(AppDensity.Compact, _store.Current.Density);

        AppearanceSettings.Apply(_store.Current, previous, themes, resources);
        Assert.Equal(28d, resources["Height.Control"]);
        Assert.Equal(24d, resources["Height.GridRow"]);

        previous = _store.Current;
        preferences.Density = AppDensity.Comfortable;
        AppearanceSettings.Apply(_store.Current, previous, themes, resources);
        Assert.Equal(32d, resources["Height.Control"]);
        Assert.Equal(28d, resources["Height.GridRow"]);
    });

    private sealed class RecordingThemes : IThemeService
    {
        public AppTheme Current { get; set; } = ThemeService.Default;

        public DockTheme DockTheme => throw new NotSupportedException();

        public event EventHandler? Changed;

        public void Apply(AppTheme theme, CustomThemeColors? custom = null)
        {
            Current = theme;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
