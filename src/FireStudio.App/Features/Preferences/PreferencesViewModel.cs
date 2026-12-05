using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Resources;
using FireStudio.App.Theming;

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
    }

    public IReadOnlyList<Choice<AppTheme>> Themes { get; } =
    [
        new(AppTheme.Merlot, Strings.Preferences_ThemeMerlot),
        new(AppTheme.Linen, Strings.Preferences_ThemeLinen),
    ];

    public IReadOnlyList<int> FontSizes { get; } =
        Enumerable.Range(AppSettings.MinFontSize, AppSettings.MaxFontSize - AppSettings.MinFontSize + 1).ToList();

    public IReadOnlyList<Choice<KeywordCase>> KeywordCases { get; } =
    [
        new(Preferences.KeywordCase.Upper, Strings.Preferences_KeywordUpper),
        new(Preferences.KeywordCase.Lower, Strings.Preferences_KeywordLower),
        new(Preferences.KeywordCase.AsTyped, Strings.Preferences_KeywordAsTyped),
    ];

    [ObservableProperty]
    public partial Choice<AppTheme> Theme { get; set; }

    [ObservableProperty]
    public partial int EditorFontSize { get; set; }

    [ObservableProperty]
    public partial bool CheckSqlAsYouType { get; set; }

    [ObservableProperty]
    public partial bool SuggestCompletions { get; set; }

    [ObservableProperty]
    public partial Choice<KeywordCase> KeywordCase { get; set; }

    partial void OnThemeChanged(Choice<AppTheme> value) => _store.Update(settings => settings with { Theme = value.Value });

    partial void OnEditorFontSizeChanged(int value) => _store.Update(settings => settings with { EditorFontSize = value });

    partial void OnCheckSqlAsYouTypeChanged(bool value) => _store.Update(settings => settings with { CheckSqlAsYouType = value });

    partial void OnSuggestCompletionsChanged(bool value) => _store.Update(settings => settings with { SuggestCompletions = value });

    partial void OnKeywordCaseChanged(Choice<KeywordCase> value) => _store.Update(settings => settings with { KeywordCase = value.Value });
}
