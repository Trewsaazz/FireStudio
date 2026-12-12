using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.AvalonEdit.Document;

namespace FireStudio.App.Features.SchemaCompare;

public partial class DatabaseCompareView : UserControl
{
    private DatabaseCompareViewModel? _viewModel;

    public DatabaseCompareView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as DatabaseCompareViewModel);
        Loaded += (_, _) => Attach(DataContext as DatabaseCompareViewModel);
        Unloaded += (_, _) => Attach(null);
    }

    private void Attach(DatabaseCompareViewModel? viewModel)
    {
        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _viewModel = viewModel;
        if (viewModel is null)
            return;

        SyncScriptEditor.FontSize = Math.Clamp(viewModel.EditorFontSize, 8, 32);
        SyncScriptEditor.Document = new TextDocument(viewModel.SyncScript);
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel is null)
            return;

        if (e.PropertyName == nameof(DatabaseCompareViewModel.SyncScript))
            SyncScriptEditor.Document = new TextDocument(_viewModel.SyncScript);
        else if (e.PropertyName == nameof(DatabaseCompareViewModel.EditorFontSize))
            SyncScriptEditor.FontSize = Math.Clamp(_viewModel.EditorFontSize, 8, 32);
    }

    private void OnCopyScript(object sender, RoutedEventArgs e) =>
        _viewModel?.CopyScript(Clipboard.SetText);
}
