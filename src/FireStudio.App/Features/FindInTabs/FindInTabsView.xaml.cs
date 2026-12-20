using System.Windows.Controls;
using System.Windows.Input;

namespace FireStudio.App.Features.FindInTabs;

public partial class FindInTabsView : UserControl
{
    private FindInTabsViewModel? _viewModel;

    public FindInTabsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as FindInTabsViewModel);
    }

    private void Attach(FindInTabsViewModel? viewModel)
    {
        if (_viewModel is not null)
            _viewModel.FocusSearchRequested -= OnFocusSearchRequested;
        _viewModel = viewModel;
        if (_viewModel is not null)
            _viewModel.FocusSearchRequested += OnFocusSearchRequested;
    }

    private void OnFocusSearchRequested(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        });
    }

    private void OnSearchBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel is not null)
        {
            _viewModel.FindAllCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnReplaceBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel is { ReplaceSelectedCommand: { } cmd } && cmd.CanExecute(null))
        {
            cmd.Execute(null);
            e.Handled = true;
        }
    }

    private void OnMatchesDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel?.SelectedMatch is { } match)
        {
            _viewModel.NavigateMatchCommand.Execute(match);
            e.Handled = true;
        }
    }

    private void OnMatchesPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel?.SelectedMatch is { } match)
        {
            _viewModel.NavigateMatchCommand.Execute(match);
            e.Handled = true;
        }
    }
}
