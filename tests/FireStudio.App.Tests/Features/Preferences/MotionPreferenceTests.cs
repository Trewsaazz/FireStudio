using System.IO;
using Microsoft.Extensions.Logging.Abstractions;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Theming;

namespace FireStudio.App.Tests.Features.Preferences;

public sealed class MotionPreferenceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "firestudio-motion-" + Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _store;

    public MotionPreferenceTests() => _store = new SettingsStore(Path.Combine(_directory, "settings.json"), NullLogger<SettingsStore>.Instance);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void AnimationsDefaultToHigh()
    {
        Assert.Equal(MotionLevel.High, _store.Current.MotionLevel);
        Assert.Equal(3, FireStudio.App.Tests.Licensing.PreferencesFactory.Create(_store).MotionLevelIndex);
    }

    [Theory]
    [InlineData(0, MotionLevel.None)]
    [InlineData(1, MotionLevel.Low)]
    [InlineData(2, MotionLevel.Medium)]
    public void TheSliderSavesTheChosenLevelAndItSurvivesARestart(int stop, MotionLevel expected)
    {
        var preferences = FireStudio.App.Tests.Licensing.PreferencesFactory.Create(_store);

        preferences.MotionLevelIndex = stop;

        Assert.Equal(expected, _store.Current.MotionLevel);
        var reopened = new SettingsStore(Path.Combine(_directory, "settings.json"), NullLogger<SettingsStore>.Instance);
        Assert.Equal(expected, reopened.Current.MotionLevel);
        Assert.Equal(stop, FireStudio.App.Tests.Licensing.PreferencesFactory.Create(reopened).MotionLevelIndex);
    }

    [Fact]
    public void EachStopHasItsOwnDescription()
    {
        var preferences = FireStudio.App.Tests.Licensing.PreferencesFactory.Create(_store);
        var descriptions = new HashSet<string>();

        for (var stop = 0; stop <= 3; stop++)
        {
            preferences.MotionLevelIndex = stop;
            descriptions.Add(preferences.MotionLevelDescription);
        }

        Assert.Equal(4, descriptions.Count);
        Assert.Equal(4, preferences.MotionLevelLabels.Count);
    }

    [Fact]
    public void AnUnknownSavedLevelIsNormalizedToHigh() =>
        Assert.Equal(MotionLevel.High, new AppSettings { MotionLevel = (MotionLevel)99 }.Normalized().MotionLevel);
}
