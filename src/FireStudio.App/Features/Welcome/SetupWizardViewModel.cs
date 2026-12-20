using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Commands;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Resources;
using FireStudio.App.Theming;

namespace FireStudio.App.Features.Welcome;

public sealed record SetupStepItem(int Index, string Title);

public sealed record SetupShortcutSample(string Label, string Gesture);

/// <summary>
/// Backing view-model for the 5-step first-launch setup wizard in <see cref="StartupWelcomeWindow"/>.
/// Every change applies immediately to <see cref="SettingsStore"/> so the user sees live theme,
/// density, font, and shortcut previews; "Use default" resets only the current step.
/// </summary>
public sealed partial class SetupWizardViewModel : ObservableObject
{
    public const int TotalSteps = 5;

    private readonly SettingsStore _store;
    private bool _isInitializing;

    public SetupWizardViewModel(SettingsStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));

        var defaultDark = ThemeChoice.Create(AppTheme.Forge);
        var defaultLight = ThemeChoice.Create(AppTheme.Ignition);
        var extraDark = ThemeChoice.All
            .Where(t => AppThemes.IsDark(t.Value) && t.Value != AppTheme.Forge)
            .Take(2);
        var extraLight = ThemeChoice.All
            .Where(t => !AppThemes.IsDark(t.Value) && t.Value != AppTheme.Ignition)
            .Take(2);
        QuickThemes = [defaultDark, defaultLight, .. extraDark, .. extraLight];

        _isInitializing = true;
        try
        {
            var settings = _store.Current;
            Language = Languages.First(c => c.Value == settings.Language);
            FollowWindowsTheme = settings.FollowWindowsTheme;
            Theme = Themes.First(c => c.Value == settings.Theme);
            Density = Densities.First(c => c.Value == settings.Density);
            FoldMenu = settings.FoldMenu;
            CodeFont = CodeFonts.FirstOrDefault(c => c.Value == settings.CodeFont) ?? CodeFonts[0];
            EditorFontSize = settings.EditorFontSize;
            CodeLigatures = settings.CodeLigatures;
            ZebraRows = settings.ZebraRows;
            ShowValueInspector = settings.ShowValueInspector;
            AutoSnapshotObjectHistory = settings.AutoSnapshotObjectHistory;
            EditorAutoCloseBrackets = settings.EditorAutoCloseBrackets;
            EditorLiveKeywordCasing = settings.EditorLiveKeywordCasing;
            EditorCodeFolding = settings.EditorCodeFolding;
            EditorTabSize = settings.EditorTabSize;
            DefaultAutoCommit = settings.DefaultAutoCommit;
            GridDateFormat = GridDateFormats.First(c => c.Value == settings.GridDateFormat);
            GridUseThousandsSeparator = settings.GridUseThousandsSeparator;
            TablePageSize = settings.TablePageSize;
            RememberColumnLayout = settings.RememberColumnLayout;
            KeymapPreset = KeymapPresets.First(c => c.Value == settings.KeymapPreset);
            StartupBehavior = StartupBehaviors.First(c => c.Value == settings.StartupBehavior);
            ShowToastNotifications = settings.ShowToastNotifications;
            SingleInstanceMode = settings.SingleInstanceMode;
            LongRunNotifySeconds = settings.LongRunNotifySeconds;
        }
        finally
        {
            _isInitializing = false;
        }

        RefreshShortcutSamples();
    }

    public event Action<bool>? Completed;

    public IReadOnlyList<SetupStepItem> Steps { get; } =
    [
        new(0, Strings.SetupWizard_Step0Short),
        new(1, Strings.SetupWizard_Step1Short),
        new(2, Strings.SetupWizard_Step2Short),
        new(3, Strings.SetupWizard_Step3Short),
        new(4, Strings.SetupWizard_Step4Short),
    ];

    public IReadOnlyList<Choice<AppLanguage>> Languages { get; } =
    [
        new(AppLanguage.English, Strings.Preferences_LanguageEnglish),
        new(AppLanguage.Spanish, Strings.Preferences_LanguageSpanish),
    ];

    public IReadOnlyList<ThemeChoice> Themes => ThemeChoice.All;

    public IReadOnlyList<ThemeChoice> QuickThemes { get; }

    public IReadOnlyList<Choice<AppDensity>> Densities { get; } =
    [
        new(AppDensity.Comfortable, Strings.Preferences_DensityComfortable),
        new(AppDensity.Compact, Strings.Preferences_DensityCompact),
    ];

    public IReadOnlyList<Choice<AppCodeFont>> CodeFonts { get; } = new Choice<AppCodeFont>[]
    {
        new(AppCodeFont.GoogleSansCode, Strings.Preferences_FontGoogleSansCode),
        new(AppCodeFont.GeistMono, Strings.Preferences_FontGeistMono),
        new(AppCodeFont.CascadiaCode, Strings.Preferences_FontCascadiaCode),
        new(AppCodeFont.FiraCode, Strings.Preferences_FontFiraCode),
        new(AppCodeFont.IbmPlexMono, Strings.Preferences_FontIbmPlexMono),
        new(AppCodeFont.MonaspaceNeon, Strings.Preferences_FontMonaspaceNeon),
        new(AppCodeFont.CommitMono, Strings.Preferences_FontCommitMono),
        new(AppCodeFont.Iosevka, Strings.Preferences_FontIosevka),
        new(AppCodeFont.SourceCodePro, Strings.Preferences_FontSourceCodePro),
        new(AppCodeFont.IntelOneMono, Strings.Preferences_FontIntelOneMono),
        new(AppCodeFont.JetBrainsMono, Strings.Preferences_FontJetBrainsMono),
        new(AppCodeFont.CascadiaMono, Strings.Preferences_FontCascadiaMono),
    }.Where(choice => AppearanceSettings.IsCodeFontAvailable(choice.Value)).ToArray();

    public IReadOnlyList<int> FontSizes { get; } =
        Enumerable.Range(AppSettings.MinFontSize, AppSettings.MaxFontSize - AppSettings.MinFontSize + 1).ToList();

    public IReadOnlyList<int> TabSizeChoices { get; } = [2, 4, 8];

    public IReadOnlyList<Choice<GridDateFormat>> GridDateFormats { get; } =
    [
        new(Preferences.GridDateFormat.Iso, Strings.Preferences_GridDateIso),
        new(Preferences.GridDateFormat.Local, Strings.Preferences_GridDateLocal),
    ];

    public IReadOnlyList<int> TablePageSizeChoices { get; } = [100, 200, 500, 1000];

    public IReadOnlyList<int> LongRunNotifySecondsChoices { get; } = [0, 2, 5, 10, 30];

    public IReadOnlyList<Choice<KeymapPreset>> KeymapPresets { get; } =
    [
        new(Commands.KeymapPreset.FireStudio, Strings.Preferences_PresetFireStudio),
        new(Commands.KeymapPreset.IbExpert, Strings.Preferences_PresetIbExpert),
        new(Commands.KeymapPreset.VsCode, Strings.Preferences_PresetVsCode),
    ];

    public IReadOnlyList<Choice<StartupBehavior>> StartupBehaviors { get; } =
    [
        new(Preferences.StartupBehavior.ShowLauncher, Strings.Preferences_StartupShowLauncher),
        new(Preferences.StartupBehavior.RestoreLastSession, Strings.Preferences_StartupRestoreSession),
        new(Preferences.StartupBehavior.OpenWelcomePage, Strings.Preferences_StartupOpenWelcome),
        new(Preferences.StartupBehavior.AutoReconnectConnections, Strings.Preferences_StartupAutoReconnect),
    ];

    public string SampleSql =>
        "SELECT r.RDB$RELATION_NAME, COUNT(*) AS COL_COUNT\n" +
        "FROM RDB$RELATIONS r\n" +
        "WHERE r.RDB$SYSTEM_FLAG = 0 AND r.RDB$RELATION_NAME <> ''\n" +
        "GROUP BY r.RDB$RELATION_NAME\n" +
        "ORDER BY COL_COUNT DESC;";

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsStep0), nameof(IsStep1), nameof(IsStep2), nameof(IsStep3), nameof(IsStep4),
        nameof(StepTitle), nameof(StepSubtitle), nameof(StepCounterText),
        nameof(NextOrFinishLabel), nameof(CanGoBack))]
    [NotifyCanExecuteChangedFor(nameof(BackCommand))]
    public partial int CurrentStep { get; set; }

    public bool IsStep0 => CurrentStep == 0;
    public bool IsStep1 => CurrentStep == 1;
    public bool IsStep2 => CurrentStep == 2;
    public bool IsStep3 => CurrentStep == 3;
    public bool IsStep4 => CurrentStep == 4;

    public bool CanGoBack => CurrentStep > 0;

    public string StepCounterText => string.Format(
        CultureInfo.CurrentCulture,
        Strings.SetupWizard_StepCounter,
        CurrentStep + 1,
        TotalSteps);

    public string StepTitle => CurrentStep switch
    {
        0 => Strings.SetupWizard_Step0Title,
        1 => Strings.SetupWizard_Step1Title,
        2 => Strings.SetupWizard_Step2Title,
        3 => Strings.SetupWizard_Step3Title,
        _ => Strings.SetupWizard_Step4Title,
    };

    public string StepSubtitle => CurrentStep switch
    {
        0 => Strings.SetupWizard_Step0Subtitle,
        1 => Strings.SetupWizard_Step1Subtitle,
        2 => Strings.SetupWizard_Step2Subtitle,
        3 => Strings.SetupWizard_Step3Subtitle,
        _ => Strings.SetupWizard_Step4Subtitle,
    };

    public string NextOrFinishLabel => CurrentStep < TotalSteps - 1
        ? Strings.SetupWizard_Next
        : Strings.SetupWizard_Finish;

    [ObservableProperty]
    public partial Choice<AppLanguage> Language { get; set; }

    [ObservableProperty]
    public partial bool FollowWindowsTheme { get; set; }

    [ObservableProperty]
    public partial ThemeChoice Theme { get; set; }

    [ObservableProperty]
    public partial Choice<AppDensity> Density { get; set; }

    [ObservableProperty]
    public partial bool FoldMenu { get; set; }

    [ObservableProperty]
    public partial Choice<AppCodeFont> CodeFont { get; set; }

    [ObservableProperty]
    public partial int EditorFontSize { get; set; }

    [ObservableProperty]
    public partial bool CodeLigatures { get; set; }

    [ObservableProperty]
    public partial bool ZebraRows { get; set; }

    [ObservableProperty]
    public partial bool ShowValueInspector { get; set; }

    [ObservableProperty]
    public partial bool AutoSnapshotObjectHistory { get; set; }

    [ObservableProperty]
    public partial bool EditorAutoCloseBrackets { get; set; }

    [ObservableProperty]
    public partial bool EditorLiveKeywordCasing { get; set; }

    [ObservableProperty]
    public partial bool EditorCodeFolding { get; set; }

    [ObservableProperty]
    public partial int EditorTabSize { get; set; }

    [ObservableProperty]
    public partial bool DefaultAutoCommit { get; set; }

    [ObservableProperty]
    public partial Choice<GridDateFormat> GridDateFormat { get; set; }

    [ObservableProperty]
    public partial bool GridUseThousandsSeparator { get; set; }

    [ObservableProperty]
    public partial int TablePageSize { get; set; }

    [ObservableProperty]
    public partial bool RememberColumnLayout { get; set; }

    [ObservableProperty]
    public partial Choice<KeymapPreset> KeymapPreset { get; set; }

    [ObservableProperty]
    public partial Choice<StartupBehavior> StartupBehavior { get; set; }

    [ObservableProperty]
    public partial bool ShowToastNotifications { get; set; }

    [ObservableProperty]
    public partial bool SingleInstanceMode { get; set; }

    [ObservableProperty]
    public partial int LongRunNotifySeconds { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<SetupShortcutSample> ShortcutSamples { get; private set; } = [];

    partial void OnLanguageChanged(Choice<AppLanguage> value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { Language = value.Value });
    }

    partial void OnFollowWindowsThemeChanged(bool value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { FollowWindowsTheme = value });
    }

    partial void OnThemeChanged(ThemeChoice value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { Theme = value.Value });
    }

    partial void OnDensityChanged(Choice<AppDensity> value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { Density = value.Value });
    }

    partial void OnFoldMenuChanged(bool value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { FoldMenu = value });
    }

    partial void OnCodeFontChanged(Choice<AppCodeFont> value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { CodeFont = value.Value });
    }

    partial void OnEditorFontSizeChanged(int value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { EditorFontSize = value });
    }

    partial void OnCodeLigaturesChanged(bool value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { CodeLigatures = value });
    }

    partial void OnZebraRowsChanged(bool value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { ZebraRows = value });
    }

    partial void OnShowValueInspectorChanged(bool value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { ShowValueInspector = value });
    }

    partial void OnAutoSnapshotObjectHistoryChanged(bool value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { AutoSnapshotObjectHistory = value });
    }

    partial void OnEditorAutoCloseBracketsChanged(bool value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { EditorAutoCloseBrackets = value });
    }

    partial void OnEditorLiveKeywordCasingChanged(bool value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { EditorLiveKeywordCasing = value });
    }

    partial void OnEditorCodeFoldingChanged(bool value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { EditorCodeFolding = value });
    }

    partial void OnEditorTabSizeChanged(int value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { EditorTabSize = value });
    }

    partial void OnDefaultAutoCommitChanged(bool value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { DefaultAutoCommit = value });
    }

    partial void OnGridDateFormatChanged(Choice<GridDateFormat> value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { GridDateFormat = value.Value });
    }

    partial void OnGridUseThousandsSeparatorChanged(bool value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { GridUseThousandsSeparator = value });
    }

    partial void OnTablePageSizeChanged(int value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { TablePageSize = value });
    }

    partial void OnRememberColumnLayoutChanged(bool value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { RememberColumnLayout = value });
    }

    partial void OnKeymapPresetChanged(Choice<KeymapPreset> value)
    {
        if (!_isInitializing)
            _store.Update(s => s with { KeymapPreset = value.Value });
        RefreshShortcutSamples();
    }

    partial void OnStartupBehaviorChanged(Choice<StartupBehavior> value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { StartupBehavior = value.Value });
    }

    partial void OnShowToastNotificationsChanged(bool value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { ShowToastNotifications = value });
    }

    partial void OnSingleInstanceModeChanged(bool value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { SingleInstanceMode = value });
    }

    partial void OnLongRunNotifySecondsChanged(int value)
    {
        if (_isInitializing) return;
        _store.Update(s => s with { LongRunNotifySeconds = value });
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Back()
    {
        if (CurrentStep > 0)
            CurrentStep--;
    }

    [RelayCommand]
    private void NextOrFinish()
    {
        if (CurrentStep < TotalSteps - 1)
        {
            CurrentStep++;
            return;
        }

        Completed?.Invoke(true);
    }

    [RelayCommand]
    private void UseDefault()
    {
        var defaults = new AppSettings();
        switch (CurrentStep)
        {
            case 0:
                Language = Languages.First(c => c.Value == defaults.Language);
                break;
            case 1:
                FollowWindowsTheme = defaults.FollowWindowsTheme;
                Theme = Themes.First(c => c.Value == defaults.Theme);
                Density = Densities.First(c => c.Value == defaults.Density);
                FoldMenu = defaults.FoldMenu;
                break;
            case 2:
                CodeFont = CodeFonts.FirstOrDefault(c => c.Value == defaults.CodeFont) ?? CodeFonts[0];
                EditorFontSize = defaults.EditorFontSize;
                CodeLigatures = defaults.CodeLigatures;
                ZebraRows = defaults.ZebraRows;
                ShowValueInspector = defaults.ShowValueInspector;
                AutoSnapshotObjectHistory = defaults.AutoSnapshotObjectHistory;
                EditorAutoCloseBrackets = defaults.EditorAutoCloseBrackets;
                EditorLiveKeywordCasing = defaults.EditorLiveKeywordCasing;
                EditorCodeFolding = defaults.EditorCodeFolding;
                EditorTabSize = defaults.EditorTabSize;
                DefaultAutoCommit = defaults.DefaultAutoCommit;
                GridDateFormat = GridDateFormats.First(c => c.Value == defaults.GridDateFormat);
                GridUseThousandsSeparator = defaults.GridUseThousandsSeparator;
                TablePageSize = defaults.TablePageSize;
                RememberColumnLayout = defaults.RememberColumnLayout;
                break;
            case 3:
                KeymapPreset = KeymapPresets.First(c => c.Value == defaults.KeymapPreset);
                break;
            case 4:
                StartupBehavior = StartupBehaviors.First(c => c.Value == defaults.StartupBehavior);
                ShowToastNotifications = defaults.ShowToastNotifications;
                SingleInstanceMode = defaults.SingleInstanceMode;
                LongRunNotifySeconds = defaults.LongRunNotifySeconds;
                break;
        }
    }

    [RelayCommand]
    private void Skip() => Completed?.Invoke(false);

    [RelayCommand]
    private void SelectQuickTheme(ThemeChoice? choice)
    {
        if (choice is not null)
            Theme = choice;
    }

    private void RefreshShortcutSamples()
    {
        var preset = KeymapPreset.Value;
        var commands = Keymaps.DefaultCommands().ToDictionary(c => c.Id, c => c.Text);
        string[] sampleIds =
        [
            "sql.execute",
            "sql.executeStatement",
            "sql.format",
            "shell.commandPalette",
            "shell.quickOpen",
        ];

        var list = new List<SetupShortcutSample>(sampleIds.Length);
        foreach (var id in sampleIds)
        {
            var label = commands.TryGetValue(id, out var text) ? text : id;
            var gesture = KeyGestures.FormatDisplay(Keymaps.GetPresetGesture(preset, id));
            list.Add(new SetupShortcutSample(label, string.IsNullOrEmpty(gesture) ? Strings.Preferences_ShortcutNone : gesture));
        }

        ShortcutSamples = list;
    }
}
