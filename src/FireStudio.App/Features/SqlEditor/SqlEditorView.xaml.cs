using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using FireStudio.App.Commands;
using FireStudio.App.Features.TableData;
using FireStudio.App.Shell;
using ICSharpCode.AvalonEdit.Document;

namespace FireStudio.App.Features.SqlEditor;

// Keeps the editor and the view model in step: the text both ways, the caret and selection to the
// view model (Run reads them), Firebird's error position back to the caret. The docking manager
// may build this view again when the tab is shown again, so the AvalonEdit document (with its undo
// history) lives on in the view model's EditorState rather than in the view.
public partial class SqlEditorView : UserControl
{
    private SqlEditorViewModel? _viewModel;
    private CommandRegistry? _syncedCommands;
    private bool _syncing;

    public SqlEditorView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as SqlEditorViewModel);
        Editor.TextChanged += OnEditorTextChanged;
        Editor.TextArea.Caret.PositionChanged += (_, _) => PushCaret();
        Editor.TextArea.SelectionChanged += (_, _) => PushCaret();
        Editor.MultiCursor.Changed += (_, _) => PushCaret();
        Editor.BookmarkLinesChanged += (_, _) => PushBookmarks();
        Editor.PreviewMouseWheel += OnEditorMouseWheel;
        Editor.GoToDefinitionRequested += (_, target) =>
            (Window.GetWindow(this)?.DataContext as ShellViewModel)?.OpenSymbolDefinition(_viewModel?.Connection, target);
        Editor.FindUsagesRequested += (_, target) =>
            (Window.GetWindow(this)?.DataContext as ShellViewModel)?.FindSymbolUsages(_viewModel?.Connection, target);
        Loaded += (_, _) =>
        {
            AttachCommandSync();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (_viewModel?.IsFileRun == true)
                    FileEncoding.Focus();
                else
                    Editor.TextArea.Focus();
            });
        };
        Unloaded += (_, _) => DetachCommandSync();
        Grid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnGridScrolled));
    }

    private void Attach(SqlEditorViewModel? viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.ErrorPositionFound -= OnErrorPositionFound;
            _viewModel.CaretMoveRequested -= OnCaretMoveRequested;
            _viewModel.SelectionRevealRequested -= OnSelectionRevealRequested;
            _viewModel.StatementMarkUpdated -= OnStatementMarkUpdated;
            _viewModel.ScriptFailuresChanged -= OnScriptFailuresChanged;
            _viewModel.PauseEditChanged -= OnPauseEditChanged;
            _viewModel.ContinueAnchorChanged -= OnContinueAnchorChanged;
            _viewModel.ReadPausedStatementText = null;
            _viewModel.ReadContinueAnchor = null;
        }

        _viewModel = viewModel;
        Editor.OutlineSource = viewModel is null ? null : viewModel.GetOutlineAsync;
        Editor.CurrentOutline = viewModel is null ? null : () => viewModel.Connection?.Schema.Current;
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
            Editor.BookmarkLines = viewModel.BookmarkLines;
        }
        finally
        {
            _syncing = false;
        }

        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.ErrorPositionFound += OnErrorPositionFound;
        viewModel.CaretMoveRequested += OnCaretMoveRequested;
        viewModel.SelectionRevealRequested += OnSelectionRevealRequested;
        viewModel.StatementMarkUpdated += OnStatementMarkUpdated;
        viewModel.ScriptFailuresChanged += OnScriptFailuresChanged;
        viewModel.PauseEditChanged += OnPauseEditChanged;
        viewModel.ContinueAnchorChanged += OnContinueAnchorChanged;
        viewModel.ReadPausedStatementText = Editor.ReadPausedStatementText;
        viewModel.ReadContinueAnchor = Editor.GetContinuePosition;
        Editor.ShowProblems(viewModel.Problems);
        Editor.ShowScriptProblems(viewModel.ScriptFailures);
        BuildColumns();
        PushCaret();
        PushBookmarks();
        SyncInputBindings();
    }

    private void AttachCommandSync()
    {
        DetachCommandSync();
        if (Window.GetWindow(this)?.DataContext is ShellViewModel shell)
        {
            _syncedCommands = shell.Commands;
            _syncedCommands.GesturesChanged += OnCommandsGesturesChanged;
            SyncInputBindings();
        }
    }

    private void DetachCommandSync()
    {
        if (_syncedCommands is null)
            return;
        _syncedCommands.GesturesChanged -= OnCommandsGesturesChanged;
        _syncedCommands = null;
    }

    private void OnCommandsGesturesChanged(object? sender, EventArgs e) => SyncInputBindings();

    private void SyncInputBindings()
    {
        if (_syncedCommands is null || _viewModel is null)
            return;

        Keymaps.SyncInputBindings(this, _syncedCommands,
        [
            ("sql.run", _viewModel.RunCommand),
            ("sql.runScript", _viewModel.RunScriptCommand),
            ("sql.runFromCaret", _viewModel.RunFromCaretCommand),
            ("sql.continueScript", _viewModel.ContinueCommand),
            ("sql.format", _viewModel.FormatCommand),
        ]);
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
        _viewModel.UpdateCursor(
            Editor.CaretOffset,
            Editor.TextArea.Caret.Line,
            Editor.TextArea.Caret.Column,
            Editor.SelectionStart,
            Editor.HasMultipleCursors ? 0 : Editor.SelectionLength,
            Math.Max(1, Editor.MultiCursor.Ranges.Count));
    }

    private void PushBookmarks()
    {
        if (_syncing || _viewModel is null || _viewModel.BookmarkLines.SequenceEqual(Editor.BookmarkLines))
            return;
        _viewModel.BookmarkLines = [.. Editor.BookmarkLines];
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
            // A check can finish before the text reaches the editor (inside the Text setter).
            Editor.ShowProblems(_viewModel.Problems);
            PushBookmarks();
        }
        else if (e.PropertyName == nameof(SqlEditorViewModel.BookmarkLines) && !_syncing && _viewModel is not null)
            Editor.BookmarkLines = _viewModel.BookmarkLines;
        else if (e.PropertyName == nameof(SqlEditorViewModel.Problems) && _viewModel is not null && Editor.Text == _viewModel.Text)
        {
            // Offsets are in the view model's text: shown once the editor has that text.
            Editor.ShowProblems(_viewModel.Problems);
        }
        else if (e.PropertyName == nameof(SqlEditorViewModel.ResultColumns))
        {
            BuildColumns();
        }
        else if (e.PropertyName is nameof(SqlEditorViewModel.SortColumn) or nameof(SqlEditorViewModel.SortDirection))
        {
            ShowSort();
        }
    }

    // Ctrl+wheel zooms the tab instead of scrolling.
    private void OnEditorMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_viewModel is null || (Keyboard.Modifiers & ModifierKeys.Control) == 0)
            return;
        e.Handled = true;
        if (e.Delta > 0)
            _viewModel.ZoomInCommand.Execute(null);
        else if (e.Delta < 0)
            _viewModel.ZoomOutCommand.Execute(null);
    }

    // The "2 problems" chip: to the next one, as F8 does.
    private void OnProblemsClick(object sender, RoutedEventArgs e) => Editor.GoToProblem(forward: true);

    private void OnCaretMoveRequested(object? sender, int offset)
    {
        Editor.CaretOffset = Math.Clamp(offset, 0, Editor.Document.TextLength);
        Editor.TextArea.Caret.BringCaretToView();
        Editor.TextArea.Focus();
    }

    private void OnSelectionRevealRequested(object? sender, (int Start, int Length) span)
    {
        var start = Math.Clamp(span.Start, 0, Editor.Document.TextLength);
        var length = Math.Clamp(span.Length, 0, Editor.Document.TextLength - start);
        Editor.Select(start, length);
        Editor.CaretOffset = start + length;
        Editor.TextArea.Caret.BringCaretToView();
        Editor.TextArea.Focus();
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
        ShowSort();
    }

    // ---- Sorting ----

    // The view model sorts (keeping the order as more rows load); the grid only shows the arrow.
    // Grid.Columns keeps the result's order even when columns are dragged, so a column's index there
    // is its index in the result.
    private void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        _viewModel?.SortBy(Grid.Columns.IndexOf(e.Column));
    }

    private void ShowSort()
    {
        for (var i = 0; i < Grid.Columns.Count; i++)
            Grid.Columns[i].SortDirection = _viewModel?.SortColumn == i ? _viewModel.SortDirection : null;
    }

    // ---- Loading more on scroll ----

    // Scrolling down to the last row loads the next rows, as Load more does.
    private void OnGridScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange <= 0 || e.OriginalSource is not ScrollViewer scroller || scroller.TemplatedParent != Grid)
            return;
        if (scroller.VerticalOffset + scroller.ViewportHeight >= scroller.ExtentHeight - 1
            && _viewModel?.LoadMoreCommand.CanExecute(null) == true)
        {
            _viewModel.LoadMoreCommand.Execute(null);
        }
    }

    // ---- Copying ----

    // The selected cells as text: their rows in the order shown and their columns in the order
    // shown. With nothing selected, every row shown.
    public string SelectionText(ResultCopyFormat format)
    {
        if (_viewModel is not { } viewModel)
            return string.Empty;

        var shown = Grid.Columns.OrderBy(column => column.DisplayIndex);
        if (Grid.SelectedCells.Count == 0)
            return viewModel.CopyText(format, viewModel.ResultRows, [.. shown.Select(Grid.Columns.IndexOf)]);

        var place = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < viewModel.ResultRows.Count; i++)
            place[viewModel.ResultRows[i]] = i;

        var rows = Grid.SelectedCells.Select(cell => cell.Item).OfType<object?[]>()
            .Distinct(ReferenceEqualityComparer.Instance).Cast<object?[]>()
            .OrderBy(row => place.GetValueOrDefault(row, int.MaxValue));
        var selected = Grid.SelectedCells.Select(cell => cell.Column).ToHashSet();
        return viewModel.CopyText(format, rows, [.. shown.Where(selected.Contains).Select(Grid.Columns.IndexOf)]);
    }

    private void OnCopy(object sender, ExecutedRoutedEventArgs e)
    {
        e.Handled = true;
        Copy(ResultCopyFormat.Tsv);
    }

    private void OnCopyTsv(object sender, RoutedEventArgs e) => Copy(ResultCopyFormat.Tsv);

    private void OnCopyCsv(object sender, RoutedEventArgs e) => Copy(ResultCopyFormat.Csv);

    private void OnCopyInserts(object sender, RoutedEventArgs e) => Copy(ResultCopyFormat.Inserts);

    private void Copy(ResultCopyFormat format)
    {
        if (_viewModel is null || _viewModel.ResultColumns.Count == 0)
            return;
        try
        {
            Clipboard.SetText(SelectionText(format));
        }
        catch (ExternalException ex)
        {
            // Another program has the clipboard open.
            _viewModel.ShowError(ex.Message);
        }
    }

    // Lists the databases afresh (connections come and go) and opens the menu under the button.
    private void OnDatabasePickerClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SqlEditorViewModel editor || sender is not Button { ContextMenu: { } menu } button)
            return;
        editor.RefreshDatabaseChoices();
        // A menu opened from code does not take the button's DataContext the first time.
        menu.DataContext = editor;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnScriptOptionsClick(object sender, RoutedEventArgs e) =>
        ScriptOptionsPopup.IsOpen = !ScriptOptionsPopup.IsOpen;

    private void OnStatementMarkUpdated(object? sender, ScriptStatementMarkEventArgs e)
    {
        switch (e.Action)
        {
            case ScriptMarkAction.ClearAll:
                Editor.ClearStatementMarks();
                break;
            case ScriptMarkAction.ClearFrom:
                Editor.ClearStatementMarksFrom(e.Offset);
                break;
            case ScriptMarkAction.Mark:
                Editor.SetStatementMark(e.Offset, e.Kind, e.Message);
                break;
        }
    }

    private void OnScriptFailuresChanged(object? sender, IReadOnlyList<SqlCheckProblem> failures) =>
        Editor.ShowScriptProblems(failures);

    private void OnPauseEditChanged(object? sender, PauseEditRange? range)
    {
        if (range is { } r)
            Editor.BeginPauseEdit(r.Start, r.Length);
        else
            Editor.EndPauseEdit();
    }

    private void OnContinueAnchorChanged(object? sender, int? offset)
    {
        if (offset is { } pos)
            Editor.SetContinueAnchor(pos);
        else
            Editor.ClearContinueAnchor();
    }

    private void OnLogGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (LogGrid.SelectedItem is ScriptLogRow row)
            _viewModel?.ActivateLogRow(row);
    }

    private void OnLogGridKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && LogGrid.SelectedItem is ScriptLogRow row)
        {
            e.Handled = true;
            _viewModel?.ActivateLogRow(row);
        }
    }

    private void OnCopyLogExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        e.Handled = true;
        CopyLogRows(all: false);
    }

    private void OnCopyLog(object sender, RoutedEventArgs e) => CopyLogRows(all: false);

    private void OnCopyAllLog(object sender, RoutedEventArgs e) => CopyLogRows(all: true);

    private void CopyLogRows(bool all)
    {
        if (_viewModel is null || _viewModel.LogCount == 0)
            return;
        var selected = all ? null : LogGrid.SelectedItems.OfType<ScriptLogRow>();
        try
        {
            Clipboard.SetText(_viewModel.CopyLogText(selected));
        }
        catch (ExternalException ex)
        {
            _viewModel.ShowError(ex.Message);
        }
    }
}
