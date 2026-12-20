using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Features.SavedQueries;

public partial class SavedQueriesView : UserControl
{
    private readonly Dictionary<SqlTextEditor, (SavedQueryCardViewModel Card, PropertyChangedEventHandler Handler)> _editors = [];
    private readonly HashSet<SqlTextEditor> _syncingEditors = [];

    public SavedQueriesView()
    {
        InitializeComponent();
    }

    private void OnTitlePreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is TextBox { DataContext: SavedQueryCardViewModel card })
        {
            if (e.Key == Key.Enter)
            {
                card.CommitTitleCommand.Execute(null);
                Keyboard.ClearFocus();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                card.RevertTitleCommand.Execute(null);
                Keyboard.ClearFocus();
                e.Handled = true;
            }
        }
    }

    private void OnTitleLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: SavedQueryCardViewModel card })
            card.CommitTitleCommand.Execute(null);
    }

    private void OnDescriptionLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: SavedQueryCardViewModel card })
            card.CommitDescriptionCommand.Execute(null);
    }

    private void OnAddTagPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox { DataContext: SavedQueryCardViewModel card })
        {
            card.AddTagCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnParamLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: SavedQueryParameterViewModel param })
            param.CommitCommand.Execute(null);
    }

    private void OnCardSqlEditorLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is SqlTextEditor editor)
            AttachCardSqlEditor(editor);
    }

    private void OnCardSqlEditorDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is SqlTextEditor editor)
            AttachCardSqlEditor(editor);
    }

    private void AttachCardSqlEditor(SqlTextEditor editor)
    {
        DetachCardSqlEditor(editor);
        if (editor.DataContext is not SavedQueryCardViewModel card)
            return;

        SyncEditorFromCard(editor, card);

        PropertyChangedEventHandler handler = (_, args) =>
        {
            if (args.PropertyName == nameof(SavedQueryCardViewModel.EditableSql))
                SyncEditorFromCard(editor, card);
        };
        card.PropertyChanged += handler;
        _editors[editor] = (card, handler);
    }

    private void OnCardSqlEditorUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is SqlTextEditor editor)
            DetachCardSqlEditor(editor);
    }

    private void OnCardSqlEditorTextChanged(object? sender, EventArgs e)
    {
        if (sender is not SqlTextEditor editor || _syncingEditors.Contains(editor))
            return;

        if (editor.DataContext is SavedQueryCardViewModel card && !string.Equals(card.EditableSql, editor.Text, StringComparison.Ordinal))
        {
            _syncingEditors.Add(editor);
            try
            {
                card.EditableSql = editor.Text;
            }
            finally
            {
                _syncingEditors.Remove(editor);
            }
        }
    }

    private void SyncEditorFromCard(SqlTextEditor editor, SavedQueryCardViewModel card)
    {
        if (_syncingEditors.Contains(editor) || string.Equals(editor.Text, card.EditableSql, StringComparison.Ordinal))
            return;

        _syncingEditors.Add(editor);
        try
        {
            editor.Text = card.EditableSql;
        }
        finally
        {
            _syncingEditors.Remove(editor);
        }
    }

    private void DetachCardSqlEditor(SqlTextEditor editor)
    {
        if (_editors.Remove(editor, out var entry))
            entry.Card.PropertyChanged -= entry.Handler;
    }

    private void OnExpandedSqlPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not SqlTextEditor editor || (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            return;

        // Pass wheel events to the outer CardsScroller when the expanded SQL editor cannot scroll further.
        var atTop = editor.VerticalOffset <= 0 && e.Delta > 0;
        var atBottom = editor.VerticalOffset + editor.ViewportHeight >= editor.ExtentHeight - 0.5 && e.Delta < 0;
        if (editor.ExtentHeight <= editor.ViewportHeight || atTop || atBottom)
        {
            e.Handled = true;
            CardsScroller.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = MouseWheelEvent,
                Source = sender,
            });
        }
    }
}
