using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FireStudio.Bridge;

namespace FireStudio.App.Features.TableData;

public partial class TableDataView : UserControl
{
    private TableDataViewModel? _viewModel;
    private readonly List<MenuItem> _dynamicFkMenuItems = [];

    public TableDataView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;

        // Row numbers. Rows are only ever appended (new rows, more pages) or all reloaded, so a
        // row keeps its number while shown; recycled rows get theirs again here.
        Grid.LoadingRow += (_, e) => e.Row.Header = (e.Row.GetIndex() + 1).ToString("N0", CultureInfo.CurrentCulture);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _viewModel = e.NewValue as TableDataViewModel;
        if (_viewModel is null)
            return;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        BuildColumns();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TableDataViewModel.Columns) or nameof(TableDataViewModel.IsEditable) or nameof(TableDataViewModel.PrimaryKey) or nameof(TableDataViewModel.ForeignKeyColumns))
            BuildColumns();
        else if (e.PropertyName is nameof(TableDataViewModel.SortColumn) or nameof(TableDataViewModel.SortDescending))
            ShowSortGlyph();
    }

    // One ValueColumn per result column, bound by position through TableRow's indexer. Editable
    // columns parse what is typed back into the column's type; a bad value marks the cell invalid.
    private void BuildColumns()
    {
        Grid.Columns.Clear();
        if (_viewModel is null)
            return;

        Grid.IsReadOnly = !_viewModel.IsEditable;
        var cellEditor = TryFindResource("TextBox.Cell") as Style;

        for (var i = 0; i < _viewModel.Columns.Count; i++)
        {
            var column = _viewModel.Columns[i];
            Grid.Columns.Add(new ValueColumn(i, column.Kind, _viewModel.IsColumnEditable(i))
            {
                Header = ColumnHeader.Create(column, _viewModel.PrimaryKey.Contains(column.Name), _viewModel.ForeignKeyColumns.Contains(column.Name)),
                SortMemberPath = column.Name,
                EditingElementStyle = cellEditor,
            });
        }

        ShowSortGlyph();
    }

    private void ShowSortGlyph()
    {
        if (_viewModel is null)
            return;

        foreach (var column in Grid.Columns)
        {
            column.SortDirection = column.SortMemberPath == _viewModel.SortColumn
                ? (_viewModel.SortDescending ? ListSortDirection.Descending : ListSortDirection.Ascending)
                : null;
        }
    }

    // Sorting happens on the server, so every row is in order, not just the loaded ones.
    private void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (_viewModel?.SortByCommand.CanExecute(e.Column.SortMemberPath) == true)
            _viewModel.SortByCommand.Execute(e.Column.SortMemberPath);
    }

    // Buttons raise Click before running their command: finish the cell being typed in first, so
    // the command sees it.
    private void OnCommitClick(object sender, RoutedEventArgs e) => Grid.CommitEdit(DataGridEditingUnit.Row, exitEditingMode: true);

    private void OnRollbackClick(object sender, RoutedEventArgs e) => Grid.CancelEdit(DataGridEditingUnit.Row);

    private void OnDeleteRowsClick(object sender, RoutedEventArgs e)
    {
        Grid.CommitEdit(DataGridEditingUnit.Row, exitEditingMode: true);
        // The button's command (bound for its enabled state) then runs without rows, doing nothing.
        DeleteSelectedRows();
    }

    // Once the command has added the row, scroll to it and start typing in its first editable cell.
    private void OnAddRowClick(object sender, RoutedEventArgs e)
    {
        Grid.CommitEdit(DataGridEditingUnit.Row, exitEditingMode: true);
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_viewModel?.Rows.LastOrDefault() is not { IsNew: true } row)
                return;

            var column = Grid.Columns.FirstOrDefault(c => !c.IsReadOnly);
            Grid.ScrollIntoView(row, column);
            if (column is null)
                return;

            Grid.CurrentCell = new DataGridCellInfo(row, column);
            Grid.SelectedCells.Clear();
            Grid.SelectedCells.Add(Grid.CurrentCell);
            Grid.Focus();
            Grid.BeginEdit();
        });
    }

    // Ctrl+0 sets the selected cells to NULL (even while editing inside a cell). Del stages the
    // selected rows for deletion; Ctrl+Enter opens the current cell in the value editor.
    private void OnGridPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.D0 or Key.NumPad0 && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            Grid.CancelEdit(DataGridEditingUnit.Cell);
            SetSelectedCellsNull();
            return;
        }

        if (e.OriginalSource is TextBox)
            return;

        if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            DeleteSelectedRows();
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            EditCurrentValue();
        }
        else if (e.Key == Key.F12 && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (_viewModel is not null && Grid.CurrentCell.Item is TableRow row && Grid.CurrentCell.Column is { } col)
            {
                var outgoing = _viewModel.GetOutgoingForeignKeys(row, Grid.Columns.IndexOf(col));
                if (outgoing.Count > 0)
                {
                    e.Handled = true;
                    _viewModel.NavigateForeignKey(outgoing[0]);
                }
            }
        }
    }

    // Cells that can't be typed into (binary values, read-only tables) open in the value editor.
    private void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindParent<DataGridCell>(e.OriginalSource as DependencyObject) is { Column.IsReadOnly: true } cell)
        {
            Grid.CurrentCell = new DataGridCellInfo(cell.DataContext, cell.Column);
            e.Handled = true;
            EditCurrentValue();
        }
    }

    // Right-click makes the clicked cell current, so the context menu acts on it.
    private void OnGridRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (FindParent<DataGridCell>(e.OriginalSource as DependencyObject) is { IsEditing: false } cell)
        {
            Grid.CurrentCell = new DataGridCellInfo(cell.DataContext, cell.Column);
            if (!cell.IsSelected)
            {
                Grid.SelectedCells.Clear();
                cell.IsSelected = true;
            }
        }
    }

    private void OnEditValueClick(object sender, RoutedEventArgs e) => EditCurrentValue();

    private void OnContextMenuOpened(object sender, RoutedEventArgs e)
    {
        SetNullMenuItem.IsEnabled = SelectedEditableCells().Any();

        if (Grid.ContextMenu is { } menu)
        {
            foreach (var item in _dynamicFkMenuItems)
                menu.Items.Remove(item);
        }
        _dynamicFkMenuItems.Clear();
        ReferencingRowsMenuItem.Items.Clear();

        if (_viewModel is null || Grid.CurrentCell.Item is not TableRow row || Grid.CurrentCell.Column is not { } col)
        {
            ForeignKeySeparator.Visibility = Visibility.Collapsed;
            ReferencingRowsMenuItem.Visibility = Visibility.Collapsed;
            return;
        }

        var outgoing = _viewModel.GetOutgoingForeignKeys(row, Grid.Columns.IndexOf(col));
        if (Grid.ContextMenu is { } contextMenu)
        {
            var insertIndex = contextMenu.Items.IndexOf(ForeignKeySeparator) + 1;
            for (var i = 0; i < outgoing.Count; i++)
            {
                var target = outgoing[i];
                var item = new MenuItem
                {
                    Header = target.Label,
                    InputGestureText = i == 0 ? "F12" : string.Empty,
                };
                item.Click += (_, _) => _viewModel.NavigateForeignKey(target);
                _dynamicFkMenuItems.Add(item);
                contextMenu.Items.Insert(insertIndex++, item);
            }
        }

        var incoming = _viewModel.GetIncomingForeignKeys(row);
        foreach (var target in incoming)
        {
            var item = new MenuItem { Header = target.Label };
            item.Click += (_, _) => _viewModel.NavigateForeignKey(target);
            ReferencingRowsMenuItem.Items.Add(item);
        }

        ReferencingRowsMenuItem.Visibility = incoming.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ForeignKeySeparator.Visibility = outgoing.Count > 0 || incoming.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnSetNullClick(object sender, RoutedEventArgs e)
    {
        Grid.CancelEdit(DataGridEditingUnit.Cell);
        SetSelectedCellsNull();
    }

    private IEnumerable<(TableRow Row, int Column)> SelectedEditableCells()
    {
        if (_viewModel is null)
            yield break;

        var cells = Grid.SelectedCells.Count > 0
            ? Grid.SelectedCells
            : Grid.CurrentCell.IsValid ? [Grid.CurrentCell] : Array.Empty<DataGridCellInfo>();

        var seen = new HashSet<(TableRow, int)>();
        foreach (var cell in cells)
        {
            if (cell.Item is not TableRow row || cell.Column is not { } column)
                continue;
            var index = Grid.Columns.IndexOf(column);
            if (_viewModel.CanSetNull(row, index) && seen.Add((row, index)))
                yield return (row, index);
        }
    }

    private void SetSelectedCellsNull()
    {
        if (_viewModel is null)
            return;

        foreach (var (row, column) in SelectedEditableCells().ToList())
            _viewModel.SetNull(row, column);
    }

    private void EditCurrentValue()
    {
        if (_viewModel is null || Grid.CurrentCell.Item is not TableRow row || Grid.CurrentCell.Column is not { } column)
            return;

        Grid.CommitEdit(DataGridEditingUnit.Row, exitEditingMode: true);
        _viewModel.EditValue(row, Grid.Columns.IndexOf(column));
    }

    private static T? FindParent<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element is not null and not T)
            element = element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        return element as T;
    }

    private void DeleteSelectedRows()
    {
        if (_viewModel is null)
            return;

        var rows = Grid.SelectedCells.Select(c => c.Item).Append(Grid.CurrentCell.Item)
            .OfType<TableRow>().Distinct().ToList();
        if (_viewModel.DeleteRowsCommand.CanExecute(rows))
            _viewModel.DeleteRowsCommand.Execute(rows);
    }
}
