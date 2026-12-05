using System.IO;
using System.Windows;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Theming;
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

        var preferences = new PreferencesViewModel(_store);

        Assert.Equal(AppTheme.Linen, preferences.Theme.Value);
        Assert.Equal(15, preferences.EditorFontSize);
        Assert.True(preferences.CheckSqlAsYouType);
        Assert.True(preferences.SuggestCompletions);
        Assert.Equal(KeywordCase.Upper, preferences.KeywordCase.Value);
    }

    [Fact]
    public void EachChange_AppliesAtOnce()
    {
        var preferences = new PreferencesViewModel(_store);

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
        var preferences = new PreferencesViewModel(_store);

        Assert.Equal(AppSettings.MinFontSize, preferences.FontSizes[0]);
        Assert.Equal(AppSettings.MaxFontSize, preferences.FontSizes[^1]);
    }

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

    private sealed class RecordingThemes : IThemeService
    {
        public AppTheme Current { get; set; } = ThemeService.Default;

        public DockTheme DockTheme => throw new NotSupportedException();

        public event EventHandler? Changed;

        public void Apply(AppTheme theme)
        {
            Current = theme;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
