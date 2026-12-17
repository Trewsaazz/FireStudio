using System.IO;
using FireStudio.App.Commands;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.Preferences;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"firestudio-tests-{Guid.NewGuid():N}");

    private string FilePath => Path.Combine(_directory, "settings.json");

    private SettingsStore Open() => new(FilePath, NullLogger<SettingsStore>.Instance);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void WithoutAFile_TheDefaultsApply()
    {
        var settings = Open().Current;

        Assert.Equal(AppTheme.Forge, settings.Theme);
        Assert.Equal(ThemeService.Default, settings.Theme);
        Assert.Equal(StartupBehavior.ShowLauncher, settings.StartupBehavior);
        Assert.Empty(settings.AutoReconnectConnectionIds);
        Assert.Equal(13, settings.EditorFontSize);
        Assert.True(settings.CheckSqlAsYouType);
        Assert.True(settings.SuggestCompletions);
        Assert.True(settings.EditorShowLineNumbers);
        Assert.False(settings.EditorWordWrap);
        Assert.True(settings.CheckForUpdatesAtStartup);
        Assert.Equal(KeywordCase.Upper, settings.KeywordCase);
        Assert.False(File.Exists(FilePath));
    }

    // Every setting has to be read back by name (SettingsStore.Load lists them), so a new one that is forgotten there
    // would reset at every start: Density, the launcher and the reopen choice did exactly that.
    [Fact]
    public void EverySetting_IsSaved_AndReadBackAsItWas()
    {
        var defaults = new AppSettings();
        var changed = defaults;
        foreach (var property in typeof(AppSettings).GetProperties().Where(p => p.CanWrite && p.DeclaringType == typeof(AppSettings)))
        {
            object? value = property.GetValue(defaults) switch
            {
                bool flag => !flag,
                int number => number + 1,
                Enum current => Enum.GetValues(current.GetType()).Cast<object>().First(v => !v.Equals(current)),
                ShortcutOverrides => new ShortcutOverrides(new Dictionary<string, string?> { ["sql.run"] = "F9", ["sql.format"] = null }),
                StartupConnectionIds => new StartupConnectionIds([Guid.Parse("11111111-1111-1111-1111-111111111111")]),
                null when property.Name == nameof(AppSettings.CustomTheme) => CustomThemeColors.Starter(isDark: true),
                var other => throw new InvalidOperationException($"{property.Name}: add a case for {other?.GetType()}"),
            };
            changed = changed with { };
            property.SetValue(changed, value);
            // A setting already at the top of its range changes downwards instead.
            if (value is int up && !Equals(property.GetValue(changed.Normalized()), up))
                property.SetValue(changed, up - 2);
        }

        Open().Update(_ => changed);
        var readBack = Open().Current;

        foreach (var property in typeof(AppSettings).GetProperties().Where(p => p.CanWrite && p.DeclaringType == typeof(AppSettings)))
            Assert.True(Equals(property.GetValue(changed), property.GetValue(readBack)), $"{property.Name} was not read back");
    }

    [Fact]
    public void Changes_AreSaved_AndReadBack()
    {
        Open().Update(settings => settings with
        {
            Theme = AppTheme.Linen,
            EditorFontSize = 16,
            CheckSqlAsYouType = false,
            SuggestCompletions = false,
            EditorShowLineNumbers = false,
            EditorWordWrap = true,
            CheckForUpdatesAtStartup = false,
            KeywordCase = KeywordCase.Lower,
        });

        var settings = Open().Current;

        Assert.False(settings.EditorShowLineNumbers);
        Assert.True(settings.EditorWordWrap);
        Assert.False(settings.CheckForUpdatesAtStartup);

        Assert.Equal(AppTheme.Linen, settings.Theme);
        Assert.Equal(16, settings.EditorFontSize);
        Assert.False(settings.CheckSqlAsYouType);
        Assert.False(settings.SuggestCompletions);
        Assert.Equal(KeywordCase.Lower, settings.KeywordCase);
        Assert.Contains("\"theme\": \"Linen\"", File.ReadAllText(FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public void AChange_IsAnnounced_WithTheSettingsBeforeAndAfter()
    {
        var store = Open();
        AppSettingsChangedEventArgs? seen = null;
        store.Changed += (_, e) => seen = e;

        store.Update(settings => settings with { EditorFontSize = 15 });

        Assert.NotNull(seen);
        Assert.Equal(13, seen.Previous.EditorFontSize);
        Assert.Equal(15, seen.Current.EditorFontSize);
    }

    [Fact]
    public void AnUpdateThatChangesNothing_IsNotAnnouncedOrSaved()
    {
        var store = Open();
        var raised = 0;
        store.Changed += (_, _) => raised++;

        store.Update(settings => settings with { });

        Assert.Equal(0, raised);
        Assert.False(File.Exists(FilePath));
    }

    [Theory]
    [InlineData(2, 8)]
    [InlineData(99, 32)]
    public void TheFontSize_StaysInItsRange(int asked, int kept)
    {
        var store = Open();
        store.Update(settings => settings with { EditorFontSize = asked });

        Assert.Equal(kept, store.Current.EditorFontSize);
        Assert.Equal(kept, Open().Current.EditorFontSize);
    }

    [Fact]
    public void ADamagedFile_IsSetAside_AndTheDefaultsApply()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath, "{ not json");

        Assert.Equal(13, Open().Current.EditorFontSize);
        Assert.True(File.Exists(FilePath + ".bad"));
    }

    [Fact]
    public void AnUnknownValue_KeepsTheOtherSettings()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath, """{ "version": 1, "theme": "Plum", "editorFontSize": 18, "futureSetting": true }""");

        var settings = Open().Current;

        Assert.Equal(AppTheme.Forge, settings.Theme);
        Assert.Equal(ThemeService.Default, settings.Theme);
        Assert.Equal(18, settings.EditorFontSize);
    }

    [Fact]
    public void ScriptSettings_RoundTrip_AndClampOutOfRangeValues()
    {
        Open().Update(settings => settings with
        {
            ScriptMode = ScriptMode.OneTransaction,
            ScriptOnError = ScriptOnError.Continue,
            ScriptIgnoreHarmlessErrors = false,
            ScriptAtEnd = ScriptAtEnd.LeaveOpen,
            ScriptCommitEvery = -5,
            ScriptIsolation = TransactionIsolation.ReadCommitted,
            ScriptRowsPerResult = 999_999,
        });

        var loaded = Open().Current;

        Assert.Equal(ScriptMode.OneTransaction, loaded.ScriptMode);
        Assert.Equal(ScriptOnError.Continue, loaded.ScriptOnError);
        Assert.False(loaded.ScriptIgnoreHarmlessErrors);
        Assert.Equal(ScriptAtEnd.LeaveOpen, loaded.ScriptAtEnd);
        Assert.Equal(0, loaded.ScriptCommitEvery);
        Assert.Equal(TransactionIsolation.ReadCommitted, loaded.ScriptIsolation);
        Assert.Equal(AppSettings.MaxRowsPerResult, loaded.ScriptRowsPerResult);
    }

    [Theory]
    [InlineData("""{ "version": 1, "reopenLastSession": true }""", StartupBehavior.RestoreLastSession)]
    [InlineData("""{ "version": 1, "showLauncherAtStartup": false }""", StartupBehavior.OpenWelcomePage)]
    [InlineData("""{ "version": 1, "showLauncherAtStartup": true, "reopenLastSession": false }""", StartupBehavior.ShowLauncher)]
    public void LegacyStartupFlags_MigrateToStartupBehavior(string json, StartupBehavior expected)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath, json);

        Assert.Equal(expected, Open().Current.StartupBehavior);
    }
}
