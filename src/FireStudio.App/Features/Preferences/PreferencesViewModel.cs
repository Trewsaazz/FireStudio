using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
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

// The Preferences window. Every change applies (and is saved) at once; there is nothing to confirm.
public sealed partial class PreferencesViewModel : ObservableObject
{
    private readonly SettingsStore _store;

    public PreferencesViewModel(SettingsStore store)
    {
        _store = store;
        var settings = store.Current;
        Theme = Themes.First(choice => choice.Value == settings.Theme);
        EditorFontSize = settings.EditorFontSize;
        CheckSqlAsYouType = settings.CheckSqlAsYouType;
        SuggestCompletions = settings.SuggestCompletions;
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
    }

    // Every theme, grouped Dark and Light by the picker.
    public IReadOnlyList<ThemeChoice> Themes => ThemeChoice.All;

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

    [ObservableProperty]
    public partial ThemeChoice Theme { get; set; }

    [ObservableProperty]
    public partial int EditorFontSize { get; set; }

    [ObservableProperty]
    public partial bool CheckSqlAsYouType { get; set; }

    [ObservableProperty]
    public partial bool SuggestCompletions { get; set; }

    [ObservableProperty]
    public partial Choice<KeywordCase> KeywordCase { get; set; }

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

    partial void OnThemeChanged(ThemeChoice value) => _store.Update(settings => settings with { Theme = value.Value });

    partial void OnEditorFontSizeChanged(int value) => _store.Update(settings => settings with { EditorFontSize = value });

    partial void OnCheckSqlAsYouTypeChanged(bool value) => _store.Update(settings => settings with { CheckSqlAsYouType = value });

    partial void OnSuggestCompletionsChanged(bool value) => _store.Update(settings => settings with { SuggestCompletions = value });

    partial void OnKeywordCaseChanged(Choice<KeywordCase> value) => _store.Update(settings => settings with { KeywordCase = value.Value });

    partial void OnScriptModeChanged(Choice<ScriptMode> value) => _store.Update(settings => settings with { ScriptMode = value.Value });

    partial void OnScriptIsolationChanged(Choice<TransactionIsolation> value) => _store.Update(settings => settings with { ScriptIsolation = value.Value });

    partial void OnScriptOnErrorChanged(Choice<ScriptOnError> value) => _store.Update(settings => settings with { ScriptOnError = value.Value });

    partial void OnScriptIgnoreHarmlessErrorsChanged(bool value) => _store.Update(settings => settings with { ScriptIgnoreHarmlessErrors = value });

    partial void OnScriptAtEndChanged(Choice<ScriptAtEnd> value) => _store.Update(settings => settings with { ScriptAtEnd = value.Value });
}
