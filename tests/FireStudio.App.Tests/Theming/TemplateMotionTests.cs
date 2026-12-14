using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;

namespace FireStudio.App.Tests.Theming;

// The control templates' state changes (docs/theme.md, section 12): the first state shows without
// a transition; later changes transition unless reduced motion is on, which applies them at once.
// A visual state group reports the change at once when it snaps, and only when the transition has
// finished otherwise, which tells the two apart without timing.
[Collection(nameof(MotionSettings))]
public class TemplateMotionTests
{
    [Fact]
    public void ToggleSwitch_ShowsItsStateWithoutSlidingIn() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(true);
        var on = Switch(isChecked: true);
        var off = Switch(isChecked: false);

        Show(new StackPanel { Children = { on, off } }, () =>
        {
            Assert.Equal(14, Part<TranslateTransform>(on, "KnobSlide").X);
            Assert.Equal(0, Part<TranslateTransform>(off, "KnobSlide").X);
        });
    });

    [Fact]
    public void ToggleSwitch_SlidesWhenToggled() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(true);
        var toggle = Switch(isChecked: true);

        Show(toggle, () =>
        {
            var knob = Part<TranslateTransform>(toggle, "KnobSlide");

            Assert.False(Snaps(toggle, () => toggle.IsChecked = false));
            Assert.True(knob.HasAnimatedProperties);
            WaitFor(() => knob.X == 0);

            Assert.False(Snaps(toggle, () => toggle.IsChecked = true));
            WaitFor(() => knob.X == 14);
        });
    });

    [Fact]
    public void ToggleSwitch_JumpsWithReducedMotion() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(false);
        var toggle = Switch(isChecked: true);

        Show(toggle, () =>
        {
            var knob = Part<TranslateTransform>(toggle, "KnobSlide");

            Assert.True(Snaps(toggle, () => toggle.IsChecked = false));
            NextFrame();
            Assert.Equal(0, knob.X);

            Assert.True(Snaps(toggle, () => toggle.IsChecked = true));
            NextFrame();
            Assert.Equal(14, knob.X);
        });
    });

    [Fact]
    public void TreeExpander_ShowsOpenNodesTurned_AndTurnsWhenANodeOpens() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(true);
        var open = new TreeViewItem { Header = "Tables", IsExpanded = true, Items = { new TreeViewItem { Header = "EMPLOYEE" } } };
        var closed = new TreeViewItem { Header = "Views", Items = { new TreeViewItem { Header = "PHONE_LIST" } } };

        Show(new TreeView { Items = { open, closed } }, () =>
        {
            Assert.Equal(90, Chevron(open).Angle);
            Assert.Equal(0, Chevron(closed).Angle);

            Assert.False(Snaps(Expander(closed), () => closed.IsExpanded = true));
            Assert.True(Chevron(closed).HasAnimatedProperties, "The chevron did not start turning.");
            WaitFor(() => Chevron(closed).Angle == 90);

            Assert.False(Snaps(Expander(open), () => open.IsExpanded = false));
            WaitFor(() => Chevron(open).Angle == 0);
        });
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Disclosure_ShowsInitialStateAndFollowsReducedMotion(bool motionOn) => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(motionOn);
        var open = new Expander { Header = "Match key", IsExpanded = true, Content = new TextBlock { Text = "ID" } };
        var closed = new Expander { Header = "Advanced options" };

        Show(new StackPanel { Children = { open, closed } }, () =>
        {
            var header = Part<ToggleButton>(open, "HeaderSite");
            var glyph = Part<RotateTransform>(header, "ChevronAngle");
            var content = Part<ContentPresenter>(open, "ExpandSite");
            var toggle = Assert.IsAssignableFrom<IToggleProvider>(
                new ToggleButtonAutomationPeer(header).GetPattern(PatternInterface.Toggle));

            Assert.True(header.Focusable);
            Assert.Equal(90, glyph.Angle);
            Assert.Equal(0, Part<RotateTransform>(Part<ToggleButton>(closed, "HeaderSite"), "ChevronAngle").Angle);
            Assert.Equal(Visibility.Visible, content.Visibility);

            Assert.Equal(!motionOn, Snaps(header, toggle.Toggle));
            Assert.False(open.IsExpanded);
            Assert.Equal(Visibility.Collapsed, content.Visibility);
            WaitFor(() => glyph.Angle == 0);

            Assert.Equal(!motionOn, Snaps(header, () => open.IsExpanded = true));
            Assert.Equal(Visibility.Visible, content.Visibility);
            WaitFor(() => glyph.Angle == 90);
        });
    });

    [Fact]
    public void TabLine_ShowsOnTheSelectedTab_AndMovesAtOnceWithReducedMotion() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(false);
        var first = new TabItem { Header = "Results", Content = new Border() };
        var second = new TabItem { Header = "Plan", Content = new Border() };

        Show(new TabControl { Items = { first, second } }, () =>
        {
            AssertLine(first, selected: true);
            AssertLine(second, selected: false);

            Assert.True(Snaps(second, () => second.IsSelected = true));
            NextFrame();

            AssertLine(first, selected: false);
            AssertLine(second, selected: true);
        });
    });

    [Fact]
    public void TabLine_GrowsInOnTheNewTab_AndLeavesTheOldOneAtOnce() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(true);
        var first = new TabItem { Header = "Results", Content = new Border() };
        var second = new TabItem { Header = "Plan", Content = new Border() };

        Show(new TabControl { Items = { first, second } }, () =>
        {
            AssertLine(first, selected: true);

            var firstSnapped = false;
            Assert.False(Snaps(second, () => firstSnapped = Snaps(first, () => second.IsSelected = true)));
            Assert.True(firstSnapped);
            Assert.True(Part<UIElement>(second, "Line").HasAnimatedProperties);

            WaitFor(() => Part<UIElement>(second, "Line").Opacity == 1);
            AssertLine(first, selected: false);
            AssertLine(second, selected: true);
        });
    });

    [Fact]
    public void ActivityBar_ShowsTheOpenPanelsBar_GrowingInWhenOpened() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(true);
        var open = Activity(isChecked: true);
        var closed = Activity(isChecked: false);

        Show(new StackPanel { Children = { open, closed } }, () =>
        {
            Assert.Equal(1, Part<UIElement>(open, "Bar").Opacity);
            Assert.Equal(1, Part<ScaleTransform>(open, "BarScale").ScaleY);
            Assert.Equal(0, Part<UIElement>(closed, "Bar").Opacity);

            Assert.True(Snaps(open, () => open.IsChecked = false));
            NextFrame();
            Assert.Equal(0, Part<UIElement>(open, "Bar").Opacity);

            Assert.False(Snaps(closed, () => closed.IsChecked = true));
            WaitFor(() => Part<UIElement>(closed, "Bar").Opacity == 1);
            Assert.Equal(1, Part<ScaleTransform>(closed, "BarScale").ScaleY);
        });
    });

    [Theory]
    [InlineData(typeof(TextBox), true)]
    [InlineData(typeof(TextBox), false)]
    [InlineData(typeof(PasswordBox), true)]
    [InlineData(typeof(PasswordBox), false)]
    public void Inputs_GrowBottomIndicatorOnFocus_AndSnapWithReducedMotion(Type type, bool motionOn) => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(motionOn);
        var input = (Control)Activator.CreateInstance(type)!;
        var other = new Button { Content = "Elsewhere" };

        Show(new StackPanel { Children = { input, other } }, () =>
        {
            var indicator = Part<UIElement>(input, "FocusIndicator");
            var scale = Part<ScaleTransform>(input, "FocusScale");
            Assert.Equal(0, indicator.Opacity);
            Assert.Equal(0, scale.ScaleX);

            Assert.Equal(!motionOn, Snaps(input, () => Keyboard.Focus(input)));
            Assert.True(input.IsKeyboardFocused);
            WaitFor(() => indicator.Opacity == 1 && scale.ScaleX == 1);

            Assert.True(Snaps(input, () => Keyboard.Focus(other)));
            NextFrame();
            Assert.Equal(0, indicator.Opacity);
            Assert.Equal(0, scale.ScaleX);
        });
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ComboBox_RotatesChevronOnOpenAndClose(bool motionOn) => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(motionOn);
        var combo = new ComboBox { Items = { "UTF8", "WIN1252" }, SelectedIndex = 0 };

        Show(combo, () =>
        {
            var toggle = Part<ToggleButton>(combo, "Toggle");
            var chevron = Part<RotateTransform>(toggle, "ChevronAngle");
            Assert.Equal(0, chevron.Angle);

            Assert.Equal(!motionOn, Snaps(toggle, () => combo.IsDropDownOpen = true));
            WaitFor(() => chevron.Angle == 180);

            Assert.Equal(!motionOn, Snaps(toggle, () => combo.IsDropDownOpen = false));
            WaitFor(() => chevron.Angle == 0);
        });
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StateLayer_AnimatesHoverInAndOut_AndSnapsWithReducedMotion(bool motionOn) => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(motionOn);
        var layer = new StateLayer { Width = 80, Height = 32, Background = Brushes.White };

        Show(layer, () =>
        {
            var tone = Part<Border>(layer, "Tone");
            Assert.Equal(0, tone.Opacity);

            Assert.Equal(!motionOn, Snaps(layer, () => layer.State = InteractionState.Hover));
            WaitFor(() => Math.Abs(tone.Opacity - 0.08) < 0.001);

            Assert.Equal(!motionOn, Snaps(layer, () => layer.State = InteractionState.Rest));
            WaitFor(() => tone.Opacity == 0);
        });
    });

    [Fact]
    public void StateLayer_UpdatesColorOnLivePaletteSwapWhileHovering() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(false);
        var button = new Button { Content = "Compare" };
        var window = new Window { Content = button, Width = 300, Height = 200, ShowActivated = false, Left = -10000, Top = -10000 };
        ControlGalleryTests.ApplyTheme(window.Resources, AppTheme.Forge);
        try
        {
            window.Show();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

            var layer = Part<StateLayer>(button, "StateLayer");
            layer.State = InteractionState.Hover;
            NextFrame();

            var forgeText = ((SolidColorBrush)window.FindResource("Brush.Text.Primary")).Color;
            Assert.Equal(forgeText, ((SolidColorBrush)layer.Background).Color);

            new ThemeService(window.Resources).Apply(AppTheme.Linen);
            NextFrame();

            var linenText = ((SolidColorBrush)window.FindResource("Brush.Text.Primary")).Color;
            Assert.NotEqual(forgeText, linenText);
            Assert.Equal(linenText, ((SolidColorBrush)layer.Background).Color);
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PopupEntrance_RespectsReducedMotion(bool motionOn) => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(motionOn);
        var child = new Border { Width = 100, Height = 60, Background = Brushes.Gray };
        var popup = new Popup { Child = child, Placement = PlacementMode.Bottom, StaysOpen = true };
        Motion.SetPopupEntrance(popup, true);

        Show(new Grid { Children = { popup } }, () =>
        {
            popup.IsOpen = true;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

            if (motionOn)
            {
                Assert.True(child.HasAnimatedProperties || child.Opacity == 1);
                WaitFor(() => child.Opacity == 1);
            }
            else
            {
                Assert.False(child.HasAnimatedProperties);
                Assert.Equal(1, child.Opacity);
            }
            popup.IsOpen = false;
        });
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ActivityLine_RunsAndCompletes_WithAndWithoutReducedMotion(bool motionOn) => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(motionOn);
        var line = new ActivityLine { Width = 300 };

        var peer = UIElementAutomationPeer.CreatePeerForElement(line);
        Assert.NotNull(peer);
        Assert.False(peer.IsControlElement());
        Assert.False(peer.IsContentElement());

        Show(line, () =>
        {
            var root = Part<FrameworkElement>(line, "PART_Root");
            var segment = Part<FrameworkElement>(line, "PART_Segment");
            var fullBar = Part<FrameworkElement>(line, "PART_FullBar");

            Assert.Equal(Visibility.Collapsed, root.Visibility);

            line.IsRunning = true;
            NextFrame();
            Assert.Equal(Visibility.Visible, root.Visibility);
            Assert.Equal(1, root.Opacity);
            if (motionOn)
            {
                Assert.Equal(Visibility.Visible, segment.Visibility);
                Assert.Equal(Visibility.Collapsed, fullBar.Visibility);
            }
            else
            {
                Assert.Equal(Visibility.Collapsed, segment.Visibility);
                Assert.Equal(Visibility.Visible, fullBar.Visibility);
            }

            line.IsRunning = false;
            if (motionOn)
            {
                Assert.Equal(Visibility.Visible, fullBar.Visibility);
                WaitFor(() => root.Visibility == Visibility.Collapsed);
            }
            else
            {
                NextFrame();
                Assert.Equal(Visibility.Collapsed, root.Visibility);
            }
        });
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ResultEntrance_AndPaneFadeIn_RespectReducedMotion(bool motionOn) => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(motionOn);
        var result = new Border { Width = 100, Height = 24, Visibility = Visibility.Collapsed };
        var pane = new Border { Width = 100, Height = 24, Visibility = Visibility.Collapsed };
        Motion.SetResultEntrance(result, true);
        Motion.SetPaneFadeIn(pane, true);

        Show(new StackPanel { Children = { result, pane } }, () =>
        {
            result.Visibility = Visibility.Visible;
            pane.Visibility = Visibility.Visible;
            if (motionOn)
            {
                Assert.True(result.HasAnimatedProperties || result.Opacity == 1);
                Assert.True(pane.HasAnimatedProperties || pane.Opacity == 1);
                WaitFor(() => result.Opacity == 1 && pane.Opacity == 1);
            }
            else
            {
                Assert.False(result.HasAnimatedProperties);
                Assert.False(pane.HasAnimatedProperties);
                Assert.Equal(1, result.Opacity);
                Assert.Equal(1, pane.Opacity);
            }
        });
    });

    private static CheckBox Switch(bool isChecked)
    {
        var toggle = new CheckBox { Content = "Check SQL as you type", IsChecked = isChecked };
        toggle.SetResourceReference(FrameworkElement.StyleProperty, "CheckBox.Toggle");
        return toggle;
    }

    private static ToggleButton Activity(bool isChecked)
    {
        var button = new ToggleButton { Content = "E", IsChecked = isChecked };
        button.SetResourceReference(FrameworkElement.StyleProperty, "ToggleButton.Activity");
        return button;
    }

    private static ToggleButton Expander(TreeViewItem item) => Part<ToggleButton>(item, "Expander");

    private static RotateTransform Chevron(TreeViewItem item) => Part<RotateTransform>(Expander(item), "ChevronAngle");

    private static void AssertLine(TabItem tab, bool selected)
    {
        Assert.Equal(selected ? 1 : 0, Part<UIElement>(tab, "Line").Opacity);
        if (selected)
            Assert.Equal(1, Part<ScaleTransform>(tab, "LineScale").ScaleX);
    }

    private static T Part<T>(Control control, string name) where T : class =>
        Assert.IsAssignableFrom<T>(control.Template.FindName(name, control));

    // Runs the change and tells whether the control's visual state changed at once (a snap)
    // rather than starting a transition.
    private static bool Snaps(Control control, Action change)
    {
        var root = (FrameworkElement)VisualTreeHelper.GetChild(control, 0);
        var groups = VisualStateManager.GetVisualStateGroups(root).Cast<VisualStateGroup>().ToList();
        Assert.NotEmpty(groups);

        var changing = 0;
        var changed = 0;
        void OnChanging(object? sender, VisualStateChangedEventArgs e) => changing++;
        void OnChanged(object? sender, VisualStateChangedEventArgs e) => changed++;
        groups.ForEach(group => { group.CurrentStateChanging += OnChanging; group.CurrentStateChanged += OnChanged; });
        try
        {
            change();
        }
        finally
        {
            groups.ForEach(group => { group.CurrentStateChanging -= OnChanging; group.CurrentStateChanged -= OnChanged; });
        }

        Assert.True(changing > 0, "The control's visual state did not change.");
        return changed == changing;
    }

    // Shows the content in a themed window (off screen), runs the checks, then closes it.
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

    // A state change without a transition lands on the next rendered frame: wait for two, so the
    // animation clocks have ticked at least once since the change.
    private static void NextFrame()
    {
        var frames = 0;
        var frame = new DispatcherFrame();
        void OnRendering(object? sender, EventArgs e)
        {
            if (++frames == 2)
                frame.Continue = false;
        }

        CompositionTarget.Rendering += OnRendering;
        var timeout = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Normal,
            (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        try
        {
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            timeout.Stop();
            CompositionTarget.Rendering -= OnRendering;
        }
        Assert.Equal(2, frames);
    }

    // Lets the dispatcher run animations until the condition holds (fails after five seconds).
    private static void WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The transition did not finish.");
            NextFrame();
        }
    }
}
