using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Preferences;

// A value offered in a Preferences list, with the text shown for it.
public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class ShortcutItemViewModel : ObservableObject
{
    public ShortcutItemViewModel(string id, string label, KeyGesture? gesture, bool isCustom, bool hasConflict)
    {
        Id = id;
        Label = label;
        Gesture = gesture;
        IsCustom = isCustom;
        HasConflict = hasConflict;
    }

    public string Id { get; }

    public string Label { get; }

    public KeyGesture? Gesture { get; }

    public bool HasGesture => Gesture is not null;

    public string GestureText => Gesture is null ? Strings.Preferences_ShortcutNone : KeyGestures.FormatDisplay(Gesture);

    public bool IsCustom { get; }

    public bool HasConflict { get; }
}

public sealed partial class StartupConnectionItemViewModel : ObservableObject
{
    private readonly Action<Guid, bool>? _onChanged;

    public StartupConnectionItemViewModel(Guid id, string name, string detail, bool isSelected, Action<Guid, bool> onChanged)
    {
        Id = id;
        Name = name;
        Detail = detail;
        IsSelected = isSelected;
        _onChanged = onChanged;
    }

    public Guid Id { get; }

    public string Name { get; }

    public string Detail { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value) => _onChanged?.Invoke(Id, value);
}

// The Preferences window. Every change applies (and is saved) at once; there is nothing to confirm.
public sealed partial class PreferencesViewModel : ObservableObject
{
    private readonly SettingsStore _store;
    private readonly IReadOnlyList<KeymapCommandInfo> _commandInfos;
    private List<ShortcutItemViewModel> _allShortcuts = [];

    public PreferencesViewModel(SettingsStore store, LicensePageViewModel license, CommandRegistry? commands = null, SavedConnections? saved = null)
    {
        _store = store;
        License = license;
        _commandInfos = commands is not null && commands.All.Count > 0
            ? commands.All.Select(c => new KeymapCommandInfo(c.Id, c.Text, c.LocalGestureText)).ToList()
            : Keymaps.DefaultCommands();
        var settings = store.Current;
        CustomTheme = new CustomThemeViewModel(store);
        Theme = Themes.First(choice => choice.Value == settings.Theme);
        FollowWindowsTheme = settings.FollowWindowsTheme;
        Language = Languages.First(choice => choice.Value == settings.Language);
        Density = settings.Density;
        MotionLevelIndex = (int)settings.MotionLevel;
        ZebraRows = settings.ZebraRows;
        ShowValueInspector = settings.ShowValueInspector;
        FoldMenu = settings.FoldMenu;
        StartupBehavior = StartupBehaviors.First(choice => choice.Value == settings.StartupBehavior);
        StartupConnections = (saved?.Items ?? [])
            .Select(connection => new StartupConnectionItemViewModel(
                connection.Id,
                connection.Name,
                connection.IsLocal || string.IsNullOrWhiteSpace(connection.Host)
                    ? connection.Database
                    : $"{connection.Host}:{connection.Port} · {connection.Database}",
                settings.AutoReconnectConnectionIds.Contains(connection.Id),
                OnStartupConnectionToggled))
            .ToArray();
        CheckForUpdatesAtStartup = settings.CheckForUpdatesAtStartup;
        ShowToastNotifications = settings.ShowToastNotifications;
        SingleInstanceMode = settings.SingleInstanceMode;
        LongRunNotifySeconds = settings.LongRunNotifySeconds;
        GridDateFormat = GridDateFormats.First(choice => choice.Value == settings.GridDateFormat);
        GridUseThousandsSeparator = settings.GridUseThousandsSeparator;
        TablePageSize = settings.TablePageSize;
        RememberColumnLayout = settings.RememberColumnLayout;
        InterfaceFont = settings.InterfaceFont;
        CodeFont = AppearanceSettings.IsCodeFontAvailable(settings.CodeFont) ? settings.CodeFont : AppCodeFont.GoogleSansCode;
        CodeLigatures = settings.CodeLigatures;
        EditorFontSize = settings.EditorFontSize;
        CheckSqlAsYouType = settings.CheckSqlAsYouType;
        SuggestCompletions = settings.SuggestCompletions;
        EditorShowLineNumbers = settings.EditorShowLineNumbers;
        EditorWordWrap = settings.EditorWordWrap;
        EditorShowWhitespace = settings.EditorShowWhitespace;
        EditorAutoCloseBrackets = settings.EditorAutoCloseBrackets;
        EditorLiveKeywordCasing = settings.EditorLiveKeywordCasing;
        EditorCodeFolding = settings.EditorCodeFolding;
        EditorTabSize = settings.EditorTabSize;
        EditorInsertSpaces = settings.EditorInsertSpaces;
        DefaultAutoCommit = settings.DefaultAutoCommit;
        DefaultTransactionIsolation = ScriptIsolations.First(choice => choice.Value == settings.DefaultTransactionIsolation);
        AutoSnapshotObjectHistory = settings.AutoSnapshotObjectHistory;
        ObjectHistoryMaxVersions = settings.ObjectHistoryMaxVersions;
        WarnUnsafeDml = settings.WarnUnsafeDml;
        KeywordCase = KeywordCases.First(choice => choice.Value == settings.KeywordCase);
        ScriptMode = ScriptModes.First(choice => choice.Value == settings.ScriptMode);
        ScriptIsolation = ScriptIsolations.First(choice => choice.Value == settings.ScriptIsolation);
        ScriptOnError = ScriptOnErrors.First(choice => choice.Value == settings.ScriptOnError);
        ScriptIgnoreHarmlessErrors = settings.ScriptIgnoreHarmlessErrors;
        ScriptAtEnd = ScriptAtEnds.First(choice => choice.Value == settings.ScriptAtEnd);
        _scriptCommitEveryText = settings.ScriptCommitEvery.ToString(CultureInfo.CurrentCulture);
        _scriptRowsPerResultText = settings.ScriptRowsPerResult.ToString(CultureInfo.CurrentCulture);
        DebugContainAutonomous = settings.DebugContainAutonomous;
        DebugBreakOnHandled = settings.DebugBreakOnHandled;
        _debugMaxValueLengthText = settings.DebugMaxValueLength.ToString(CultureInfo.CurrentCulture);
        _debugMaxEventsText = settings.DebugMaxEvents.ToString(CultureInfo.CurrentCulture);
        _debugLockWaitText = settings.DebugLockWaitSeconds.ToString(CultureInfo.CurrentCulture);
        _debugT2BufferCapText = settings.DebugT2BufferCap.ToString(CultureInfo.CurrentCulture);
        _debugAutoStopIdleMinutesText = settings.DebugAutoStopIdleMinutes.ToString(CultureInfo.CurrentCulture);
        KeymapPreset = KeymapPresets.First(choice => choice.Value == settings.KeymapPreset);
        RefreshShortcuts();
    }

