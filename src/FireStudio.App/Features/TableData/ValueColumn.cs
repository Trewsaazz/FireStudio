using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.TableData;

// A grid column for one result column (docs/theme.md, section 10). It shows and edits a value
// differently: shown, NULL is a small muted "NULL" (an empty string stays empty, so the two never
// look alike), binary values are a "BLOB · 12 KB" chip, numbers and dates use tabular figures and
// rows staged for deletion are struck through; edited, a value is plain text that ValueParser reads
// back (empty text stays '' for text columns and becomes NULL for non-text columns; Ctrl+0 sets any
// editable cell to NULL, and entering and leaving an unmodified NULL text cell keeps it NULL).
public sealed class ValueColumn : DataGridTextColumn
{
    public event EventHandler? WidthChanged;

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == WidthProperty)
            WidthChanged?.Invoke(this, EventArgs.Empty);
    }

    private readonly int _index;
    private readonly string _path;
    private readonly ResultColumnKind _kind;
    private readonly bool _stagedRows;
    private bool _editingStartedNull;
    private bool _editingModified;

    // stagedRows: the rows are TableRows, whose edits are staged (a table's grid).
    public ValueColumn(int index, ResultColumnKind kind, bool editable, bool stagedRows = true)
    {
        _index = index;
        _stagedRows = stagedRows;
        _path = $"[{index}]";
        _kind = kind;
        IsReadOnly = !editable;
        Binding = new Binding(_path)
        {
            Converter = new EditConverter(kind),
            Mode = editable ? BindingMode.TwoWay : BindingMode.OneWay,
            UpdateSourceTrigger = UpdateSourceTrigger.Explicit,
            ValidatesOnExceptions = true,
        };
    }

    protected override object PrepareCellForEdit(FrameworkElement editingElement, RoutedEventArgs editingEventArgs)
    {
        var unedited = base.PrepareCellForEdit(editingElement, editingEventArgs);
        if (_kind == ResultColumnKind.Text && editingElement is TextBox box)
        {
            _editingStartedNull = box.DataContext is TableRow row && row[_index] is null;
            _editingModified = box.Text.Length > 0;
            box.TextChanged -= OnEditTextChanged;
            box.TextChanged += OnEditTextChanged;
        }
        return unedited;
    }

    protected override bool CommitCellEdit(FrameworkElement editingElement)
    {
        if (editingElement is TextBox box)
            box.TextChanged -= OnEditTextChanged;

        if (_kind == ResultColumnKind.Text && _editingStartedNull && !_editingModified
            && editingElement is TextBox emptyBox && emptyBox.Text.Length == 0)
        {
            _editingStartedNull = false;
            _editingModified = false;
            return true;
        }

        _editingStartedNull = false;
        _editingModified = false;
        if (editingElement is TextBox committed)
            BindingOperations.GetBindingExpression(committed, TextBox.TextProperty)?.UpdateSource();
        return base.CommitCellEdit(editingElement);
    }

    protected override void CancelCellEdit(FrameworkElement editingElement, object uneditedValue)
    {
        if (editingElement is TextBox box)
            box.TextChanged -= OnEditTextChanged;

        _editingStartedNull = false;
        _editingModified = false;
        base.CancelCellEdit(editingElement, uneditedValue);
    }

    private void OnEditTextChanged(object sender, TextChangedEventArgs e) => _editingModified = true;

    public static bool IsNumeric(ResultColumnKind kind) =>
        kind is ResultColumnKind.Integer or ResultColumnKind.Decimal or ResultColumnKind.Float;

    private static bool UsesFigures(ResultColumnKind kind) =>
        IsNumeric(kind) || kind is ResultColumnKind.Date or ResultColumnKind.Time or ResultColumnKind.Timestamp;

    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
    {
        var text = new TextBlock { Style = DisplayStyle() };
        text.SetBinding(TextBlock.TextProperty, new Binding(_path) { Mode = BindingMode.OneWay, Converter = DisplayConverter.Instance });
        if (_kind != ResultColumnKind.Binary)
            return text;

        // Binary values sit in a chip (the theme's Border.ValueChip); a NULL one shows the plain
        // muted "NULL" instead.
        var chipStyle = new Style(typeof(Border), cell.TryFindResource("Border.ValueChip") as Style);
        var isNull = new DataTrigger { Binding = new Binding(_path), Value = null };
        isNull.Setters.Add(new Setter(Border.BackgroundProperty, null));
        isNull.Setters.Add(new Setter(Border.PaddingProperty, new Thickness(0)));
        chipStyle.Triggers.Add(isNull);
        return new Border { Child = text, Style = chipStyle };
    }

    private Style DisplayStyle()
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        if (IsNumeric(_kind))
            style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
        if (UsesFigures(_kind))
            style.Setters.Add(new Setter(Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular));

        var isNull = new DataTrigger { Binding = new Binding(_path), Value = null };
        isNull.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("Brush.Text.Muted")));
        isNull.Setters.Add(new Setter(TextBlock.FontSizeProperty, new DynamicResourceExtension("FontSize.Caption")));
        style.Triggers.Add(isNull);

        // Rows staged for deletion (TableRow.IsDeleted) are struck through; query results are plain
        // arrays, never staged.
        if (_stagedRows)
        {
            var deleted = new DataTrigger { Binding = new Binding(nameof(TableRow.IsDeleted)), Value = true };
            deleted.Setters.Add(new Setter(TextBlock.TextDecorationsProperty, TextDecorations.Strikethrough));
            style.Triggers.Add(deleted);
        }
        return style;
    }

    // How a value reads in a cell.
    public sealed class DisplayConverter : IValueConverter
    {
        public static DisplayConverter Instance { get; } = new();

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
        {
            null => Strings.TableData_Null,
            byte[] bytes => string.Format(CultureInfo.CurrentCulture, Strings.TableData_BlobChip,
                ValueFormatter.FormatSize(bytes.LongLength, CultureInfo.CurrentCulture)),
            string text => ValueFormatter.SingleLine(text),
            _ => ValueFormatter.FormatDisplay(value),
        };

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    // How a value is typed: the unambiguous text ValueFormatter writes, NULL as an empty cell;
    // ValueParser turns the text back into the column's type ('' for text columns, NULL for non-text).
    public sealed class EditConverter(ResultColumnKind kind) : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is null ? string.Empty : ValueFormatter.Format(value);

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            ValueParser.Parse(value as string ?? string.Empty, kind);
    }
}
