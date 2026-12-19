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

            var continueButton = Assert.IsAssignableFrom<Button>(window.FindName("ContinueButton"));
            continueButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(window.IsVisible);
            Assert.Empty(errors.Messages);
        }
        finally
        {
            if (window.IsVisible)
                window.Close();
        }
    });
}
