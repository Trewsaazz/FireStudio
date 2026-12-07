using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FireStudio.App.Theming;

namespace FireStudio.App.Tests.Theming;

// What every pane (Border.Pane) and pane splitter (GridSplitter.Pane) must look like, whatever screen
// they are on: docs/theme.md, section 9. Call after the view has been laid out in a themed host.
internal static class PaneAssert
{
    public static void IsFramedCard(Border pane)
    {
        Assert.Equal(new Thickness(1), pane.BorderThickness);
        Assert.Equal((CornerRadius)pane.FindResource("Radius.Panel"), pane.CornerRadius);
        Assert.Equal(Colour(pane, "Brush.Border.Subtle"), ((SolidColorBrush)pane.BorderBrush).Color);
        Assert.Equal(Colour(pane, "Brush.Surface.Panel"), ((SolidColorBrush)pane.Background).Color);

        // What it holds is clipped to the inner rounded edge, so a grid's square header stays inside.
        var clip = Assert.IsType<RectangleGeometry>(pane.Child.Clip);
        Assert.Equal(pane.CornerRadius.TopLeft - 1, clip.RadiusX);
        Assert.Equal(pane.ActualWidth - 2, clip.Rect.Width);
        Assert.Equal(pane.ActualHeight - 2, clip.Rect.Height);
    }

    // The splitter is 12 px thick in its direction and its handle shows without hovering.
    public static void HasAVisibleGrip(GridSplitter splitter, bool rows = true)
    {
        Assert.Equal(12, rows ? splitter.ActualHeight : splitter.ActualWidth);
        var handle = (Border)splitter.Template.FindName("Handle", splitter);
        Assert.Equal(Colour(splitter, "Brush.Border.Default"), ((SolidColorBrush)handle.Background).Color);
        Assert.True(handle.ActualWidth > 0 && handle.ActualHeight > 0);
        Assert.Equal(rows ? 32 : 4, handle.ActualWidth);
        Assert.Equal(rows ? 4 : 32, handle.ActualHeight);
    }

    // The pane lies inside the view, `margin` px from the edges that have one.
    public static void IsInside(Border pane, FrameworkElement view, double left, double right, double bottom)
    {
        var origin = pane.TranslatePoint(new Point(0, 0), view);
        Assert.Equal(left, origin.X);
        Assert.Equal(view.ActualWidth - right, origin.X + pane.ActualWidth);
        Assert.Equal(view.ActualHeight - bottom, origin.Y + pane.ActualHeight);
    }

    private static Color Colour(FrameworkElement element, string key) => ((SolidColorBrush)element.FindResource(key)).Color;
}
