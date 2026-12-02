using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FireStudio.App.Features.TableData;
using ICSharpCode.AvalonEdit.Document;

namespace FireStudio.App.Features.SqlEditor;

// Keeps the editor and the view model in step: the text both ways, the caret and selection to the
// view model (Run reads them), Firebird's error position back to the caret. The docking manager
// may build this view again when the tab is shown again, so the AvalonEdit document (with its undo
// history) lives on in the view model's EditorState rather than in the view.
public partial class SqlEditorView : UserControl
{
    private SqlEditorViewModel? _viewModel;
    private bool _syncing;

    public SqlEditorView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as SqlEditorViewModel);
        Editor.TextChanged += OnEditorTextChanged;
        Editor.TextArea.Caret.PositionChanged += (_, _) => PushCaret();
        Editor.TextArea.SelectionChanged += (_, _) => PushCaret();
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Editor.TextArea.Focus());
    }

    private void Attach(SqlEditorViewModel? viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.ErrorPositionFound -= OnErrorPositionFound;
        }

        _viewModel = viewModel;
        if (viewModel is null)
            return;

        _syncing = true;
        try
        {
            if (viewModel.EditorState is not TextDocument document || document.Text != viewModel.Text)
            {
                document = new TextDocument(viewModel.Text);
                viewModel.EditorState = document;
            }
            Editor.Document = document;
            Editor.CaretOffset = Math.Clamp(viewModel.CaretOffset, 0, document.TextLength);
        }
        finally
        {
            _syncing = false;
        }

        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.ErrorPositionFound += OnErrorPositionFound;
        BuildColumns();
    }

    private void OnEditorTextChanged(object? sender, EventArgs e)
    {
        if (_syncing || _viewModel is null)
            return;
        _syncing = true;
        try
        {
            _viewModel.Text = Editor.Text;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void PushCaret()
    {
        if (_viewModel is null || _syncing)
            return;
        _viewModel.CaretOffset = Editor.CaretOffset;
        _viewModel.SelectionStart = Editor.SelectionStart;
        _viewModel.SelectionLength = Editor.SelectionLength;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SqlEditorViewModel.Text) && !_syncing && _viewModel is not null && Editor.Text != _viewModel.Text)
        {
            // The text came from elsewhere (a file was opened into the tab): replace it as one undo step.
            _syncing = true;
            try
            {
                Editor.Document.Replace(0, Editor.Document.TextLength, _viewModel.Text);
            }
            finally
            {
                _syncing = false;
            }
        }
        else if (e.PropertyName == nameof(SqlEditorViewModel.ResultColumns))
        {
            BuildColumns();
        }
    }

    // Puts the caret where Firebird says the statement went wrong, and underlines the token there.
    private void OnErrorPositionFound(object? sender, int offset)
    {
        var document = Editor.Document;
        offset = Math.Clamp(offset, 0, document.TextLength);
        Editor.CaretOffset = offset;
        Editor.ErrorOffset = offset;
        var location = document.GetLocation(offset);
        Editor.ScrollTo(location.Line, location.Column);
        Editor.TextArea.Focus();
    }

    // One read-only ValueColumn per result column, the same cells as a table's grid.
    private void BuildColumns()
    {
        Grid.Columns.Clear();
        if (_viewModel is null)
            return;

        var columns = _viewModel.ResultColumns;
        for (var i = 0; i < columns.Count; i++)
            Grid.Columns.Add(new ValueColumn(i, columns[i].Kind, editable: false, stagedRows: false) { Header = ColumnHeader.Create(columns[i], isPrimaryKey: false) });
    }
}
