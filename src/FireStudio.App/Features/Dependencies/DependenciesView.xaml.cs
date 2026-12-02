using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FireStudio.App.Features.Dependencies;

public partial class DependenciesView : UserControl
{
    public DependenciesView()
    {
        InitializeComponent();
    }

    // A double-click on an entry (not on the empty part of the list) opens it.
    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement((ListBox)sender, source) is ListBoxItem { DataContext: DependencyRow row })
        {
            Open(row);
            e.Handled = true;
        }
    }

    private void List_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is ListBox { SelectedItem: DependencyRow row })
        {
            Open(row);
            e.Handled = true;
        }
    }

    private void Open(DependencyRow row)
    {
        if (DataContext is DependenciesViewModel panel && panel.OpenCommand.CanExecute(row))
            panel.OpenCommand.Execute(row);
    }
}
