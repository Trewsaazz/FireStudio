using System.Windows;
using System.Windows.Media.Animation;

namespace FireStudio.App.Theming;

// The motion tokens of docs/theme.md, section 12: the single source for durations and curves.
// Motion.xaml exposes them to XAML (Motion.*, Easing.*); code-behind transitions use them directly.
public static class MotionTokens
{
    public static Duration Press { get; } = Milliseconds(50);

    // Hover, colour, small state changes (toggle knob, chevron, focus ring, activity bar).
    public static Duration Fast { get; } = Milliseconds(90);

    // Menus, tooltips, tabs.
    public static Duration Normal { get; } = Milliseconds(150);

    // Panels and page entrances.
    public static Duration Slow { get; } = Milliseconds(240);

    // Signature moment: dialogs and the command palette scale 0.97 -> 1 and fade in.
    public static Duration Dialog { get; } = Milliseconds(160);

    // One pass of the indeterminate progress bar's shimmer.
    public static Duration Shimmer { get; } = Milliseconds(1600);

    // One leg of the welcome page's ambient glow drift (ambient effects may exceed 300 ms).
    public static Duration Glow { get; } = Milliseconds(24000);

    // Enter: cubic-bezier(0.2, 0, 0, 1), a fast start that settles softly.
    public static IEasingFunction Standard { get; } = new CubicBezierEase(0.2, 0, 0, 1);

    // Exit: cubic-bezier(0.3, 0, 1, 1), accelerating away.
    public static IEasingFunction Exit { get; } = new CubicBezierEase(0.3, 0, 1, 1);

    private static Duration Milliseconds(double value) => new(TimeSpan.FromMilliseconds(value));
}
