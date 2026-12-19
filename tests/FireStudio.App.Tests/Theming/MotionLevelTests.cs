using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;

namespace FireStudio.App.Tests.Theming;

// The motion level (None, Low, Medium, High) and what each tier plays (docs/theme.md, section 12).
[Collection(nameof(MotionSettings))]
public class MotionLevelTests
{
    [Theory]
    [InlineData(MotionLevel.None, MotionTier.Feedback, false)]
    [InlineData(MotionLevel.None, MotionTier.Entrance, false)]
    [InlineData(MotionLevel.None, MotionTier.Expressive, false)]
    [InlineData(MotionLevel.Low, MotionTier.Feedback, true)]
    [InlineData(MotionLevel.Low, MotionTier.Entrance, false)]
    [InlineData(MotionLevel.Low, MotionTier.Expressive, false)]
    [InlineData(MotionLevel.Medium, MotionTier.Feedback, true)]
    [InlineData(MotionLevel.Medium, MotionTier.Entrance, true)]
    [InlineData(MotionLevel.Medium, MotionTier.Expressive, false)]
    [InlineData(MotionLevel.High, MotionTier.Feedback, true)]
    [InlineData(MotionLevel.High, MotionTier.Entrance, true)]
    [InlineData(MotionLevel.High, MotionTier.Expressive, true)]
    public void EachLevelPlaysItsTiersAndTheOnesBelow(MotionLevel level, MotionTier tier, bool plays)
    {
        using var motion = MotionSettings.Current.OverrideLevelForTest(level);

        Assert.Equal(plays, MotionSettings.Current.Plays(tier));
        Assert.Equal(level != MotionLevel.None, MotionSettings.Current.IsEnabled);
    }

    [Theory]
    [InlineData(MotionLevel.Low, 140)]
    [InlineData(MotionLevel.Medium, 170)]
    [InlineData(MotionLevel.High, 200)]
    public void LowerLevelsAreQuicker(MotionLevel level, double expectedMs)
    {
        using var motion = MotionSettings.Current.OverrideLevelForTest(level);

        Assert.Equal(expectedMs, MotionSettings.Current.Scaled(MotionTokens.Medium).TimeSpan.TotalMilliseconds, 3);
    }

    [Fact]
    public void ChoosingALevelChangesWhatPlaysAndRaisesChangeEvents()
    {
        var settings = MotionSettings.Current;
        var before = settings.Level;
        var raised = new List<string?>();
        settings.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        try
        {
            settings.Level = MotionLevel.Low;

            Assert.Equal(MotionLevel.Low, settings.Level);
            Assert.Contains(nameof(MotionSettings.Level), raised);
            // Windows' own animation setting caps the choice, so only check what plays when it is on.
            if (settings.WindowsAnimationsEnabled)
            {
                Assert.Equal(MotionLevel.Low, settings.EffectiveLevel);
                Assert.False(settings.Plays(MotionTier.Entrance));
                Assert.Contains(nameof(MotionSettings.EffectiveLevel), raised);
            }
        }
        finally
        {
            settings.Level = before;
        }
    }

    [Fact]
    public void AnInvalidLevelFallsBackToHigh()
    {
        var settings = MotionSettings.Current;
        var before = settings.Level;
        try
        {
            settings.Level = (MotionLevel)42;

            Assert.Equal(MotionLevel.High, settings.Level);
        }
        finally
        {
            settings.Level = before;
        }
    }

    [Theory]
    [InlineData(MotionLevel.None, false)]
    [InlineData(MotionLevel.Low, true)]
    [InlineData(MotionLevel.High, true)]
    public void PressScaleDipsTheButtonOnlyWhenFeedbackPlays(MotionLevel level, bool animates) => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideLevelForTest(level);
        var button = new Button { Width = 100, Height = 30 };
        Motion.SetPressScale(button, true);

