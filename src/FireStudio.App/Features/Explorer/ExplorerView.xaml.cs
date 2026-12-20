using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FireStudio.App.Features.ObjectEditor;

namespace FireStudio.App.Features.Explorer;

public partial class ExplorerView : UserControl
{
    public ExplorerView()
    {
        InitializeComponent();
        Tree.PreviewKeyDown += OnPreviewKeyDown;
        Tree.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _dragStart = e.GetPosition(Tree);
            _dragItem = (e.OriginalSource as FrameworkElement)?.DataContext;
        };
        Tree.PreviewMouseMove += OnPreviewMouseMove;
    }

    private Point? _dragStart;
    private object? _dragItem;

    // A table or view dragged out of the tree can be dropped on a query builder of its database.
    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragStart is not { } start)
        {
            _dragStart = null;
            return;
        }
        var moved = e.GetPosition(Tree) - start;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        _dragStart = null;
        if (DragData(_dragItem) is { } data)
            DragDrop.DoDragDrop(Tree, data, DragDropEffects.Copy);
    }

    // What dragging this item carries: any database object's SQL identifier, plus DatabaseObjectDrag
    // for tables and views so the query builder can drop them onto its canvas.
    public static DataObject? DragData(object? item) =>
        item is ObjectNode { Database.Active: { } connection } node
            ? DatabaseObjectDrag.CreateIdentifierData(
                Ddl.TypedName(node.Name),
                node.HasData ? new DatabaseObjectDrag(connection, node.Name) : null)
            : null;

    private ExplorerViewModel? ViewModel => DataContext as ExplorerViewModel;

    // TreeView.SelectedItem cannot be bound, so the selection is passed on here.
    private void OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (ViewModel is { } viewModel)
            viewModel.SelectedNode = e.NewValue as ExplorerNode;
    }

    private void OnTreeItemSelected(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, e.OriginalSource) && sender is TreeViewItem { DataContext: ObjectNode or FavouriteQueryNode } item)
            item.BringIntoView();
    }

    // Double-click: connects a disconnected database, opens a table's or view's data.
    private void OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Activate(Tree.SelectedItem))
            e.Handled = true;
    }

    // Enter does the same as double-click (elsewhere it keeps its usual meaning).
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && Tree.SelectedItem is FavouriteQueryNode favQuery && DataContext is ExplorerViewModel favExplorer)
        {
            favExplorer.UnpinFavouriteQueryCommand.Execute(favQuery);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Delete && Tree.SelectedItem is ObjectNode { CanEdit: true } node && DataContext is ExplorerViewModel explorer)
        {
            explorer.DropObjectCommand.Execute(node);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter && Activate(Tree.SelectedItem))
            e.Handled = true;
    }

    private bool Activate(object? item)
    {
        if (ViewModel is not { } viewModel)
            return false;

        switch (item)
        {
            case DatabaseNodeViewModel { IsConnected: false } database when viewModel.ConnectCommand.CanExecute(database):
                viewModel.ConnectCommand.Execute(database);
                return true;
            case FavouriteQueryNode query:
                viewModel.OpenFavouriteQueryCommand.Execute(query);
                return true;
            case ObjectNode { HasData: true } node:
                viewModel.OpenDataCommand.Execute(node);
                return true;
            case ObjectNode { CanEdit: true } node:
                viewModel.EditObjectCommand.Execute(node);
                return true;
            case ObjectNode { CanViewSource: true } node:
                viewModel.ViewSourceCommand.Execute(node);
                return true;
            default:
                return false;
        }
    }
}
