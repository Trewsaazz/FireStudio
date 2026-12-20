using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;

namespace FireStudio.App.Tests.Theming;

public class RoundedClipTests
{
    private static Border Pane(double width, double height) => new()
    {
        Width = width, Height = height, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
        Child = new Grid(),
    };

    private static void Layout(FrameworkElement element)
    {
        element.Measure(new Size(element.Width + 100, element.Height + 100));
        element.Arrange(new Rect(element.DesiredSize));
        element.UpdateLayout();
    }

    [Fact]
    public void TheChildIsClippedToTheInnerRoundedEdge() => Sta.Run(() =>
    {
        var border = Pane(200, 100);
        RoundedClip.SetIsEnabled(border, true);
        Layout(border);

        var clip = Assert.IsType<RectangleGeometry>(border.Child.Clip);
        Assert.Equal(new Rect(0, 0, 198, 98), clip.Rect);
        Assert.Equal(9, clip.RadiusX);
        Assert.Equal(9, clip.RadiusY);
    });

    [Fact]
    public void TheClipFollowsAResize() => Sta.Run(() =>
    {
        var border = Pane(200, 100);
        RoundedClip.SetIsEnabled(border, true);
        Layout(border);

        border.Width = 320;
        border.Height = 60;
        Layout(border);

        Assert.Equal(new Rect(0, 0, 318, 58), ((RectangleGeometry)border.Child.Clip).Rect);
    });

    [Fact]
    public void TurningItOff_RemovesTheClip() => Sta.Run(() =>
    {
        var border = Pane(200, 100);
        RoundedClip.SetIsEnabled(border, true);
        Layout(border);

        RoundedClip.SetIsEnabled(border, false);

        Assert.Null(border.Child.Clip);
    });

    [Fact]
    public void AFrameThickerThanTheCorner_GivesSquareCorners() => Sta.Run(() =>
    {
        var border = Pane(200, 100);
        border.CornerRadius = new CornerRadius(2);
        border.BorderThickness = new Thickness(4);
        RoundedClip.SetIsEnabled(border, true);
        Layout(border);

        Assert.Equal(0, RoundedClip.InnerRadius(border));
        Assert.Equal(0, ((RectangleGeometry)border.Child.Clip).RadiusX);
    });

    [Fact]
    public void PaddedBorder_DoesNotClipChildTopLeftContent() => Sta.Run(() =>
    {
        var border = Pane(200, 100);
        border.CornerRadius = new CornerRadius(16);
        border.Padding = new Thickness(12);
        RoundedClip.SetIsEnabled(border, true);
        Layout(border);

        var clip = Assert.IsType<RectangleGeometry>(border.Child.Clip);
        Assert.Equal(new Rect(-12, -12, 198, 98), clip.Rect);
        Assert.True(clip.FillContains(new Point(0, 0)));
    });
}
