using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using FireStudio.App.Connections;
using FireStudio.App.Features.Welcome;
using FireStudio.App.Licensing;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;

namespace FireStudio.App.Tests.Features.Welcome;

// MotionSettings.Current is process-wide, so these share its collection with the other motion tests.
[Collection(nameof(MotionSettings))]
public sealed class WelcomeViewTests : IDisposable
{
    private readonly TempSavedConnections _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void WelcomeView_RendersInBothThemesWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        _temp.Saved.Add(new SavedConnection { Name = "Employee", IsLocal = true, Database = "C:/data/employee.fdb", IsProduction = true });
        var vm = WelcomeFixtures.Create(_temp);

        var view = new WelcomeView { DataContext = vm, Width = 900, Height = 700 };
        ControlGalleryTests.ApplyTheme(view.Resources, theme);
        view.Measure(new Size(900, 700));
        view.Arrange(new Rect(0, 0, 900, 700));
        view.UpdateLayout();

        Assert.Empty(errors.Messages);
    });

    // Until a key is active the page asks for one, with how the trial stands (known-bugs #7).
    [Theory]
    [InlineData(LicenseState.Trial, true)]
    [InlineData(LicenseState.TrialEnded, true)]
    [InlineData(LicenseState.Expired, true)]
    [InlineData(LicenseState.Valid, false)]
    public void LicensePanel_ShowsUntilAKeyIsActive(LicenseState state, bool shown) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var status = new LicenseStatus(state, Holder: "Acme Corp", ExpiresOn: new DateOnly(2027, 12, 31),
            TrialEndsOn: DateOnly.FromDateTime(DateTime.Today).AddDays(state == LicenseState.Trial ? 9 : -2));
        var vm = WelcomeFixtures.Create(_temp, new StandingLicense(status));
        var view = new WelcomeView { DataContext = vm, Width = 900, Height = 900 };
        ControlGalleryTests.ApplyTheme(view.Resources, AppTheme.Merlot);
        view.Measure(new Size(900, 900));
        view.Arrange(new Rect(0, 0, 900, 900));
        view.UpdateLayout();

        var panel = Assert.IsAssignableFrom<FrameworkElement>(view.FindName("LicensePanel"));
        Assert.Equal(shown ? Visibility.Visible : Visibility.Collapsed, panel.Visibility);
        if (shown)
            Assert.Equal(vm.TrialReminder, Assert.IsAssignableFrom<System.Windows.Controls.TextBlock>(view.FindName("TrialReminderText")).Text);
        Assert.Empty(errors.Messages);
    });

    // The main actions are rounded rectangles with the app's button corners, not pills.
    [Theory]
    [InlineData("ConnectButton")]
    [InlineData("OpenFileButton")]
    public void MainActions_HaveTheAppsButtonCorners(string name) => Sta.Run(() =>
    {
        var view = new WelcomeView { DataContext = WelcomeFixtures.Create(_temp), Width = 800, Height = 600 };
        ControlGalleryTests.ApplyTheme(view.Resources, AppTheme.Merlot);
        view.Measure(new Size(800, 600));
        view.Arrange(new Rect(0, 0, 800, 600));
        view.UpdateLayout();

        var button = Assert.IsAssignableFrom<System.Windows.Controls.Button>(view.FindName(name));
        var surface = Assert.IsAssignableFrom<System.Windows.Controls.Border>(button.Template.FindName("Surface", button));
        Assert.Equal((CornerRadius)view.FindResource("Radius.Control"), surface.CornerRadius);
        Assert.True(surface.CornerRadius.TopLeft < button.ActualHeight / 2, "The button is drawn as a pill.");
    });

    [Fact]
    public void HeroGlow_HidesWhenReducedMotionIsActive() => Sta.Run(() =>
    {
        using var scope = MotionSettings.Current.OverrideForTest(false);
        var view = new WelcomeView { DataContext = WelcomeFixtures.Create(_temp), Width = 800, Height = 600 };
        ControlGalleryTests.ApplyTheme(view.Resources, AppTheme.Merlot);
        view.Measure(new Size(800, 600));
        view.Arrange(new Rect(0, 0, 800, 600));
        view.UpdateLayout();

        var heroGlow = Assert.IsAssignableFrom<FrameworkElement>(view.FindName("HeroGlow"));
        Assert.Equal(Visibility.Collapsed, heroGlow.Visibility);
    });

    [Fact]
    public void HeroGlow_DriftsWhileShown_AndStopsWithReducedMotionOrWhenHidden() => Sta.Run(() =>
    {
        using var scope = MotionSettings.Current.OverrideForTest(true);
        var view = new WelcomeView { DataContext = WelcomeFixtures.Create(_temp) };
        var window = Show(view);
        try
        {
            var drift = (TranslateTransform)view.FindName("GlowDrift");
            Assert.True(drift.HasAnimatedProperties);

            using (MotionSettings.Current.OverrideForTest(false))
            {
                Assert.False(drift.HasAnimatedProperties);
                Assert.Equal(Visibility.Collapsed, ((FrameworkElement)view.FindName("HeroGlow")).Visibility);
            }
            Assert.True(drift.HasAnimatedProperties);

            window.Content = null;
            Pump();
            Assert.False(drift.HasAnimatedProperties);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Entrance_PlaysOnceWhenFirstShown_NotWhenTheTabComesBack() => Sta.Run(() =>
    {
        using var scope = MotionSettings.Current.OverrideForTest(true);
        var view = new WelcomeView { DataContext = WelcomeFixtures.Create(_temp) };
        var window = Show(view);
        try
        {
            var content = (FrameworkElement)view.FindName("ContentRoot");
            Assert.IsType<TranslateTransform>(content.RenderTransform);

            // Another tab takes its place, then it comes back: no second entrance.
            window.Content = null;
            Pump();
            content.BeginAnimation(UIElement.OpacityProperty, null);
            content.RenderTransform = Transform.Identity;
            window.Content = view;
            Pump();

            Assert.Same(Transform.Identity, content.RenderTransform);
            Assert.False(content.HasAnimatedProperties);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Entrance_IsSkippedWithReducedMotion() => Sta.Run(() =>
    {
        using var scope = MotionSettings.Current.OverrideForTest(false);
        var view = new WelcomeView { DataContext = WelcomeFixtures.Create(_temp) };
        var window = Show(view);
        try
        {
            var content = (FrameworkElement)view.FindName("ContentRoot");
            Assert.Same(Transform.Identity, content.RenderTransform);
            Assert.False(content.HasAnimatedProperties);
        }
        finally
        {
            window.Close();
        }
    });

    private static Window Show(WelcomeView view)
    {
        var window = new Window { Content = view, Width = 900, Height = 700, ShowActivated = false, Left = -10000, Top = -10000 };
        ControlGalleryTests.ApplyTheme(window.Resources, AppTheme.Merlot);
        window.Show();
        Pump();
        return window;
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

    private sealed class StandingLicense(LicenseStatus current) : ILicenseService
    {
        public LicenseStatus Current => current;

        public event EventHandler<LicenseStatus>? Changed { add { } remove { } }

        public Task<LicenseStatus> ActivateAsync(string licenseKey, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LicenseStatus(LicenseState.BackendUnavailable));
    }
}
