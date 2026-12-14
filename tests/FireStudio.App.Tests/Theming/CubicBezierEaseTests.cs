using System.Windows;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;

namespace FireStudio.App.Tests.Theming;

public class CubicBezierEaseTests
{
    [Theory]
    // CSS "ease": cubic-bezier(0.25, 0.1, 0.25, 1), a published reference point.
    [InlineData(0.25, 0.1, 0.25, 1, 0.5, 0.8024034)]
    // The theme's Easing.Standard and Easing.Exit (docs/theme.md, section 12).
    [InlineData(0.2, 0, 0, 1, 0.25, 0.6072204)]
    [InlineData(0.2, 0, 0, 1, 0.5, 0.8778336)]
    [InlineData(0.3, 0, 1, 1, 0.5, 0.3720294)]
    public void Ease_MatchesTheCssCurve(double x1, double y1, double x2, double y2, double time, double expected) =>
        Assert.Equal(expected, new CubicBezierEase(x1, y1, x2, y2).Ease(time), 5);

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.1)]
    [InlineData(0.5)]
    [InlineData(0.9)]
    [InlineData(1.0)]
    public void Ease_WithControlPointsOnTheDiagonal_IsLinear(double time) =>
        Assert.Equal(time, new CubicBezierEase(1 / 3.0, 1 / 3.0, 2 / 3.0, 2 / 3.0).Ease(time), 6);

    [Fact]
    public void Ease_StartsAtZero_EndsAtOne_AndNeverGoesBack()
    {
        var ease = MotionTokens.Standard;
        Assert.Equal(0, ease.Ease(0));
        Assert.Equal(1, ease.Ease(1));
        Assert.Equal(0, ease.Ease(-0.5));
        Assert.Equal(1, ease.Ease(1.5));

        var previous = 0.0;
        for (var i = 1; i <= 100; i++)
        {
            var value = ease.Ease(i / 100.0);
            Assert.True(value >= previous, $"Eased progress went back at {i}%.");
            previous = value;
        }
    }

    [Theory]
    [InlineData(-0.1, 0)]
    [InlineData(1.1, 0)]
    [InlineData(0, -0.1)]
    [InlineData(0, 1.1)]
    public void Constructor_RejectsTimeControlPointsOutsideZeroToOne(double x1, double x2) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new CubicBezierEase(x1, 0, x2, 1));

    [Fact]
    public void MotionXaml_ExposesTheTokens() => Sta.Run(() =>
    {
        var resources = new ResourceDictionary { Source = new Uri("pack://application:,,,/FireStudio;component/Theming/Motion.xaml") };

        Assert.Equal(MotionTokens.Micro, resources["Motion.Micro"]);
        Assert.Equal(MotionTokens.Short, resources["Motion.Short"]);
        Assert.Equal(MotionTokens.Medium, resources["Motion.Medium"]);
        Assert.Equal(MotionTokens.Long, resources["Motion.Long"]);
        Assert.Equal(MotionTokens.Dialog, resources["Motion.Dialog"]);
        Assert.Equal(MotionTokens.ActivityPass, resources["Motion.ActivityPass"]);
        Assert.Equal(MotionTokens.Shimmer, resources["Motion.Shimmer"]);
        Assert.Equal(MotionTokens.Glow, resources["Motion.Glow"]);
        Assert.Same(MotionTokens.Standard, resources["Easing.Standard"]);
        Assert.Same(MotionTokens.EmphasizedDecelerate, resources["Easing.EmphasizedDecelerate"]);
        Assert.Same(MotionTokens.EmphasizedAccelerate, resources["Easing.EmphasizedAccelerate"]);
        Assert.Same(MotionTokens.Exit, resources["Easing.Exit"]);
    });
}