        button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        {
            RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
            Source = button,
        });

        if (animates)
        {
            var scale = Assert.IsType<ScaleTransform>(Assert.IsType<TransformGroup>(button.RenderTransform).Children[0]);
            Assert.True(scale.HasAnimatedProperties);
        }
        else
        {
            Assert.Equal(Transform.Identity, button.RenderTransform);
        }
    });

    [Theory]
    [InlineData(MotionLevel.None, false)]
    [InlineData(MotionLevel.Low, false)]
    [InlineData(MotionLevel.Medium, true)]
    [InlineData(MotionLevel.High, true)]
    public void AppearIsAnEntranceAndPlaysOnce(MotionLevel level, bool animates) => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideLevelForTest(level);
        var panel = new Border { Width = 50, Height = 20 };
        Motion.SetAppear(panel, AppearKind.Rise);

        panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));

        Assert.Equal(animates, panel.HasAnimatedProperties);
        panel.BeginAnimation(UIElement.OpacityProperty, null);
        panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Assert.False(panel.HasAnimatedProperties); // a second Loaded does not replay it
    });

    [Theory]
    [InlineData(MotionLevel.Medium, false)]
    [InlineData(MotionLevel.High, true)]
    public void ListItemsRevealOneAfterAnotherOnlyAtHigh(MotionLevel level, bool animates) => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideLevelForTest(level);
        var list = new ListBox { ItemsSource = new[] { "a", "b", "c" }, ItemContainerStyle = RevealStyle() };

        Show(list, () =>
        {
            for (var i = 0; i < 3; i++)
            {
                var item = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(i));
                Assert.Equal(animates, item.HasAnimatedProperties);
            }
        });
    });

    [Fact]
    public void RevealedItemsStartHiddenSoTheyDoNotFlashBeforeTheirTurn() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideLevelForTest(MotionLevel.High);
        var list = new ListBox { ItemsSource = new[] { "a", "b", "c" }, ItemContainerStyle = RevealStyle() };

        Show(list, () =>
        {
            var third = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(2));
            Assert.True(third.Opacity < 1);
        });
    });

    [Theory]
    [InlineData(MotionLevel.Medium, false)]
    [InlineData(MotionLevel.High, true)]
    public void ExpandingATreeNodeRevealsItsChildrenOnlyAtHigh(MotionLevel level, bool animates) => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideLevelForTest(level);
        var node = new TreeViewItem { Header = "Tables", Items = { new TreeViewItem { Header = "ORDERS" } } };
        var tree = new TreeView { Items = { node } };

        Show(tree, () =>
        {
            node.IsExpanded = true;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

            var children = Assert.IsAssignableFrom<UIElement>(node.Template.FindName("ItemsHost", node));
            Assert.Equal(animates, children.HasAnimatedProperties);
        });
    });

    [Theory]
    [InlineData(MotionLevel.Low, false)]
    [InlineData(MotionLevel.Medium, true)]
    public void ChangedStatusTextEasesInFromMediumUp(MotionLevel level, bool animates) => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideLevelForTest(level);
        var text = new TextBlock { Text = "Ready" };
        Motion.SetChangeFade(text, true);

        Show(text, () =>
        {
            text.Text = "Connected";

            Assert.Equal(animates, text.HasAnimatedProperties);
        });
    });

    [Theory]
    [InlineData(MotionLevel.Medium, false)]
    [InlineData(MotionLevel.High, true)]
    public void TheWheelGlidesOnlyAtHigh(MotionLevel level, bool handled) => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideLevelForTest(level);
        var viewer = new ScrollViewer { Height = 100, Content = new Border { Height = 1000 } };
        Motion.SetSmoothScroll(viewer, true);

        Show(viewer, () =>
        {
            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent, Source = viewer };
            viewer.RaiseEvent(wheel);

            Assert.Equal(handled, wheel.Handled);
        });
    });


    [Fact]
    public void AppearRunsToItsEndStateAndHandsTheOpacityBack() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideLevelForTest(MotionLevel.High);
        var panel = new Border { Width = 50, Height = 20 };
        Motion.SetAppear(panel, AppearKind.Rise);

        Show(panel, () =>
        {
            WaitFor(() => !panel.HasAnimatedProperties);

            Assert.Equal(1, panel.Opacity);
            var shift = Assert.IsType<TranslateTransform>(Assert.IsType<TransformGroup>(panel.RenderTransform).Children[1]);
            Assert.Equal(0, shift.Y);
        });
    });

    [Fact]
    public void PressScaleDipsThenSpringsBackToFullSize() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideLevelForTest(MotionLevel.High);
        var button = new Button { Width = 100, Height = 30, Content = "Run" };
        Motion.SetPressScale(button, true);

        Show(button, () =>
        {
            button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent, Source = button });
            var scale = Assert.IsType<ScaleTransform>(Assert.IsType<TransformGroup>(button.RenderTransform).Children[0]);
            WaitFor(() => scale.ScaleX < 0.96);

            button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent, Source = button });
            WaitFor(() => Math.Abs(scale.ScaleX - 1) < 0.001 && Math.Abs(scale.ScaleY - 1) < 0.001);
        });
    });

    [Fact]
    public void RevealedItemsEndFullyVisibleAndInPlace() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideLevelForTest(MotionLevel.High);
        var list = new ListBox { ItemsSource = new[] { "a", "b", "c" }, ItemContainerStyle = RevealStyle() };

        Show(list, () =>
        {
            var items = Enumerable.Range(0, 3).Select(i => Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(i))).ToList();
            WaitFor(() => items.All(item => !item.HasAnimatedProperties));

            Assert.All(items, item => Assert.Equal(1, item.Opacity));
        });
    });

    [Fact]
    public void TheWheelMovesTheViewerSmoothlyToItsTarget() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideLevelForTest(MotionLevel.High);
        var viewer = new ScrollViewer { Height = 100, Content = new Border { Height = 1000 } };
        Motion.SetSmoothScroll(viewer, true);

        Show(viewer, () =>
        {
            viewer.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent, Source = viewer });

            WaitFor(() => viewer.VerticalOffset > 71.999);
            Assert.Equal(72, viewer.VerticalOffset, 1);
        });
    });

    private static void WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The animation did not finish.");
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(16);
        }
    }

    private static Style RevealStyle()
    {
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Motion.ItemRevealProperty, true));
        return style;
    }

    private static void Show(UIElement content, Action check)
    {
        var window = new Window { Content = content, Width = 400, Height = 300, ShowActivated = false, Left = -10000, Top = -10000 };
        ControlGalleryTests.ApplyTheme(window.Resources, AppTheme.Merlot);
        try
        {
            window.Show();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            check();
        }
        finally
        {
            window.Close();
        }
    }
}
