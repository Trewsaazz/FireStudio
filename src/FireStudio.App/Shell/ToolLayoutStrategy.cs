using AvalonDock.Layout;

namespace FireStudio.App.Shell;

// Places each tool panel into the pane named after its preferred location
// (see the layout skeleton in MainWindow.xaml).
public sealed class ToolLayoutStrategy : ILayoutUpdateStrategy
{
    public const string LeftPaneName = "LeftToolPane";
    public const string BottomPaneName = "BottomToolPane";

    public bool BeforeInsertAnchorable(LayoutRoot layout, LayoutAnchorable anchorableToShow, ILayoutContainer destinationContainer)
    {
        // AvalonDock proposes a destination even for panels added from AnchorablesSource (the first
        // tool pane), so the pane named for the tool's location comes first; the proposal is only a
        // fallback, for example when the user has closed that pane.
        if (anchorableToShow.Content is not ToolViewModel tool)
            return false;

        var paneName = tool.Location switch
        {
            ToolLocation.Left => LeftPaneName,
            ToolLocation.Bottom => BottomPaneName,
            _ => throw new ArgumentOutOfRangeException(nameof(anchorableToShow), tool.Location, "Unknown tool location."),
        };

        var pane = layout.Descendents().OfType<LayoutAnchorablePane>().FirstOrDefault(p => p.Name == paneName);
        if (pane is null)
            return false;

        pane.Children.Add(anchorableToShow);
        return true;
    }

    public void AfterInsertAnchorable(LayoutRoot layout, LayoutAnchorable anchorableShown)
    {
    }

    public bool BeforeInsertDocument(LayoutRoot layout, LayoutDocument anchorableToShow, ILayoutContainer destinationContainer) => false;

    public void AfterInsertDocument(LayoutRoot layout, LayoutDocument anchorableShown)
    {
        if (anchorableShown.Content is DocumentViewModel { IsPinned: true })
            OrderPinnedDocuments(layout);
    }

    // AvalonDock does not mirror ObservableCollection.Move from DocumentsSource. Reorder the
    // actual tab models within each pane while leaving floating or split documents in their panes.
    internal static void OrderPinnedDocuments(LayoutRoot layout)
    {
        foreach (var pane in layout.Descendents().OfType<LayoutDocumentPane>().ToList())
        {
            var pinned = pane.Children.Where(item => item.Content is DocumentViewModel { IsPinned: true }).ToList();
            for (var index = 0; index < pinned.Count; index++)
            {
                var previous = pane.Children.IndexOf(pinned[index]);
                if (previous != index)
                    pane.MoveChild(previous, index);
            }
        }
    }
}
