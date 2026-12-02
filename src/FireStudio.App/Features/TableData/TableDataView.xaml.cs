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
        if (e.PropertyName is nameof(TableDataViewModel.Columns) or nameof(TableDataViewModel.IsEditable))
            BuildColumns();
        else if (e.PropertyName is nameof(TableDataViewModel.SortColumn) or nameof(TableDataViewModel.SortDescending))
            ShowSortGlyph();
    }

    // One text column per result column, bound by position through TableRow's indexer. Editable
    // columns parse what is typed back into the column's type; a bad value marks the cell invalid.
    private void BuildColumns()
    {
        Grid.Columns.Clear();
        if (_viewModel is null)
            return;

        Grid.IsReadOnly = !_viewModel.IsEditable;

        for (var i = 0; i < _viewModel.Columns.Count; i++)
        {
            var column = _viewModel.Columns[i];
            var path = $"[{i}]";
            var editable = _viewModel.IsColumnEditable(i);

            Grid.Columns.Add(new DataGridTextColumn
            {
                Header = new TextBlock { Text = column.Name, ToolTip = ColumnToolTip(column) },
                SortMemberPath = column.Name,
                IsReadOnly = !editable,
                Binding = new Binding(path)
                {
                    Converter = new CellConverter(column.Kind),
                    Mode = editable ? BindingMode.TwoWay : BindingMode.OneWay,
                    ValidatesOnExceptions = true,
                },
                ElementStyle = CellStyle(path, IsNumeric(column.Kind)),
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

    // Del stages the selected rows for deletion; Ctrl+Enter opens the current cell in the value
    // editor. Neither applies while a cell is being typed in.
    private void OnGridPreviewKeyDown(object sender, KeyEventArgs e)
    {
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

    private static string ColumnToolTip(ResultColumn column) =>
        column.IsNullable ? column.TypeName : $"{column.TypeName} NOT NULL";

    private static bool IsNumeric(ResultColumnKind kind) =>
        kind is ResultColumnKind.Integer or ResultColumnKind.Decimal or ResultColumnKind.Float;

    // Numbers right-aligned; NULL shown grey and italic.
    private static Style CellStyle(string path, bool numeric)
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(4, 0, 4, 0)));
        if (numeric)
            style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));

        var isNull = new DataTrigger { Binding = new Binding(path), Value = null };
        isNull.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("Brush.Text.Muted")));
        isNull.Setters.Add(new Setter(TextBlock.FontStyleProperty, FontStyles.Italic));
        style.Triggers.Add(isNull);

        // A row staged for deletion is struck through.
        var deleted = new DataTrigger { Binding = new Binding(nameof(TableRow.IsDeleted)), Value = true };
        deleted.Setters.Add(new Setter(TextBlock.TextDecorationsProperty, TextDecorations.Strikethrough));
        style.Triggers.Add(deleted);
        return style;
    }

    // Shows values as ValueFormatter does and parses edits back with ValueParser. Leaving the
    // "<null>" placeholder untouched keeps NULL; ValueParser also reads an emptied cell as NULL.
    private sealed class CellConverter(ResultColumnKind kind) : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            ValueFormatter.Format(value);

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            var text = value as string ?? string.Empty;
            return text == ValueFormatter.NullText ? null : ValueParser.Parse(text, kind);
        }
    }
}
