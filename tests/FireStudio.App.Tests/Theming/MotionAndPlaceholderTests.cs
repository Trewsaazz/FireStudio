using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;

namespace FireStudio.App.Tests.Theming;

// MotionSettings.Current is process-wide, so tests that override it must not run in parallel.
[Collection(nameof(MotionSettings))]
public class MotionAndPlaceholderTests
{
    [Fact]
    public void MotionSettings_OverrideForTest_TogglesIsEnabledAndRaisesPropertyChanged()
    {
        var raised = 0;
        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MotionSettings.IsEnabled))
                raised++;
        }

        MotionSettings.Current.PropertyChanged += OnChanged;
        try
        {
            using (MotionSettings.Current.OverrideForTest(false))
            {
                Assert.False(MotionSettings.Current.IsEnabled);
                using (MotionSettings.Current.OverrideForTest(true))
                {
                    Assert.True(MotionSettings.Current.IsEnabled);
                }
                Assert.False(MotionSettings.Current.IsEnabled);
            }
            Assert.True(raised >= 2);
        }
        finally
        {
            MotionSettings.Current.PropertyChanged -= OnChanged;
        }
    }

    [Fact]
    public void ProgressBar_UsesReducedIndicatorWhenMotionIsOff() => Sta.Run(() =>
    {
        using var scope = MotionSettings.Current.OverrideForTest(false);
        var bar = new ProgressBar { IsIndeterminate = true, Width = 120, Height = 4 };
        ControlGalleryTests.ApplyTheme(bar.Resources, AppTheme.Merlot);
        bar.ApplyTemplate();
        bar.Measure(new Size(120, 4));
        bar.Arrange(new Rect(0, 0, 120, 4));
        bar.UpdateLayout();

        var sweep = (UIElement)bar.Template.FindName("Sweep", bar);
        var reduced = (UIElement)bar.Template.FindName("ReducedIndicator", bar);

        Assert.Equal(Visibility.Collapsed, sweep.Visibility);
        Assert.Equal(Visibility.Visible, reduced.Visibility);
    });

    [Fact]
    public void Placeholder_TracksEmptyStateForTextBoxAndPasswordBox() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var box = new TextBox();
        ControlGalleryTests.ApplyTheme(box.Resources, AppTheme.Merlot);
        Placeholder.SetText(box, "Filter rows");
        box.ApplyTemplate();

        Assert.True(Placeholder.GetIsVisible(box));

        box.Text = "abc";
        Assert.False(Placeholder.GetIsVisible(box));

        box.Text = string.Empty;
        Assert.True(Placeholder.GetIsVisible(box));

        var password = new PasswordBox();
        ControlGalleryTests.ApplyTheme(password.Resources, AppTheme.Merlot);
        Placeholder.SetText(password, "Password");
        password.ApplyTemplate();

        Assert.True(Placeholder.GetIsVisible(password));
        password.Password = "secret";
        Assert.False(Placeholder.GetIsVisible(password));

        Assert.Empty(errors.Messages);
    });

    [Fact]
    public void DialogEntrance_SkipsAnimationWhenReducedMotionIsActive() => Sta.Run(() =>
    {
        using var scope = MotionSettings.Current.OverrideForTest(false);
        var content = new Border();
        var window = new Window { Content = content, Width = 200, Height = 120, ShowActivated = false, Left = -10000, Top = -10000 };
        Motion.SetDialogEntrance(window, true);

        window.Show();
        try
        {
            Assert.Equal(1.0, content.Opacity);
            Assert.Equal(Transform.Identity, content.RenderTransform);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void DialogEntrance_AppliesScaleTransformWhenMotionIsEnabled() => Sta.Run(() =>
    {
        using var scope = MotionSettings.Current.OverrideForTest(true);
        var content = new Border();
        var window = new Window { Content = content, Width = 200, Height = 120, ShowActivated = false, Left = -10000, Top = -10000 };
        Motion.SetDialogEntrance(window, true);

        window.Show();
        try
        {
            Assert.IsType<ScaleTransform>(content.RenderTransform);
            Assert.Equal(new Point(0.5, 0.5), content.RenderTransformOrigin);
        }
        finally
        {
            window.Close();
        }
    });
}
