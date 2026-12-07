using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace FireStudio.App.Theming;

// Entrance transitions from code (docs/theme.md, section 12), skipped while reduced motion is on.
public static class Motion
{
    private const double DialogStartScale = 0.97;

    // Set by the Window.Dialog style: the window's content scales 0.97 -> 1 and fades in when it opens.
    public static readonly DependencyProperty DialogEntranceProperty = DependencyProperty.RegisterAttached(
        "DialogEntrance", typeof(bool), typeof(Motion),
        new PropertyMetadata(false, OnDialogEntranceChanged));

    public static bool GetDialogEntrance(DependencyObject element) => (bool)element.GetValue(DialogEntranceProperty);

    public static void SetDialogEntrance(DependencyObject element, bool value) => element.SetValue(DialogEntranceProperty, value);

    // Fades the element in while it rises by the given offset; does nothing with reduced motion.
    public static void RiseIn(FrameworkElement element, double offset, Duration duration)
    {
        if (!MotionSettings.Current.IsEnabled)
            return;

        var shift = new TranslateTransform(0, offset);
        element.RenderTransform = shift;
        element.BeginAnimation(UIElement.OpacityProperty, Animate(0, 1, duration));
        shift.BeginAnimation(TranslateTransform.YProperty, Animate(offset, 0, duration));
    }

    private static void OnDialogEntranceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Window window)
            return;

        window.Loaded -= OnDialogLoaded;
        if ((bool)e.NewValue)
            window.Loaded += OnDialogLoaded;
    }

    private static void OnDialogLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window { Content: FrameworkElement content } || !MotionSettings.Current.IsEnabled)
            return;

        var scale = new ScaleTransform(DialogStartScale, DialogStartScale);
        content.RenderTransformOrigin = new Point(0.5, 0.5);
        content.RenderTransform = scale;

        var duration = MotionTokens.Dialog;
        content.BeginAnimation(UIElement.OpacityProperty, Animate(0, 1, duration));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Animate(DialogStartScale, 1, duration));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Animate(DialogStartScale, 1, duration));
    }

    private static DoubleAnimation Animate(double from, double to, Duration duration) =>
        new(from, to, duration) { EasingFunction = MotionTokens.Standard };
}
