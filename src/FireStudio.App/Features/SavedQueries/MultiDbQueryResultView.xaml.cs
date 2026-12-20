using System.Collections.Specialized;
using System.Windows.Controls;
using System.Windows.Data;

namespace FireStudio.App.Features.SavedQueries;

public partial class MultiDbQueryResultView : UserControl
{
    private MultiDbTargetResultViewModel? _currentTarget;

    public MultiDbQueryResultView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachViewModel();
    }

    private void AttachViewModel()
    {
        if (DataContext is not MultiDbQueryResultViewModel vm)
            return;

        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MultiDbQueryResultViewModel.SelectedTarget))
                AttachTarget(vm.SelectedTarget);
        };
        AttachTarget(vm.SelectedTarget);
    }

    private void AttachTarget(MultiDbTargetResultViewModel? target)
    {
        if (_currentTarget is not null)
            _currentTarget.Columns.CollectionChanged -= OnColumnsChanged;

        _currentTarget = target;
        if (_currentTarget is not null)
            _currentTarget.Columns.CollectionChanged += OnColumnsChanged;

        RebuildColumns();
    }

    private void OnColumnsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildColumns();

    private void RebuildColumns()
    {
        ResultsGrid.Columns.Clear();
        if (_currentTarget is null)
            return;

        for (var i = 0; i < _currentTarget.Columns.Count; i++)
        {
            var col = _currentTarget.Columns[i];
            ResultsGrid.Columns.Add(new DataGridTextColumn
            {
                Header = col.Name,
                Binding = new Binding($"[{i}]"),
            });
        }
    }
}
