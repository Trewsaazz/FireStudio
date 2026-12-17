using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using FireStudio.App.Commands;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Resources;
using FireStudio.App.Shell;

namespace FireStudio.App.Features.QueryBuilder;

// The query builder tab. Tables come onto the canvas by double-click or drag from the list, or by
// drag from the explorer; a card moves by its header; a column dragged onto a column of another
// card joins them; a right-click on a join line changes or removes it.
public partial class QueryBuilderView : UserControl
{
    // A column being dragged onto another to join them.
    public const string ColumnFormat = "FireStudio.QueryColumn";

    private QueryBuilderViewModel? _viewModel;
    private CommandRegistry? _syncedCommands;
    private Point? _columnDragStart;
    private QueryTableColumn? _columnDragSource;
    private Point? _listDragStart;
    private QueryTableChoice? _listDragItem;
    private bool _joinMenuOpen;

    public QueryBuilderView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Attach(DataContext as QueryBuilderViewModel);
            AttachCommandSync();
        };
        Unloaded += (_, _) =>
        {
            DetachCommandSync();
            Attach(null);
        };
        DataContextChanged += (_, _) => Attach(DataContext as QueryBuilderViewModel);
        CanvasScroll.SizeChanged += (_, _) => UpdateExtent();
    }

    // Follows the view model while the view is shown (the tab outlives its view when the docking
    // manager rebuilds it).
    private void Attach(QueryBuilderViewModel? viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.Model.Changed -= OnModelChanged;
        }
        _viewModel = viewModel;
        if (viewModel is not null)
        {
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
            viewModel.Model.Changed += OnModelChanged;
            SqlPreview.Text = viewModel.Sql;
        }
        UpdateExtent();
        SyncInputBindings();
    }

    private void AttachCommandSync()
    {
        DetachCommandSync();
        if (Window.GetWindow(this)?.DataContext is ShellViewModel shell)
        {
            _syncedCommands = shell.Commands;
            _syncedCommands.GesturesChanged += OnCommandsGesturesChanged;
            SyncInputBindings();
        }
    }

    private void DetachCommandSync()
    {
        if (_syncedCommands is null)
            return;
        _syncedCommands.GesturesChanged -= OnCommandsGesturesChanged;
        _syncedCommands = null;
    }

    private void OnCommandsGesturesChanged(object? sender, EventArgs e) => SyncInputBindings();

    private void SyncInputBindings()
    {
        if (_syncedCommands is null || _viewModel is null)
            return;

        Keymaps.SyncInputBindings(this, _syncedCommands, [("sql.run", _viewModel.RunCommand)]);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(QueryBuilderViewModel.Sql) && _viewModel is { } viewModel)
            SqlPreview.Text = viewModel.Sql;
    }

    private void OnModelChanged(object? sender, EventArgs e) => UpdateExtent();

    // The canvas fills the viewport, and grows to hold every card.
    private void UpdateExtent()
    {
        var size = QueryCanvas.Extent(_viewModel?.Model.Tables ?? [], new Size(CanvasScroll.ViewportWidth, CanvasScroll.ViewportHeight));
        CanvasArea.Width = size.Width;
        CanvasArea.Height = size.Height;
    }

    private static bool Moved(Point start, Point now) =>
        Math.Abs(now.X - start.X) >= SystemParameters.MinimumHorizontalDragDistance
        || Math.Abs(now.Y - start.Y) >= SystemParameters.MinimumVerticalDragDistance;

    private static bool IsInside<T>(object source) where T : DependencyObject
    {
        for (var element = source as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is T)
                return true;
        }
        return false;
    }

    // ---- Cards ----

    private void OnCardDragDelta(object sender, DragDeltaEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not QueryTable table)
            return;
        table.X = Math.Max(0, table.X + e.HorizontalChange);
        table.Y = Math.Max(0, table.Y + e.VerticalChange);
    }

    // ---- Joining columns ----

    private void OnColumnMouseDown(object sender, MouseButtonEventArgs e)
    {
        // A click on the tick box ticks it; anywhere else on the row may start a join.
        if (IsInside<CheckBox>(e.OriginalSource) || (sender as FrameworkElement)?.DataContext is not QueryTableColumn column)
        {
            _columnDragStart = null;
            return;
        }
        _columnDragStart = e.GetPosition(this);
        _columnDragSource = column;
    }

    private void OnColumnMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _columnDragStart is not { } start || _columnDragSource is not { } column)
            return;
        if (!Moved(start, e.GetPosition(this)))
            return;
        _columnDragStart = null;
        DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(ColumnFormat, column), DragDropEffects.Link);
    }

    // The column a join dragged onto this row would join to; null when it cannot (same table, or not
    // a column being dragged).
    private static QueryTableColumn? JoinTarget(object sender, DragEventArgs e) =>
        e.Data.GetData(ColumnFormat) is QueryTableColumn source
        && (sender as FrameworkElement)?.DataContext is QueryTableColumn target
        && source.Table != target.Table
            ? target
            : null;

    private void OnColumnDragOver(object sender, DragEventArgs e)
    {
        // A table dragged in goes on to the canvas.
        if (!e.Data.GetDataPresent(ColumnFormat))
            return;
        var target = JoinTarget(sender, e);
        e.Effects = target is null ? DragDropEffects.None : DragDropEffects.Link;
        ((FrameworkElement)sender).Tag = target is null ? null : "DropTarget";
        e.Handled = true;
    }

    private void OnColumnDragLeave(object sender, DragEventArgs e) => ((FrameworkElement)sender).Tag = null;

    private void OnColumnDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(ColumnFormat))
            return;
        ((FrameworkElement)sender).Tag = null;
        if (JoinTarget(sender, e) is { } target && e.Data.GetData(ColumnFormat) is QueryTableColumn source)
            _viewModel?.Model.Join(source, target);
        e.Handled = true;
    }

    // ---- Adding tables ----

    private void OnTableListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is QueryTableChoice choice)
            _viewModel?.AddTableCommand.Execute(choice);
    }

    private void OnTableListMouseDown(object sender, MouseButtonEventArgs e)
    {
        _listDragStart = e.GetPosition(TableList);
        _listDragItem = (e.OriginalSource as FrameworkElement)?.DataContext as QueryTableChoice;
    }

    private void OnTableListMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _listDragStart is not { } start || _listDragItem is not { } item
            || _viewModel?.Connection is not { } connection)
            return;
        if (!Moved(start, e.GetPosition(TableList)))
            return;
        _listDragStart = null;
        DragDrop.DoDragDrop(TableList, new DatabaseObjectDrag(connection, item.Name).ToData(), DragDropEffects.Copy);
    }

    // A table or view of this tab's database can be dropped; anything else cannot.
    private DatabaseObjectDrag? DroppedTable(DragEventArgs e) =>
        DatabaseObjectDrag.From(e.Data) is { } drag && _viewModel?.Connection is { } connection && drag.Connection == connection
            ? drag
            : null;

    private void OnCanvasDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedTable(e) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnCanvasDrop(object sender, DragEventArgs e)
    {
        if (DroppedTable(e) is not { } drag || _viewModel is not { } viewModel)
            return;
        // The card's header comes under the pointer.
        var at = e.GetPosition(CanvasArea);
        _ = viewModel.AddTableAsync(drag.Name, at.X - QueryCanvas.HeaderHeight, at.Y - QueryCanvas.HeaderHeight / 2);
        e.Handled = true;
    }

    // ---- Join lines ----

    private void OnJoinsMouseMove(object sender, MouseEventArgs e)
    {
        if (_joinMenuOpen)
            return;
        var join = Joins.JoinAt(e.GetPosition(Joins));
        Joins.Highlighted = join;
        Joins.ToolTip = join is null ? null : QueryBuilderViewModel.Describe(join, join.Kind, accessKey: false);
        Joins.Cursor = join is null ? null : Cursors.Hand;
    }

    private void OnJoinsMouseLeave(object sender, MouseEventArgs e)
    {
        if (!_joinMenuOpen)
            Joins.Highlighted = null;
    }

    private void OnJoinsRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel is not { } viewModel || Joins.JoinAt(e.GetPosition(Joins)) is not { } join)
            return;

        var menu = JoinMenu(viewModel, join);
        menu.PlacementTarget = Joins;
        menu.Closed += (_, _) =>
        {
            _joinMenuOpen = false;
            Joins.Highlighted = null;
        };
        Joins.Highlighted = join;
        _joinMenuOpen = true;
        menu.IsOpen = true;
        e.Handled = true;
    }

    // Inner, left, right or full (the current one ticked), then Remove.
    public static ContextMenu JoinMenu(QueryBuilderViewModel viewModel, QueryJoin join)
    {
        MenuItem Kind(QueryJoinKind kind, ICommand command) => new()
        {
            Header = QueryBuilderViewModel.Describe(join, kind),
            IsChecked = join.Kind == kind,
            Command = command,
            CommandParameter = join,
        };

        var menu = new ContextMenu();
        menu.Items.Add(Kind(QueryJoinKind.Inner, viewModel.InnerJoinCommand));
        menu.Items.Add(Kind(QueryJoinKind.Left, viewModel.LeftJoinCommand));
        menu.Items.Add(Kind(QueryJoinKind.Right, viewModel.RightJoinCommand));
        menu.Items.Add(Kind(QueryJoinKind.Full, viewModel.FullJoinCommand));
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem
        {
            Header = Strings.QueryBuilder_RemoveJoin,
            Command = viewModel.RemoveJoinCommand,
            CommandParameter = join,
        });
        return menu;
    }
}

// Visible when the bound count is 0 (an empty list's hint), collapsed otherwise.
public sealed class ZeroToVisibleConverter : IValueConverter
{
    public static ZeroToVisibleConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