    // The License page: the standing, and a box for the key.
    public LicensePageViewModel License { get; }
    public CustomThemeViewModel CustomTheme { get; }

    // Every theme, grouped Dark and Light by the picker.
    public IReadOnlyList<ThemeChoice> Themes => ThemeChoice.All;

    public IReadOnlyList<Choice<AppLanguage>> Languages { get; } =
    [
        new(AppLanguage.English, Strings.Preferences_LanguageEnglish),
        new(AppLanguage.Spanish, Strings.Preferences_LanguageSpanish),
    ];

    public IReadOnlyList<Choice<AppDensity>> Densities { get; } =
    [
        new(AppDensity.Comfortable, Strings.Preferences_DensityComfortable),
        new(AppDensity.Compact, Strings.Preferences_DensityCompact),
    ];

    public IReadOnlyList<Choice<AppInterfaceFont>> InterfaceFonts { get; } =
    [
        new(AppInterfaceFont.GoogleSansFlex, Strings.Preferences_FontGoogleSansFlex),
        new(AppInterfaceFont.Geist, Strings.Preferences_FontGeist),
        new(AppInterfaceFont.Inter, Strings.Preferences_FontInter),
        new(AppInterfaceFont.Manrope, Strings.Preferences_FontManrope),
        new(AppInterfaceFont.PlusJakartaSans, Strings.Preferences_FontPlusJakartaSans),
        new(AppInterfaceFont.Figtree, Strings.Preferences_FontFigtree),
        new(AppInterfaceFont.DmSans, Strings.Preferences_FontDmSans),
        new(AppInterfaceFont.IbmPlexSans, Strings.Preferences_FontIbmPlexSans),
        new(AppInterfaceFont.MonaSans, Strings.Preferences_FontMonaSans),
        new(AppInterfaceFont.InstrumentSans, Strings.Preferences_FontInstrumentSans),
        new(AppInterfaceFont.AtkinsonHyperlegibleNext, Strings.Preferences_FontAtkinsonHyperlegibleNext),
        new(AppInterfaceFont.SegoeUiVariable, Strings.Preferences_FontSegoeUiVariable),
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

    public IReadOnlyList<Choice<KeywordCase>> KeywordCases { get; } =
    [
        new(Preferences.KeywordCase.Upper, Strings.Preferences_KeywordUpper),
        new(Preferences.KeywordCase.Lower, Strings.Preferences_KeywordLower),
        new(Preferences.KeywordCase.AsTyped, Strings.Preferences_KeywordAsTyped),
    ];

    public IReadOnlyList<Choice<ScriptMode>> ScriptModes => ScriptOptionChoices.Modes;

    public IReadOnlyList<Choice<TransactionIsolation>> ScriptIsolations => ScriptOptionChoices.Isolations;

    public IReadOnlyList<Choice<ScriptOnError>> ScriptOnErrors => ScriptOptionChoices.OnErrors;

    public IReadOnlyList<Choice<ScriptAtEnd>> ScriptAtEnds => ScriptOptionChoices.AtEnds;

    public IReadOnlyList<Choice<GridDateFormat>> GridDateFormats { get; } =
    [
        new(Preferences.GridDateFormat.Iso, Strings.Preferences_GridDateIso),
        new(Preferences.GridDateFormat.Local, Strings.Preferences_GridDateLocal),
    ];

    public IReadOnlyList<int> TabSizeChoices { get; } = [2, 4, 8];

    public IReadOnlyList<int> TablePageSizeChoices { get; } = [100, 200, 500, 1000];

    public IReadOnlyList<int> LongRunNotifySecondsChoices { get; } = [0, 2, 5, 10, 30];

    public IReadOnlyList<int> ObjectHistoryMaxVersionsChoices { get; } = [10, 25, 50, 100, 200];

    public IReadOnlyList<Choice<KeymapPreset>> KeymapPresets { get; } =
    [
        new(Commands.KeymapPreset.FireStudio, Strings.Preferences_PresetFireStudio),
        new(Commands.KeymapPreset.IbExpert, Strings.Preferences_PresetIbExpert),
        new(Commands.KeymapPreset.VsCode, Strings.Preferences_PresetVsCode),
    ];

    public ObservableCollection<ShortcutItemViewModel> FilteredShortcuts { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetAllShortcutsCommand))]
    public partial Choice<KeymapPreset> KeymapPreset { get; set; }

    [ObservableProperty]
    public partial string ShortcutFilter { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedShortcut), nameof(ShortcutDisplayInput))]
    [NotifyCanExecuteChangedFor(nameof(ClearSelectedShortcutCommand), nameof(ResetSelectedShortcutCommand))]
    public partial ShortcutItemViewModel? SelectedShortcut { get; set; }

    public bool HasSelectedShortcut => SelectedShortcut is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShortcutConflict), nameof(ShortcutDisplayInput))]
    [NotifyCanExecuteChangedFor(nameof(ReplaceConflictCommand))]
    public partial KeyGesture? PendingConflictGesture { get; private set; }

    [ObservableProperty]
    public partial ShortcutItemViewModel? ConflictingCommand { get; private set; }

    [ObservableProperty]
    public partial string ShortcutConflictText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ShortcutErrorText { get; private set; } = string.Empty;

    public bool HasShortcutConflict => PendingConflictGesture is not null && ConflictingCommand is not null;

    public bool HasCustomShortcuts => _store.Current.KeymapOverrides.Count > 0;

    public string ShortcutDisplayInput =>
        PendingConflictGesture is { } pending
            ? KeyGestures.FormatDisplay(pending)
            : SelectedShortcut?.Gesture is { } gesture
                ? KeyGestures.FormatDisplay(gesture)
                : string.Empty;

    [ObservableProperty]
    public partial ThemeChoice Theme { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseManualTheme))]
    public partial bool FollowWindowsTheme { get; set; }

    public bool UseManualTheme => !FollowWindowsTheme;

    [ObservableProperty]
    public partial Choice<AppLanguage> Language { get; set; }

    [ObservableProperty]
    public partial AppDensity Density { get; set; }

    // The motion slider's stop, 0 to 3: None, Low, Medium, High.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MotionLevelDescription))]
    public partial int MotionLevelIndex { get; set; }

    public IReadOnlyList<string> MotionLevelLabels { get; } =
    [
        Strings.Preferences_MotionNone,
        Strings.Preferences_MotionLow,
        Strings.Preferences_MotionMedium,
        Strings.Preferences_MotionHigh,
    ];

    public string MotionLevelDescription => (MotionLevel)Math.Clamp(MotionLevelIndex, 0, 3) switch
    {
        MotionLevel.None => Strings.Preferences_MotionNoneHint,
        MotionLevel.Low => Strings.Preferences_MotionLowHint,
        MotionLevel.Medium => Strings.Preferences_MotionMediumHint,
        _ => Strings.Preferences_MotionHighHint,
    };

    // Windows has animation effects off, which keeps FireStudio static whatever the slider says.
    public bool WindowsAnimationsOff => !MotionSettings.Current.WindowsAnimationsEnabled;

    [ObservableProperty]
    public partial bool ZebraRows { get; set; }

    [ObservableProperty]
    public partial bool ShowValueInspector { get; set; }

    [ObservableProperty]
    public partial bool FoldMenu { get; set; }

    public IReadOnlyList<Choice<StartupBehavior>> StartupBehaviors { get; } =
    [
        new(Preferences.StartupBehavior.ShowLauncher, Strings.Preferences_StartupShowLauncher),
        new(Preferences.StartupBehavior.RestoreLastSession, Strings.Preferences_StartupRestoreSession),
        new(Preferences.StartupBehavior.OpenWelcomePage, Strings.Preferences_StartupOpenWelcome),
        new(Preferences.StartupBehavior.AutoReconnectConnections, Strings.Preferences_StartupAutoReconnect),
    ];

    public IReadOnlyList<StartupConnectionItemViewModel> StartupConnections { get; }

    public bool HasSavedConnections => StartupConnections.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAutoReconnectSelected))]
    public partial Choice<StartupBehavior> StartupBehavior { get; set; }

    public bool IsAutoReconnectSelected => StartupBehavior.Value == Preferences.StartupBehavior.AutoReconnectConnections;

    [ObservableProperty]
    public partial bool CheckForUpdatesAtStartup { get; set; }

    [ObservableProperty]
    public partial bool ShowToastNotifications { get; set; }

    [ObservableProperty]
    public partial bool SingleInstanceMode { get; set; }

    [ObservableProperty]
    public partial int LongRunNotifySeconds { get; set; }

    [ObservableProperty]
    public partial Choice<GridDateFormat> GridDateFormat { get; set; }

    [ObservableProperty]
    public partial bool GridUseThousandsSeparator { get; set; }

    [ObservableProperty]
    public partial int TablePageSize { get; set; }

    [ObservableProperty]
    public partial bool RememberColumnLayout { get; set; }

    [ObservableProperty]
    public partial AppInterfaceFont InterfaceFont { get; set; }

    [ObservableProperty]
    public partial AppCodeFont CodeFont { get; set; }

    [ObservableProperty]
    public partial bool CodeLigatures { get; set; }

    [ObservableProperty]
    public partial int EditorFontSize { get; set; }

    [ObservableProperty]
    public partial bool CheckSqlAsYouType { get; set; }

    [ObservableProperty]
    public partial bool SuggestCompletions { get; set; }

    [ObservableProperty]
    public partial bool EditorShowLineNumbers { get; set; }

    [ObservableProperty]
    public partial bool EditorWordWrap { get; set; }

    [ObservableProperty]
    public partial bool EditorShowWhitespace { get; set; }

    [ObservableProperty]
    public partial bool EditorAutoCloseBrackets { get; set; }

    [ObservableProperty]
    public partial bool EditorLiveKeywordCasing { get; set; }

    [ObservableProperty]
    public partial bool EditorCodeFolding { get; set; }

    [ObservableProperty]
    public partial int EditorTabSize { get; set; }

    [ObservableProperty]
    public partial bool EditorInsertSpaces { get; set; }

    [ObservableProperty]
    public partial bool DefaultAutoCommit { get; set; }

    [ObservableProperty]
    public partial Choice<TransactionIsolation> DefaultTransactionIsolation { get; set; }

    [ObservableProperty]
    public partial bool AutoSnapshotObjectHistory { get; set; }

    [ObservableProperty]
    public partial int ObjectHistoryMaxVersions { get; set; }

    [ObservableProperty]
    public partial bool WarnUnsafeDml { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEnableLiveKeywordCasing))]
    public partial Choice<KeywordCase> KeywordCase { get; set; }

    public bool CanEnableLiveKeywordCasing => KeywordCase.Value != Preferences.KeywordCase.AsTyped;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScriptUsesTransaction))]
    public partial Choice<ScriptMode> ScriptMode { get; set; }

    public bool ScriptUsesTransaction => ScriptMode.Value != Scripts.ScriptMode.EachStatement;

    [ObservableProperty]
    public partial Choice<TransactionIsolation> ScriptIsolation { get; set; }

    [ObservableProperty]
    public partial Choice<ScriptOnError> ScriptOnError { get; set; }

    [ObservableProperty]
    public partial bool ScriptIgnoreHarmlessErrors { get; set; }

    [ObservableProperty]
    public partial Choice<ScriptAtEnd> ScriptAtEnd { get; set; }

    private string _scriptCommitEveryText;

    public string ScriptCommitEveryText
    {
        get => _scriptCommitEveryText;
        set
        {
            if (_scriptCommitEveryText == value)
                return;
            _scriptCommitEveryText = value;
            OnPropertyChanged();
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out var parsed) && parsed >= 0)
                _store.Update(settings => settings with { ScriptCommitEvery = parsed });
        }
    }

    private string _scriptRowsPerResultText;

    public string ScriptRowsPerResultText
    {
        get => _scriptRowsPerResultText;
        set
        {
            if (_scriptRowsPerResultText == value)
                return;
            _scriptRowsPerResultText = value;
            OnPropertyChanged();
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out var parsed) && parsed > 0)
                _store.Update(settings => settings with { ScriptRowsPerResult = parsed });
        }
    }

    // Debugger: what a run starts with (the launch dialog can change each for one run). The numbers apply when they parse and
    // are in range, as AppSettings.Normalized clamps them.
    [ObservableProperty]
    public partial bool DebugContainAutonomous { get; set; }

    [ObservableProperty]
    public partial bool DebugBreakOnHandled { get; set; }

    private string _debugMaxValueLengthText;

    public string DebugMaxValueLengthText
    {
        get => _debugMaxValueLengthText;
        set => SetNumber(ref _debugMaxValueLengthText, value, AppSettings.MinDebugValueLength, AppSettings.MaxDebugValueLength,
            parsed => settings => settings with { DebugMaxValueLength = parsed });
    }

    private string _debugMaxEventsText;

    public string DebugMaxEventsText
    {
        get => _debugMaxEventsText;
        set => SetNumber(ref _debugMaxEventsText, value, AppSettings.MinDebugMaxEvents, AppSettings.MaxDebugMaxEvents,
            parsed => settings => settings with { DebugMaxEvents = parsed });
    }

    private string _debugLockWaitText;

    public string DebugLockWaitText
    {
        get => _debugLockWaitText;
        set => SetNumber(ref _debugLockWaitText, value, 0, AppSettings.MaxDebugLockWaitSeconds,
            parsed => settings => settings with { DebugLockWaitSeconds = parsed });
    }

    private string _debugT2BufferCapText;

    public string DebugT2BufferCapText
    {
        get => _debugT2BufferCapText;
        set => SetNumber(ref _debugT2BufferCapText, value, AppSettings.MinDebugT2BufferCap, AppSettings.MaxDebugT2BufferCap,
            parsed => settings => settings with { DebugT2BufferCap = parsed });
    }

    private string _debugAutoStopIdleMinutesText;

    public string DebugAutoStopIdleMinutesText
    {
        get => _debugAutoStopIdleMinutesText;
        set => SetNumber(ref _debugAutoStopIdleMinutesText, value, 0, AppSettings.MaxDebugAutoStopIdleMinutes,
            parsed => settings => settings with { DebugAutoStopIdleMinutes = parsed });
    }

    private void SetNumber(ref string field, string value, int min, int max, Func<int, Func<AppSettings, AppSettings>> update,
        [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (field == value)
            return;
        field = value;
        OnPropertyChanged(name);
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out var parsed) && parsed >= min && parsed <= max)
            _store.Update(update(parsed));
    }

    partial void OnDebugContainAutonomousChanged(bool value) => _store.Update(settings => settings with { DebugContainAutonomous = value });

    partial void OnDebugBreakOnHandledChanged(bool value) => _store.Update(settings => settings with { DebugBreakOnHandled = value });

    partial void OnThemeChanged(ThemeChoice value)
    {
        if (value is null || value.Value == _store.Current.Theme)
            return;
        _store.Update(settings => settings with { Theme = value.Value, UseCustomTheme = false });
        CustomTheme.UpdateActive();
    }

    partial void OnFollowWindowsThemeChanged(bool value)
    {
        _store.Update(settings => settings with { FollowWindowsTheme = value });
        CustomTheme.UpdateActive();
    }
    partial void OnLanguageChanged(Choice<AppLanguage> value)
    {
        if (value is null)
            return;
        _store.Update(settings => settings with { Language = value.Value });
    }
    partial void OnDensityChanged(AppDensity value) => _store.Update(settings => settings with { Density = value });
    partial void OnMotionLevelIndexChanged(int value) =>
        _store.Update(settings => settings with { MotionLevel = (MotionLevel)Math.Clamp(value, 0, 3) });
    partial void OnZebraRowsChanged(bool value) => _store.Update(settings => settings with { ZebraRows = value });
    partial void OnShowValueInspectorChanged(bool value) => _store.Update(settings => settings with { ShowValueInspector = value });
    partial void OnFoldMenuChanged(bool value) => _store.Update(settings => settings with { FoldMenu = value });
    partial void OnShowToastNotificationsChanged(bool value) => _store.Update(settings => settings with { ShowToastNotifications = value });
    partial void OnSingleInstanceModeChanged(bool value) => _store.Update(settings => settings with { SingleInstanceMode = value });
    partial void OnLongRunNotifySecondsChanged(int value) => _store.Update(settings => settings with { LongRunNotifySeconds = value });
    partial void OnGridDateFormatChanged(Choice<GridDateFormat> value)
    {
        if (value is null) return;
        _store.Update(settings => settings with { GridDateFormat = value.Value });
    }
    partial void OnGridUseThousandsSeparatorChanged(bool value) => _store.Update(settings => settings with { GridUseThousandsSeparator = value });
    partial void OnTablePageSizeChanged(int value) => _store.Update(settings => settings with { TablePageSize = value });
    partial void OnRememberColumnLayoutChanged(bool value) => _store.Update(settings => settings with { RememberColumnLayout = value });
    partial void OnStartupBehaviorChanged(Choice<StartupBehavior> value)
    {
        if (value is null)
            return;
        _store.Update(settings => settings with { StartupBehavior = value.Value });
    }

    private void OnStartupConnectionToggled(Guid id, bool isSelected) =>
        _store.Update(settings => settings with
        {
            AutoReconnectConnectionIds = isSelected
                ? settings.AutoReconnectConnectionIds.With(id)
                : settings.AutoReconnectConnectionIds.Without(id),
        });
    partial void OnInterfaceFontChanged(AppInterfaceFont value) => _store.Update(settings => settings with { InterfaceFont = value });
    partial void OnCodeFontChanged(AppCodeFont value) => _store.Update(settings => settings with { CodeFont = value });

    partial void OnEditorFontSizeChanged(int value) => _store.Update(settings => settings with { EditorFontSize = value });
    partial void OnCodeLigaturesChanged(bool value) => _store.Update(settings => settings with { CodeLigatures = value });

    partial void OnCheckSqlAsYouTypeChanged(bool value) => _store.Update(settings => settings with { CheckSqlAsYouType = value });

    partial void OnSuggestCompletionsChanged(bool value) => _store.Update(settings => settings with { SuggestCompletions = value });

    partial void OnEditorShowLineNumbersChanged(bool value) => _store.Update(settings => settings with { EditorShowLineNumbers = value });

    partial void OnEditorWordWrapChanged(bool value) => _store.Update(settings => settings with { EditorWordWrap = value });
    partial void OnEditorShowWhitespaceChanged(bool value) => _store.Update(settings => settings with { EditorShowWhitespace = value });
    partial void OnEditorAutoCloseBracketsChanged(bool value) => _store.Update(settings => settings with { EditorAutoCloseBrackets = value });
    partial void OnEditorLiveKeywordCasingChanged(bool value) => _store.Update(settings => settings with { EditorLiveKeywordCasing = value });
    partial void OnEditorCodeFoldingChanged(bool value) => _store.Update(settings => settings with { EditorCodeFolding = value });
    partial void OnEditorTabSizeChanged(int value) => _store.Update(settings => settings with { EditorTabSize = value });
    partial void OnEditorInsertSpacesChanged(bool value) => _store.Update(settings => settings with { EditorInsertSpaces = value });
    partial void OnDefaultAutoCommitChanged(bool value) => _store.Update(settings => settings with { DefaultAutoCommit = value });
    partial void OnDefaultTransactionIsolationChanged(Choice<TransactionIsolation> value)
    {
        if (value is null) return;
        _store.Update(settings => settings with { DefaultTransactionIsolation = value.Value });
    }

    partial void OnAutoSnapshotObjectHistoryChanged(bool value) => _store.Update(settings => settings with { AutoSnapshotObjectHistory = value });
    partial void OnObjectHistoryMaxVersionsChanged(int value) => _store.Update(settings => settings with { ObjectHistoryMaxVersions = value });

    partial void OnWarnUnsafeDmlChanged(bool value) => _store.Update(settings => settings with { WarnUnsafeDml = value });

    partial void OnCheckForUpdatesAtStartupChanged(bool value) => _store.Update(settings => settings with { CheckForUpdatesAtStartup = value });

    partial void OnKeywordCaseChanged(Choice<KeywordCase> value) => _store.Update(settings => settings with { KeywordCase = value.Value });

    partial void OnScriptModeChanged(Choice<ScriptMode> value) => _store.Update(settings => settings with { ScriptMode = value.Value });

    partial void OnScriptIsolationChanged(Choice<TransactionIsolation> value) => _store.Update(settings => settings with { ScriptIsolation = value.Value });

    partial void OnScriptOnErrorChanged(Choice<ScriptOnError> value) => _store.Update(settings => settings with { ScriptOnError = value.Value });

    partial void OnScriptIgnoreHarmlessErrorsChanged(bool value) => _store.Update(settings => settings with { ScriptIgnoreHarmlessErrors = value });

    partial void OnScriptAtEndChanged(Choice<ScriptAtEnd> value) => _store.Update(settings => settings with { ScriptAtEnd = value.Value });

    partial void OnKeymapPresetChanged(Choice<KeymapPreset> value)
    {
        if (value is null)
            return;
        _store.Update(settings => settings with { KeymapPreset = value.Value });
        ClearPendingShortcutState();
        RefreshShortcuts();
    }

    partial void OnShortcutFilterChanged(string value) => ApplyShortcutFilter();

    partial void OnSelectedShortcutChanged(ShortcutItemViewModel? value) => ClearPendingShortcutState();

    public void CaptureShortcut(KeyGesture? gesture, bool invalidKey = false)
    {
        if (SelectedShortcut is null)
            return;

        if (invalidKey)
        {
            PendingConflictGesture = null;
            ConflictingCommand = null;
            ShortcutConflictText = string.Empty;
            ShortcutErrorText = Strings.Preferences_ShortcutInvalid;
            return;
        }

        if (gesture is null)
            return;

        if (KeyGestures.AreEqual(SelectedShortcut.Gesture, gesture))
        {
            ClearPendingShortcutState();
            return;
        }

        var conflict = FindConflict(SelectedShortcut.Id, gesture);
        if (conflict is not null)
        {
            PendingConflictGesture = gesture;
            ConflictingCommand = conflict;
            ShortcutConflictText = string.Format(CultureInfo.CurrentCulture, Strings.Preferences_ShortcutConflict, conflict.Label);
            ShortcutErrorText = string.Empty;
            return;
        }

        AssignShortcut(SelectedShortcut.Id, gesture, conflictIdToClear: null);
    }

    public void CancelPendingShortcut() => ClearPendingShortcutState();

    [RelayCommand(CanExecute = nameof(HasShortcutConflict))]
    private void ReplaceConflict()
    {
        if (SelectedShortcut is null || PendingConflictGesture is null || ConflictingCommand is null)
            return;

        AssignShortcut(SelectedShortcut.Id, PendingConflictGesture, ConflictingCommand.Id);
    }

    [RelayCommand(CanExecute = nameof(CanClearSelectedShortcut))]
    private void ClearSelectedShortcut()
    {
        if (SelectedShortcut is null)
            return;

        var id = SelectedShortcut.Id;
        var presetGesture = Keymaps.GetPresetGesture(_store.Current.KeymapPreset, id);
        ClearPendingShortcutState();
        _store.Update(settings =>
        {
            var next = presetGesture is null
                ? settings.KeymapOverrides.Without(id)
                : settings.KeymapOverrides.With(id, null);
            return settings with { KeymapOverrides = next };
        });
        RefreshShortcuts(selectId: id);
    }

    private bool CanClearSelectedShortcut() => SelectedShortcut?.Gesture is not null;

    [RelayCommand(CanExecute = nameof(CanResetSelectedShortcut))]
    private void ResetSelectedShortcut()
    {
        if (SelectedShortcut is null)
            return;

        var id = SelectedShortcut.Id;
        var presetGesture = Keymaps.GetPresetGesture(_store.Current.KeymapPreset, id);
        if (presetGesture is not null && FindConflict(id, presetGesture) is { } conflict)
        {
            PendingConflictGesture = presetGesture;
            ConflictingCommand = conflict;
            ShortcutConflictText = string.Format(CultureInfo.CurrentCulture, Strings.Preferences_ShortcutConflict, conflict.Label);
            ShortcutErrorText = string.Empty;
            return;
        }

        ClearPendingShortcutState();
        _store.Update(settings => settings with { KeymapOverrides = settings.KeymapOverrides.Without(id) });
        RefreshShortcuts(selectId: id);
    }

    private bool CanResetSelectedShortcut() => SelectedShortcut?.IsCustom == true;

    [RelayCommand(CanExecute = nameof(HasCustomShortcuts))]
    private void ResetAllShortcuts()
    {
        var selectedId = SelectedShortcut?.Id;
        ClearPendingShortcutState();
        _store.Update(settings => settings with { KeymapOverrides = ShortcutOverrides.Empty });
        RefreshShortcuts(selectId: selectedId);
    }

    private void AssignShortcut(string targetId, KeyGesture gesture, string? conflictIdToClear)
    {
        ClearPendingShortcutState();
        var invariant = KeyGestures.FormatInvariant(gesture);
        var preset = _store.Current.KeymapPreset;

        _store.Update(settings =>
        {
            var overrides = settings.KeymapOverrides;
            if (conflictIdToClear is not null)
            {
                var conflictPreset = Keymaps.GetPresetGesture(preset, conflictIdToClear);
                overrides = conflictPreset is null
                    ? overrides.Without(conflictIdToClear)
                    : overrides.With(conflictIdToClear, null);
            }

            var targetPreset = Keymaps.GetPresetGesture(preset, targetId);
            overrides = KeyGestures.AreEqual(targetPreset, gesture)
                ? overrides.Without(targetId)
                : overrides.With(targetId, invariant);

            return settings with { KeymapOverrides = overrides };
        });

        RefreshShortcuts(selectId: targetId);
    }

    private ShortcutItemViewModel? FindConflict(string targetId, KeyGesture gesture) =>
        _allShortcuts.FirstOrDefault(item => item.Id != targetId && KeyGestures.AreEqual(item.Gesture, gesture));

    private void ClearPendingShortcutState()
    {
        PendingConflictGesture = null;
        ConflictingCommand = null;
        ShortcutConflictText = string.Empty;
        ShortcutErrorText = string.Empty;
    }

    private void RefreshShortcuts(string? selectId = null)
    {
        var settings = _store.Current;
        var resolved = _commandInfos
            .Select(info => (
                info.Id,
                Label: Keymaps.StripAccessKey(info.Text),
                Gesture: Keymaps.ResolveGesture(settings, info.Id),
                IsCustom: settings.KeymapOverrides.ContainsKey(info.Id)))
            .ToList();

        var counts = new Dictionary<(Key Key, ModifierKeys Modifiers), int>();
        foreach (var entry in resolved)
        {
            if (entry.Gesture is { } g)
            {
                var tuple = (g.Key, g.Modifiers);
                counts[tuple] = counts.TryGetValue(tuple, out var n) ? n + 1 : 1;
            }
        }

        _allShortcuts = resolved
            .Select(entry =>
            {
                var conflict = entry.Gesture is { } g && counts[(g.Key, g.Modifiers)] > 1;
                return new ShortcutItemViewModel(entry.Id, entry.Label, entry.Gesture, entry.IsCustom, conflict);
            })
            .ToList();

        ApplyShortcutFilter(selectId ?? SelectedShortcut?.Id);
        OnPropertyChanged(nameof(HasCustomShortcuts));
        ResetAllShortcutsCommand.NotifyCanExecuteChanged();
        ClearSelectedShortcutCommand.NotifyCanExecuteChanged();
        ResetSelectedShortcutCommand.NotifyCanExecuteChanged();
    }

    private void ApplyShortcutFilter(string? selectId = null)
    {
        var query = ShortcutFilter.Trim();
        FilteredShortcuts.Clear();
        foreach (var item in _allShortcuts)
        {
            if (query.Length == 0
                || item.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || item.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
                || item.GestureText.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            {
                FilteredShortcuts.Add(item);
            }
        }

        if (selectId is not null)
            SelectedShortcut = FilteredShortcuts.FirstOrDefault(item => item.Id == selectId);
        else if (SelectedShortcut is not null && !FilteredShortcuts.Contains(SelectedShortcut))
            SelectedShortcut = null;
    }
}
