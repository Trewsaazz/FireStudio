using FireStudio.App.Features.SqlEditor;
using ICSharpCode.AvalonEdit.Document;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class SqlEditingTests
{
    [Fact]
    public void ToggleLineComments_CommentsTheSelectedLines_AtTheirCommonIndent()
    {
        var document = new TextDocument("select a,\n    b\n\nfrom t");

        SqlEditing.ToggleLineComments(document, 0, document.TextLength);

        Assert.Equal("-- select a,\n--     b\n\n-- from t", document.Text);
    }

    [Fact]
    public void ToggleLineComments_UncommentsWhenAllAreComments_AsOneUndoStep()
    {
        var document = new TextDocument("  -- a\n  --b");

        SqlEditing.ToggleLineComments(document, 0, document.TextLength);

        Assert.Equal("  a\n  b", document.Text);
        document.UndoStack.Undo();
        Assert.Equal("  -- a\n  --b", document.Text);
    }

    [Fact]
    public void ToggleLineComments_WithoutSelection_IsTheCaretsLine_AndASelectionEndingAtALineStartLeavesThatLine()
    {
        var document = new TextDocument("one\ntwo\nthree");

        SqlEditing.ToggleLineComments(document, 5, 5);
        Assert.Equal("one\n-- two\nthree", document.Text);

        SqlEditing.ToggleLineComments(document, 0, 4); // "one\n": the line break ends at the start of line 2.
        Assert.Equal("-- one\n-- two\nthree", document.Text);
    }

    [Theory]
    [InlineData(10, 9, 19)]  // Just after the outer "(": it and its ")"
    [InlineData(20, 9, 19)]  // Just after that ")"
    [InlineData(11, 10, 12)] // Just after the inner "("
    [InlineData(3, null, null)]
    public void MatchingBrackets_FindsThePair_IgnoringBracketsInStrings(int caret, int? open, int? close)
    {
        const string text = "select f ((a), 'x(') ";

        var pair = SqlEditing.MatchingBrackets(text, SqlLexer.Tokenize(text), caret);

        Assert.Equal(open is null ? null : (open.Value, close!.Value), pair);
    }
}
