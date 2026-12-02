using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FireStudio.App.Features.ObjectEditor;

public partial class TableForm : UserControl
{
    public TableForm()
    {
        InitializeComponent();
    }

    // Moving into any field of a column row selects that column, so its details show.
    private void ColumnRows_PreviewGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is FrameworkElement { DataContext: TableColumnRow row } && DataContext is TableEditorViewModel editor)
            editor.SelectedColumn = row;
    }
}
