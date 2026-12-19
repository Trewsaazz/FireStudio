using System.IO;
using System.Windows;
using System.Windows.Controls;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.Welcome;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.Welcome;

[Collection(nameof(MotionSettings))]
public sealed class StartupWelcomeWindowTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"firestudio-tests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void FirstStartup_ShowsWelcomeOnce_AndPersistsFlag()
    {
        var filePath = Path.Combine(_directory, "settings.json");
        var store = new SettingsStore(filePath, NullLogger<SettingsStore>.Instance);
        var shown = 0;

        App.ShowStartupWelcomeIfFirstRun(store, () => shown++);

        Assert.Equal(1, shown);
        Assert.True(store.Current.HasSeenWelcomeWindow);

        var reloaded = new SettingsStore(filePath, NullLogger<SettingsStore>.Instance);
        Assert.True(reloaded.Current.HasSeenWelcomeWindow);

        App.ShowStartupWelcomeIfFirstRun(reloaded, () => shown++);
        Assert.Equal(1, shown);
    }

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void StartupWelcomeWindow_RendersMessages_LinksAndClosesOnContinue(AppTheme theme) => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(false);
        using var errors = new BindingErrors();
        var openedUris = new List<string>();
        var window = new StartupWelcomeWindow(uri => openedUris.Add(uri))
        {
            ShowActivated = false,
            Left = -10000,
            Top = -10000,
        };
        ControlGalleryTests.ApplyTheme(window.Resources, theme);
        window.Show();
        try
        {
            var english = Assert.IsAssignableFrom<TextBlock>(window.FindName("EnglishMessage"));
            var spanish = Assert.IsAssignableFrom<TextBlock>(window.FindName("SpanishMessage"));
            Assert.Equal(Strings.StartupWelcome_MessageEn, english.Text);
            Assert.Equal(Strings.StartupWelcome_MessageEs, spanish.Text);
            Assert.Equal(english.FontSize * 1.4, english.LineHeight, precision: 3);
            Assert.Equal(spanish.FontSize * 1.4, spanish.LineHeight, precision: 3);
            Assert.Equal(LineStackingStrategy.BlockLineHeight, english.LineStackingStrategy);
            Assert.Equal(LineStackingStrategy.BlockLineHeight, spanish.LineStackingStrategy);
            Assert.Contains("contact@easystems.pro", english.Text, StringComparison.Ordinal);
            Assert.Contains("easystems.pro", english.Text, StringComparison.Ordinal);
            Assert.Contains("contact@easystems.pro", spanish.Text, StringComparison.Ordinal);
            Assert.Contains("easystems.pro", spanish.Text, StringComparison.Ordinal);

            var emailButton = Assert.IsAssignableFrom<Button>(window.FindName("EmailLinkButton"));
            var websiteButton = Assert.IsAssignableFrom<Button>(window.FindName("WebsiteLinkButton"));
            emailButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            websiteButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal([StartupWelcomeWindow.ContactEmailUri, StartupWelcomeWindow.WebsiteUri], openedUris);

            var skipButton = Assert.IsAssignableFrom<Button>(window.FindName("SkipButton"));
            skipButton.Command?.Execute(null);
            Assert.False(window.IsVisible);
            Assert.Empty(errors.Messages);
        }
        finally
        {
            if (window.IsVisible)
                window.Close();
        }
    });

    [Fact]
    public void SetupWizardViewModel_StepsForwardAndBack_AndUseDefaultResetsOnlyCurrentStep()
    {
        var path = Path.Combine(Path.GetTempPath(), $"firestudio-wizard-vm-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(path, NullLogger<SettingsStore>.Instance);
            var vm = new SetupWizardViewModel(store);
            bool? completed = null;
            vm.Completed += accepted => completed = accepted;

            Assert.Equal(0, vm.CurrentStep);
            Assert.False(vm.CanGoBack);
            Assert.Equal(Strings.SetupWizard_Next, vm.NextOrFinishLabel);

            vm.Language = vm.Languages.First(c => c.Value == AppLanguage.Spanish);
            vm.NextOrFinishCommand.Execute(null);

            Assert.Equal(1, vm.CurrentStep);
            Assert.True(vm.CanGoBack);
            vm.FollowWindowsTheme = true;
            vm.Density = vm.Densities.First(c => c.Value == AppDensity.Compact);

            vm.UseDefaultCommand.Execute(null);
            var defaults = new AppSettings();
            Assert.Equal(defaults.FollowWindowsTheme, vm.FollowWindowsTheme);
            Assert.Equal(defaults.Density, vm.Density.Value);
            // Step 0 setting must remain intact when resetting Step 1.
            Assert.Equal(AppLanguage.Spanish, store.Current.Language);

            vm.NextOrFinishCommand.Execute(null);
            Assert.Equal(2, vm.CurrentStep);
            vm.NextOrFinishCommand.Execute(null);
            Assert.Equal(3, vm.CurrentStep);
            vm.KeymapPreset = vm.KeymapPresets.First(c => c.Value == FireStudio.App.Commands.KeymapPreset.VsCode);
            Assert.NotEmpty(vm.ShortcutSamples);

            vm.NextOrFinishCommand.Execute(null);
            Assert.Equal(4, vm.CurrentStep);
            Assert.Equal(Strings.SetupWizard_Finish, vm.NextOrFinishLabel);

            vm.NextOrFinishCommand.Execute(null);
            Assert.True(completed);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void StartupWelcomeWindow_StepsThroughAllFivePages_WithoutBindingErrors() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(false);
        using var errors = new BindingErrors();
        var path = Path.Combine(Path.GetTempPath(), $"firestudio-wizard-ui-{Guid.NewGuid():N}.json");
        var store = new SettingsStore(path, NullLogger<SettingsStore>.Instance);
        var window = new StartupWelcomeWindow(store, _ => { })
        {
            ShowActivated = false,
            Left = -10000,
            Top = -10000,
        };
        ControlGalleryTests.ApplyTheme(window.Resources, AppTheme.Forge);
        window.Show();
        try
        {
            var next = Assert.IsAssignableFrom<Button>(window.FindName("PrimaryActionButton"));
            for (var step = 0; step < SetupWizardViewModel.TotalSteps - 1; step++)
            {
                Assert.Equal(step, window.ViewModel.CurrentStep);
                next.Command?.Execute(null);
            }

            Assert.Equal(SetupWizardViewModel.TotalSteps - 1, window.ViewModel.CurrentStep);
            next.Command?.Execute(null);
            Assert.False(window.IsVisible);
            Assert.Empty(errors.Messages);
        }
        finally
        {
            if (window.IsVisible)
                window.Close();
            if (File.Exists(path))
                File.Delete(path);
        }
    });
}
