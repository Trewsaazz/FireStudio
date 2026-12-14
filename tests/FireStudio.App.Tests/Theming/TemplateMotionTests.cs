using System.Windows;
using System.Windows.Automation;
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

    [Fact]
    public void Disclosure_ShowsItsFirstStateWithoutTurning() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(true);
        var open = new Expander { Header = "Match key", Content = "ID", IsExpanded = true };
        var closed = new Expander { Header = "Omitted columns", Content = "Notes" };
        Show(new StackPanel { Children = { open, closed } }, () =>
        {
            Assert.Equal(90, DisclosureChevron(open).Angle);
            Assert.Equal(0, DisclosureChevron(closed).Angle);
            Assert.Equal(Visibility.Visible, Part<ContentPresenter>(open, "ExpandSite").Visibility);
            Assert.Equal(Visibility.Collapsed, Part<ContentPresenter>(closed, "ExpandSite").Visibility);
        });
    });

    [Fact]
    public void Disclosure_ShowsTheOpenChevronDuringLayoutWithoutARenderTick() => Sta.Run(() =>
    {
        var disclosure = new Expander { Header = "Match key", Content = "ID", IsExpanded = true };
        ControlGalleryTests.ApplyTheme(disclosure.Resources, AppTheme.Merlot);
        disclosure.Measure(new Size(400, 300));
        disclosure.Arrange(new Rect(disclosure.DesiredSize));
        disclosure.UpdateLayout();

        var header = Part<ToggleButton>(disclosure, "HeaderSite");
        var animated = Part<Icon>(header, "Chevron");
        var expanded = Part<Icon>(header, "StaticExpandedChevron");
        Assert.Equal(Visibility.Hidden, animated.Visibility);
        Assert.Equal(Visibility.Visible, expanded.Visibility);
        Assert.Same(disclosure.FindResource("Icon.ChevronDown"), expanded.Glyph);

        disclosure.IsExpanded = false;
        Assert.Equal(Visibility.Visible, animated.Visibility);
        Assert.Equal(Visibility.Collapsed, expanded.Visibility);
    });

    [Fact]
    public void Disclosure_TurnsInBothDirections() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(true);
        var disclosure = new Expander { Header = "Match key", Content = "ID" };
        Show(disclosure, () =>
        {
            var header = Part<ToggleButton>(disclosure, "HeaderSite");
            var chevron = DisclosureChevron(disclosure);
            Assert.False(Snaps(header, () => disclosure.IsExpanded = true));
            Assert.True(chevron.HasAnimatedProperties);
            Assert.InRange(chevron.Angle, 0, 89.99);
            WaitFor(() => chevron.Angle == 90);

            Assert.False(Snaps(header, () => disclosure.IsExpanded = false));
            Assert.True(chevron.HasAnimatedProperties);
            Assert.InRange(chevron.Angle, 0.01, 90);
            WaitFor(() => chevron.Angle == 0);
        });
    });

    [Fact]
    public void Disclosure_SnapsInBothDirectionsWithReducedMotion() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(false);
        var disclosure = new Expander { Header = "Match key", Content = "ID" };
        Show(disclosure, () =>
        {
            var header = Part<ToggleButton>(disclosure, "HeaderSite");
            var chevron = DisclosureChevron(disclosure);
            Assert.True(Snaps(header, () => disclosure.IsExpanded = true));
            NextFrame();
            Assert.Equal(90, chevron.Angle);

            Assert.True(Snaps(header, () => disclosure.IsExpanded = false));
            NextFrame();
            Assert.Equal(0, chevron.Angle);
        });
    });

    [Fact]
    public void Disclosure_HeaderKeepsFocusAndTogglesWithSpaceAndAutomation() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(false);
        var disclosure = new Expander { Header = "Match key", Content = "ID" };
        AutomationProperties.SetName(disclosure, "Choose match key columns");
        Show(disclosure, () =>
        {
            var header = Part<ToggleButton>(disclosure, "HeaderSite");
            var content = Part<ContentPresenter>(disclosure, "ExpandSite");
            var peer = new ToggleButtonAutomationPeer(header);
            var toggle = Assert.IsAssignableFrom<IToggleProvider>(peer.GetPattern(PatternInterface.Toggle));
            Assert.Equal("Choose match key columns", peer.GetName());
            Assert.Same(header, Keyboard.Focus(header));
            var source = PresentationSource.FromVisual(header)!;

            header.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = Keyboard.KeyDownEvent });
            header.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = Keyboard.KeyUpEvent });
            Assert.True(disclosure.IsExpanded);
            Assert.Equal(Visibility.Visible, content.Visibility);
            Assert.True(header.IsKeyboardFocused);
            NextFrame();
            Assert.Equal(0.10, Part<Border>(header, "FocusLayer").Opacity);

            toggle.Toggle();
            Assert.False(disclosure.IsExpanded);
            Assert.Equal(Visibility.Collapsed, content.Visibility);
            Assert.True(header.IsKeyboardFocused);

            disclosure.IsEnabled = false;
            Assert.False(header.IsEnabled);
            Assert.Throws<ElementNotEnabledException>(toggle.Toggle);
            Assert.False(disclosure.IsExpanded);
        });
    });

    [Theory]
    [InlineData(ExpandDirection.Down, Dock.Top)]
    [InlineData(ExpandDirection.Up, Dock.Bottom)]
    [InlineData(ExpandDirection.Left, Dock.Right)]
    [InlineData(ExpandDirection.Right, Dock.Left)]
    public void Disclosure_HonorsExpandDirectionAndTemplates(ExpandDirection direction, Dock headerDock) => Sta.Run(() =>
    {
        var headerTemplate = new DataTemplate();
        var contentTemplate = new DataTemplate();
        var disclosure = new Expander
        {
            Header = "Match key", HeaderTemplate = headerTemplate, Content = "ID", ContentTemplate = contentTemplate,
            ExpandDirection = direction, IsExpanded = true,
        };
        Show(disclosure, () =>
        {
            var header = Part<ToggleButton>(disclosure, "HeaderSite");
            var content = Part<ContentPresenter>(disclosure, "ExpandSite");
            Assert.Equal(headerDock, DockPanel.GetDock(header));
            Assert.Same(headerTemplate, header.ContentTemplate);
            Assert.Same(contentTemplate, content.ContentTemplate);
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
    public void Inputs_ShowTheFocusRingOnlyWithKeyboardFocus(Type type, bool motionOn) => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(motionOn);
        var input = (Control)Activator.CreateInstance(type)!;
        var other = new Button { Content = "Elsewhere" };

        Show(new StackPanel { Children = { input, other } }, () =>
        {
            var ring = Part<UIElement>(input, "Ring");
            Assert.Equal(0, ring.Opacity);

            Assert.Equal(!motionOn, Snaps(input, () => Keyboard.Focus(input)));
            Assert.True(input.IsKeyboardFocused);
            WaitFor(() => ring.Opacity == 1);
            Assert.Equal(Visibility.Visible, ring.Visibility);

            Assert.True(Snaps(input, () => Keyboard.Focus(other)));
            NextFrame();
            Assert.Equal(0, ring.Opacity);
            Assert.Equal(Visibility.Collapsed, ring.Visibility);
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

    private static RotateTransform DisclosureChevron(Expander disclosure) =>
        Part<RotateTransform>(Part<ToggleButton>(disclosure, "HeaderSite"), "ChevronAngle");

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
