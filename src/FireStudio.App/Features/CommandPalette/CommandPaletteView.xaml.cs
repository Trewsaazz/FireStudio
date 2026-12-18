using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace FireStudio.App.Features.CommandPalette;

public partial class CommandPaletteView : UserControl
{
    private IInputElement? _restoreFocusTo;

    public CommandPaletteView()
    {
        InitializeComponent();
        IsVisibleChanged += OnIsVisibleChanged;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private CommandPaletteViewModel? ViewModel => DataContext as CommandPaletteViewModel;

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            var focused = Keyboard.FocusedElement;
            if (focused is DependencyObject dep && !IsAncestorOf(dep))
                _restoreFocusTo = focused;
            else if (focused is null)
                _restoreFocusTo = null;

            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (!IsVisible)
                    return;

                SearchBox.Focus();
                Keyboard.Focus(SearchBox);
                SearchBox.SelectAll();
            });
            return;
        }

        if (_restoreFocusTo is FrameworkElement { IsLoaded: true, Focusable: true } target &&
            (Keyboard.FocusedElement is null || (Keyboard.FocusedElement is DependencyObject current && IsAncestorOf(current))))
        {
            target.Focus();
        }
        _restoreFocusTo = null;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { IsOpen: true } viewModel)
            return;

        switch (e.Key)
        {
            case Key.Down:
                viewModel.MoveSelection(1);
                ScrollSelectedIntoView();
                e.Handled = true;
                break;
            case Key.Up:
                viewModel.MoveSelection(-1);
                ScrollSelectedIntoView();
                e.Handled = true;
                break;
            case Key.PageDown:
                viewModel.MoveSelection(8);
                ScrollSelectedIntoView();
                e.Handled = true;
                break;
            case Key.PageUp:
                viewModel.MoveSelection(-8);
                ScrollSelectedIntoView();
                e.Handled = true;
                break;
            case Key.Enter:
                if (viewModel.ExecuteSelectedCommand.CanExecute(null))
                    viewModel.ExecuteSelectedCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Escape:
                viewModel.CloseCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private void ScrollSelectedIntoView()
    {
        if (ViewModel?.SelectedItem is { } item)
            ResultsList.ScrollIntoView(item);
    }

    private void OnBackdropMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, Backdrop) && ViewModel is { IsOpen: true } viewModel)
        {
            viewModel.CloseCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnItemClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left &&
            sender is ListBoxItem { DataContext: CommandPaletteItem item } &&
            ViewModel is { IsOpen: true } viewModel)
        {
            viewModel.ExecuteItemCommand.Execute(item);
            e.Handled = true;
        }
    }
}
