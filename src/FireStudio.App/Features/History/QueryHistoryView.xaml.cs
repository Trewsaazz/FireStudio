using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FireStudio.App.Features.History;

public partial class QueryHistoryView : UserControl
{
    private QueryHistoryViewModel? _panel;

    public QueryHistoryView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_panel is not null)
                _panel.CopyRequested -= OnCopyRequested;
            _panel = DataContext as QueryHistoryViewModel;
            if (_panel is not null)
                _panel.CopyRequested += OnCopyRequested;
        };
    }

    // The clipboard can be held by another program for a moment; then the copy is skipped.
    private static void OnCopyRequested(object? sender, string sql)
    {
        try
        {
            Clipboard.SetText(sql);
        }
        catch (COMException)
        {
        }
    }

    // A double-click on an entry (not on the empty part of the list) inserts it.
    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement((ListBox)sender, source) is ListBoxItem { DataContext: QueryHistoryEntry entry })
        {
            Insert(entry);
            e.Handled = true;
        }
    }

    private void List_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is ListBox { SelectedItem: QueryHistoryEntry entry })
        {
            Insert(entry);
            e.Handled = true;
        }
    }

    private void Insert(QueryHistoryEntry entry)
    {
        if (_panel?.InsertCommand.CanExecute(entry) == true)
            _panel.InsertCommand.Execute(entry);
    }
}
