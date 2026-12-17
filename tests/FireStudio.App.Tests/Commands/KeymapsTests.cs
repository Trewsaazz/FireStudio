using System.IO;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Commands;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Tests.Licensing;
using FireStudio.App.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Commands;

public sealed class KeymapsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"firestudio-tests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData(KeymapPreset.FireStudio)]
    [InlineData(KeymapPreset.IbExpert)]
    [InlineData(KeymapPreset.VsCode)]
    public void EveryPreset_HasNoInternalShortcutConflicts(KeymapPreset preset)
    {
        var seen = new Dictionary<(Key Key, ModifierKeys Modifiers), string>();
        foreach (var (commandId, gesture) in Keymaps.GetPreset(preset))
        {
            var key = (gesture.Key, gesture.Modifiers);
            Assert.True(seen.TryAdd(key, commandId),
                $"{preset}: '{commandId}' shares {KeyGestures.FormatDisplay(gesture)} with '{seen.GetValueOrDefault(key)}'");
        }
    }

    [Theory]
    [InlineData(Key.OemComma, ModifierKeys.Control, "Ctrl+OemComma")]
    [InlineData(Key.Enter, ModifierKeys.Control, "Ctrl+Enter")]
    [InlineData(Key.O, ModifierKeys.Control | ModifierKeys.Shift, "Ctrl+Shift+O")]
    [InlineData(Key.F9, ModifierKeys.None, "F9")]
    public void KeyGestures_RoundTripInvariantStrings(Key key, ModifierKeys modifiers, string expectedInvariant)
    {
        var gesture = KeyGestures.Create(key, modifiers);
        var formatted = KeyGestures.FormatInvariant(gesture);
        Assert.Equal(expectedInvariant, formatted);
        Assert.True(KeyGestures.TryParse(formatted, out var parsed));
        Assert.True(KeyGestures.AreEqual(gesture, parsed));
    }

    [Fact]
    public void KeymapsApply_AppliesPresetAndOverrides_IncludingExplicitUnbind()
    {
        var registry = new CommandRegistry();
        foreach (var info in Keymaps.DefaultCommands())
            registry.Register(info.Id, info.Text, new RelayCommand(() => { }));

        var settings = new AppSettings
        {
            KeymapPreset = KeymapPreset.IbExpert,
            KeymapOverrides = new ShortcutOverrides(new Dictionary<string, string?>
            {
                ["sql.format"] = "Ctrl+Shift+K",
                ["sql.explainPlan"] = null,
            }),
        };

        var changed = 0;
        registry.GesturesChanged += (_, _) => changed++;

        Keymaps.Apply(registry, settings);

        Assert.Equal(1, changed);
        Assert.Equal(Key.F9, registry["sql.run"].Gesture?.Key);
        Assert.Equal(Key.F5, registry["debug.toggleBreakpoint"].Gesture?.Key);
        Assert.Equal(Key.K, registry["sql.format"].Gesture?.Key);
        Assert.Equal(ModifierKeys.Control | ModifierKeys.Shift, registry["sql.format"].Gesture?.Modifiers);
        Assert.Null(registry["sql.explainPlan"].Gesture);
    }

    [Fact]
    public void PreferencesViewModel_DetectsConflicts_AndReplacesAtomically()
    {
        var store = new SettingsStore(Path.Combine(_directory, "settings.json"), NullLogger<SettingsStore>.Instance);
        var preferences = PreferencesFactory.Create(store);

        preferences.KeymapPreset = preferences.KeymapPresets.Single(p => p.Value == KeymapPreset.VsCode);
        Assert.Equal(KeymapPreset.VsCode, store.Current.KeymapPreset);

        var format = preferences.FilteredShortcuts.Single(s => s.Id == "sql.format");
        Assert.Equal(Key.F, format.Gesture?.Key);
        Assert.Equal(ModifierKeys.Shift | ModifierKeys.Alt, format.Gesture?.Modifiers);

        // Non-conflicting assignment applies immediately.
        preferences.SelectedShortcut = format;
        preferences.CaptureShortcut(KeyGestures.Create(Key.K, ModifierKeys.Control | ModifierKeys.Shift));
        Assert.False(preferences.HasShortcutConflict);
        Assert.Equal("Ctrl+Shift+K", store.Current.KeymapOverrides["sql.format"]);

        // Conflicting assignment (Ctrl+S belongs to file.save) holds back and raises conflict warning.
        preferences.CaptureShortcut(KeyGestures.Create(Key.S, ModifierKeys.Control));
        Assert.True(preferences.HasShortcutConflict);
        Assert.Equal("file.save", preferences.ConflictingCommand?.Id);
        Assert.Equal("Ctrl+Shift+K", store.Current.KeymapOverrides["sql.format"]);

        // ReplaceConflict reassigns sql.format and explicitly unbinds file.save.
        preferences.ReplaceConflictCommand.Execute(null);
        Assert.False(preferences.HasShortcutConflict);
        Assert.Equal("Ctrl+S", store.Current.KeymapOverrides["sql.format"]);
        Assert.True(store.Current.KeymapOverrides.TryGetValue("file.save", out var saveOverride));
        Assert.Null(saveOverride);

        // ResetAll clears all overrides.
        preferences.ResetAllShortcutsCommand.Execute(null);
        Assert.Empty(store.Current.KeymapOverrides);
    }

    [Fact]
    public void PreferencesViewModel_InvalidShortcut_SetsErrorWithoutModifyingStore()
    {
        var store = new SettingsStore(Path.Combine(_directory, "settings.json"), NullLogger<SettingsStore>.Instance);
        var preferences = PreferencesFactory.Create(store);
        preferences.SelectedShortcut = preferences.FilteredShortcuts.Single(s => s.Id == "sql.format");

        preferences.CaptureShortcut(null, invalidKey: true);

        Assert.NotEmpty(preferences.ShortcutErrorText);
        Assert.Empty(store.Current.KeymapOverrides);
    }
}
