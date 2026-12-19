using System.Windows.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class SqlMultiCursorTests
{
    [Fact]
    public void TextInputAppliesAtEveryCursorAndUndoesAsOneEdit() => Sta.Run(() =>
    {
        var editor = new SqlTextEditor { Text = "ID\nNAME\nPRICE" };
        editor.CaretOffset = 0;
        editor.MultiCursor.AddCursor(3);
        editor.MultiCursor.AddCursor(8);

        editor.TextArea.PerformTextInput("t.");
        Assert.Equal("t.ID\nt.NAME\nt.PRICE", editor.Text);
        Assert.Equal([2, 7, 14], editor.MultiCursor.Ranges.Select(r => r.Caret));

        editor.Document.UndoStack.Undo();
        Assert.Equal("ID\nNAME\nPRICE", editor.Text);
        Assert.False(editor.HasMultipleCursors);
        editor.Document.UndoStack.Redo();
        Assert.Equal("t.ID\nt.NAME\nt.PRICE", editor.Text);
    });

    [Fact]
    public void WordOccurrencesAvoidSubstringMatchesAndReplaceDisjointSelections() => Sta.Run(() =>
    {
        var editor = new SqlTextEditor { Text = "ID, ORDER_ID, ID, ID2, ID" };
        editor.CaretOffset = 1;
        editor.MultiCursor.HandleKey(Key.M, ModifierKeys.Control | ModifierKeys.Shift);
        Assert.Equal("ID", editor.SelectedText);
        editor.MultiCursor.HandleKey(Key.M, ModifierKeys.Control | ModifierKeys.Shift);
        Assert.Equal(2, editor.MultiCursor.Ranges.Count);
        editor.MultiCursor.HandleKey(Key.L, ModifierKeys.Control | ModifierKeys.Shift);
        Assert.Equal(3, editor.MultiCursor.Ranges.Count);

        editor.TextArea.PerformTextInput("CODE");
        Assert.Equal("CODE, ORDER_ID, CODE, ID2, CODE", editor.Text);
        Assert.All(editor.MultiCursor.Ranges, range => Assert.Equal(0, range.Length));
    });

    [Fact]
    public void DeletionAndMovementMergeCoincidentCursors() => Sta.Run(() =>
    {
        var editor = new SqlTextEditor { Text = "abc" };
        editor.CaretOffset = 0;
        editor.MultiCursor.AddCursor(1);
        Assert.True(editor.MultiCursor.HandleKey(Key.Back, ModifierKeys.None));
        Assert.Equal("bc", editor.Text);
        Assert.False(editor.HasMultipleCursors);
        Assert.Equal(0, editor.CaretOffset);

        editor.MultiCursor.AddCursor(1);
        editor.MultiCursor.HandleKey(Key.Right, ModifierKeys.Shift);
        Assert.Equal(2, editor.MultiCursor.Ranges.Count);
        editor.TextArea.PerformTextInput("X");
        Assert.Equal("XX", editor.Text);
    });

    [Fact]
    public void LineCursorsRetainTheOriginalColumnAcrossShortLines() => Sta.Run(() =>
    {
        var editor = new SqlTextEditor { Text = "abc\nx\nabc" };
        editor.CaretOffset = 3;
        editor.MultiCursor.AddCursorOnLine(1);
        editor.MultiCursor.AddCursorOnLine(1);
        Assert.Equal([3, 5, 9], editor.MultiCursor.Ranges.Select(r => r.Caret));
        editor.MultiCursor.Paste("1\r\n2\r\n3");
        Assert.Equal("abc1\nx2\nabc3", editor.Text);
    });

    [Fact]
    public void MultiCursorCommentingSkipsInterveningLines() => Sta.Run(() =>
    {
        var editor = new SqlTextEditor { Text = "  one\n  two\n  three" };
        editor.CaretOffset = 2;
        editor.MultiCursor.AddCursor(14);
        editor.ToggleComment();
        Assert.Equal("  -- one\n  two\n  -- three", editor.Text);
        editor.ToggleComment();
        Assert.Equal("  one\n  two\n  three", editor.Text);
        Assert.True(editor.HasMultipleCursors);
    });

    [Fact]
    public void ExternalChangesEscapeAndReadOnlyClearExtraCursors() => Sta.Run(() =>
    {
        var editor = new SqlTextEditor { Text = "abc" };
        editor.MultiCursor.AddCursor(2);
        Assert.True(editor.MultiCursor.HandleKey(Key.Escape, ModifierKeys.None));
        Assert.False(editor.HasMultipleCursors);
        editor.MultiCursor.AddCursor(2);
        editor.Document.Insert(3, "d");
        Assert.False(editor.HasMultipleCursors);
        editor.MultiCursor.AddCursor(2);
        editor.IsReadOnly = true;
        Assert.False(editor.HasMultipleCursors);
        editor.MultiCursor.AddCursor(3);
        Assert.False(editor.HasMultipleCursors);
    });

    [Fact]
    public void EnterUsesEachLinesIndentationAndTabUsesItsColumn() => Sta.Run(() =>
    {
        var editor = new SqlTextEditor { Text = "  a\r\n    b" };
        editor.CaretOffset = 3;
        editor.MultiCursor.AddCursor(editor.Text.Length);
        editor.MultiCursor.HandleKey(Key.Enter, ModifierKeys.None);
        Assert.Equal("  a\r\n  \r\n    b\r\n    ", editor.Text);
        editor.MultiCursor.HandleKey(Key.Tab, ModifierKeys.None);
        Assert.Equal("  a\r\n    \r\n    b\r\n        ", editor.Text);
        editor.MultiCursor.HandleKey(Key.Tab, ModifierKeys.Shift);
        Assert.Equal("  a\r\n\r\n    b\r\n    ", editor.Text);
    });

    [Fact]
    public void SqlTabReportsCursorCountAndNeverExecutesTheBoundingSelection() => Sta.Run(() =>
    {
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        using var model = new SqlEditorViewModel(connections, connections.Add(new FakeSession()), "employee.fdb", 1, new FakeDialogService())
        {
            Text = "select ID from t;\nselect ID from s;",
        };
        var view = new SqlEditorView { DataContext = model };
        var editor = (SqlTextEditor)view.FindName("Editor");
        editor.CaretOffset = 7;
        editor.MultiCursor.SelectOccurrences(all: true);
        Assert.True(editor.HasMultipleCursors);
        Assert.Equal(0, model.SelectionLength);
        Assert.Contains("2 cursors", model.StatusCursorText);
        editor.MultiCursor.Clear();
        Assert.Equal(2, model.SelectionLength);
    });
}
