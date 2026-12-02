using AvalonDock.Layout;
using FireStudio.App.Features.Output;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;

namespace FireStudio.App.Tests.Shell;

public class ToolLayoutStrategyTests
{
    private static (LayoutRoot Root, LayoutAnchorablePane Left, LayoutAnchorablePane Bottom) Skeleton()
    {
        var left = new LayoutAnchorablePane { Name = ToolLayoutStrategy.LeftPaneName };
        var bottom = new LayoutAnchorablePane { Name = ToolLayoutStrategy.BottomPaneName };
        var root = new LayoutRoot { RootPanel = new LayoutPanel(left) };
        root.RootPanel.Children.Add(new LayoutPanel(bottom) { Orientation = System.Windows.Controls.Orientation.Vertical });
        return (root, left, bottom);
    }

    // AvalonDock proposes the first tool pane for every panel added from AnchorablesSource.
    [Fact]
    public void BeforeInsertAnchorable_PutsTheToolInThePaneForItsLocation() => Sta.Run(() =>
    {
        var (root, left, bottom) = Skeleton();
        var output = new LayoutAnchorable { Content = new OutputViewModel() };

        var handled = new ToolLayoutStrategy().BeforeInsertAnchorable(root, output, destinationContainer: left);

        Assert.True(handled);
        Assert.Same(bottom, output.Parent);
        Assert.Empty(left.Children);
    });

    [Fact]
    public void BeforeInsertAnchorable_WithoutItsPane_LeavesItToAvalonDock() => Sta.Run(() =>
    {
        var left = new LayoutAnchorablePane { Name = ToolLayoutStrategy.LeftPaneName };
        var root = new LayoutRoot { RootPanel = new LayoutPanel(left) };
        var output = new LayoutAnchorable { Content = new OutputViewModel() };

        var handled = new ToolLayoutStrategy().BeforeInsertAnchorable(root, output, destinationContainer: left);

        Assert.False(handled);
    });
}
