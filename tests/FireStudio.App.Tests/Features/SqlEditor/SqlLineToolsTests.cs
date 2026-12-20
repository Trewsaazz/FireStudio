using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using ICSharpCode.AvalonEdit.Document;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class SqlLineToolsTests
{
    [Fact]
    public void DuplicateLastLinePreservesTheExistingNewlineAndCaret()
    {
        var document = new TextDocument("first\r\nsecond");
        var result = SqlLineTools.Apply(document, document.TextLength, document.TextLength, [], SqlLineCommand.Duplicate);
        Assert.Equal("first\r\nsecond\r\nsecond", document.Text);
        Assert.Equal(document.TextLength, result.Caret);
        document.UndoStack.Undo();
        Assert.Equal("first\r\nsecond", document.Text);
    }

    [Fact]
    public void DuplicateSelectedLinesKeepsTheirMixedDelimiters()
    {
        var document = new TextDocument("a\r\nb\nc");
        var result = SqlLineTools.Apply(document, 0, 5, [3], SqlLineCommand.Duplicate);
        Assert.Equal("a\r\nb\na\r\nb\nc", document.Text);
        Assert.Equal("a\r\nb\n", document.GetText(result.Anchor, result.Caret - result.Anchor));
        Assert.Equal([5], result.Bookmarks);
    }

    [Fact]
    public void MoveSelectedBlockUpPreservesMixedDelimitersAndBookmarks()
    {
        var document = new TextDocument("a\r\nbb\nccc\rdd");
        var result = SqlLineTools.Apply(document, 3, 10, [1, 2, 4], SqlLineCommand.MoveUp);
        Assert.Equal("bb\nccc\r\na\rdd", document.Text);
        Assert.Equal("bb\nccc\r\n", document.GetText(result.Anchor, result.Caret - result.Anchor));
        Assert.Equal([3, 1, 4], result.Bookmarks);
        document.UndoStack.Undo();
        Assert.Equal("a\r\nbb\nccc\rdd", document.Text);
    }

    [Fact]
    public void MoveSelectedLineToEndDoesNotCreateATrailingNewline()
    {
        var document = new TextDocument("a\r\nb");
        var result = SqlLineTools.Apply(document, 0, 3, [1], SqlLineCommand.MoveDown);
        Assert.Equal("b\r\na", document.Text);
        Assert.Equal("a", document.GetText(result.Anchor, result.Caret - result.Anchor));
        Assert.Equal([2], result.Bookmarks);
        SqlLineTools.Apply(document, result.Anchor, result.Caret, result.Bookmarks, SqlLineCommand.MoveDown);
        Assert.Equal("b\r\na", document.Text);
    }

    [Fact]
    public void JoinLinesKeepsInitialIndentAndCollapsesBoundaryWhitespace()
    {
        var document = new TextDocument("  abc  \r\n  def \n\t ghi");
        var result = SqlLineTools.Apply(document, 0, document.TextLength, [1, 2, 3], SqlLineCommand.Join);
        Assert.Equal("  abc def ghi", document.Text);
        Assert.Equal([1], result.Bookmarks);
        Assert.Equal(document.TextLength, result.Caret);
        document.UndoStack.Undo();
        Assert.Equal("  abc  \r\n  def \n\t ghi", document.Text);
    }

    [Fact]
    public void SortLinesKeepsDelimitersAndTracksTheBookmarkedContent()
    {
        var document = new TextDocument("b\r\nA\nc\r");
        var result = SqlLineTools.Apply(document, 0, document.TextLength, [1], SqlLineCommand.Sort);
        Assert.Equal("A\r\nb\nc\r", document.Text);
        Assert.Equal([2], result.Bookmarks);
    }

    [Fact]
    public void CaseConversionWorksOnSelectionOrCurrentLine()
    {
        var document = new TextDocument("aBc\nDeF");
        var selected = SqlLineTools.Apply(document, 3, 1, [1], SqlLineCommand.UpperCase);
        Assert.Equal("aBC\nDeF", document.Text);
        Assert.Equal(3, selected.Anchor);
        Assert.Equal(1, selected.Caret);
        var line = SqlLineTools.Apply(document, 5, 5, [], SqlLineCommand.LowerCase);
        Assert.Equal("aBC\ndef", document.Text);
        Assert.Equal(5, line.Caret);
    }

    [Fact]
    public void EditorCommandRetainsBookmarkOnMovedLineAndHonorsReadOnly() => Sta.Run(() =>
    {
        var editor = new SqlTextEditor { Text = "one\ntwo\nthree" };
        editor.GoToLine(2);
        editor.ToggleBookmark();
        editor.ApplyLineTool(SqlLineCommand.MoveUp);
        Assert.Equal("two\none\nthree", editor.Text);
        Assert.Equal([1], editor.BookmarkLines);
        Assert.Equal(1, editor.TextArea.Caret.Line);
        editor.IsReadOnly = true;
        editor.ApplyLineTool(SqlLineCommand.Duplicate);
        Assert.Equal("two\none\nthree", editor.Text);
    });
}
