using System.Windows;
using System.Windows.Controls;
using FireStudio.App.Connections;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class SqlEditorGutterAndNavigationTests
{
    private static SqlTextEditor CreateEditor(string text)
    {
        var editor = new SqlTextEditor { Width = 600, Height = 300, Text = text };
        var host = new Border { Child = editor };
        ControlGalleryTests.ApplyTheme(host.Resources, AppTheme.Merlot);
        host.Measure(new Size(600, 300));
        host.Arrange(new Rect(0, 0, 600, 300));
        host.UpdateLayout();
        return editor;
    }

    [Fact]
    public void StatementMarks_TrackLinesAcrossEdits_AndApplyPriorityOnSameLine() => Sta.Run(() =>
    {
        const string text = "select 1;\ninsert into t values (1);\nbad;\nselect 2;";
        var editor = CreateEditor(text);

        editor.SetStatementMark(0, StatementMarkKind.Succeeded);
        editor.SetStatementMark(text.IndexOf("insert", StringComparison.Ordinal), StatementMarkKind.Skipped);
        editor.SetStatementMark(text.IndexOf("bad", StringComparison.Ordinal), StatementMarkKind.Failed, "Table unknown");
        editor.SetStatementMark(text.IndexOf("select 2", StringComparison.Ordinal), StatementMarkKind.Running);

        Assert.Equal(
            [(1, StatementMarkKind.Succeeded), (2, StatementMarkKind.Skipped), (3, StatementMarkKind.Failed), (4, StatementMarkKind.Running)],
            editor.VisibleStatementMarks);

        // Inserting two lines at the top shifts every mark down by 2 lines.
        editor.Document.Insert(0, "-- a\n-- b\n");
        Assert.Equal(
            [(3, StatementMarkKind.Succeeded), (4, StatementMarkKind.Skipped), (5, StatementMarkKind.Failed), (6, StatementMarkKind.Running)],
            editor.VisibleStatementMarks);

        // ClearFrom removes marks at or after line 5, keeping lines 3 and 4.
        editor.ClearStatementMarksFrom(editor.Document.GetOffset(5, 1));
        Assert.Equal([(3, StatementMarkKind.Succeeded), (4, StatementMarkKind.Skipped)], editor.VisibleStatementMarks);

        // Highest priority wins when two statements share a line.
        editor.SetStatementMark(editor.Document.GetOffset(3, 5), StatementMarkKind.Failed);
        Assert.Equal([(3, StatementMarkKind.Failed), (4, StatementMarkKind.Skipped)], editor.VisibleStatementMarks);
    });

    [Fact]
    public void ScriptProblems_SurviveCheckerPasses_ParticipateInF8_AndHideWhenEdited() => Sta.Run(() =>
    {
        const string text = "selec 1;\ninsert into t values (1);\nupdate t set x = 1;";
        var editor = CreateEditor(text);

        var syntaxOffset = 0;
        var scriptFailOffset = text.IndexOf("insert", StringComparison.Ordinal);
        editor.ShowProblems([new SqlCheckProblem(syntaxOffset, 5, 0, 7, SqlProblemKind.Syntax, "Token unknown")]);
        editor.ShowScriptProblems([new SqlCheckProblem(scriptFailOffset, 6, scriptFailOffset, scriptFailOffset + 25, SqlProblemKind.Other, "PK violation")]);

        // Clearing syntax-check problems leaves runtime script failures intact.
        editor.ShowProblems([]);
        Assert.Single(editor.VisibleProblems);
        Assert.Equal(scriptFailOffset, editor.VisibleProblems[0].Offset);

        // Both participate in F8 / Shift+F8 navigation.
        editor.ShowProblems([new SqlCheckProblem(syntaxOffset, 5, 0, 7, SqlProblemKind.Syntax, "Token unknown")]);
        editor.CaretOffset = 0;
        editor.GoToProblem(forward: true);
        Assert.Equal(scriptFailOffset, editor.CaretOffset);
        editor.GoToProblem(forward: false);
        Assert.Equal(syntaxOffset, editor.CaretOffset);

        // Typing inside the failed statement hides its squiggle.
        editor.Document.Insert(scriptFailOffset + 2, " ");
        Assert.Single(editor.VisibleProblems);
        Assert.Equal(syntaxOffset, editor.VisibleProblems[0].Offset);
    });

    [Fact]
    public void DeletingStatements_HidesProblemsWithDeletedAnchors_AndKeepsUneditedProblems() => Sta.Run(() =>
    {
        const string text = "select 1;\nselect * from customers;\nselect * from orders;";
        var editor = CreateEditor(text);
        var customersStart = text.IndexOf("select * from customers", StringComparison.Ordinal);
        var customersEnd = text.IndexOf(";", customersStart, StringComparison.Ordinal);
        var ordersStart = text.IndexOf("select * from orders", StringComparison.Ordinal);
        var ordersEnd = text.LastIndexOf(';');
        var missingCustomers = new SqlCheckProblem(text.IndexOf("customers", StringComparison.Ordinal), 9,
            customersStart, customersEnd, SqlProblemKind.UnknownObject, "Unknown customers");
        var missingOrders = new SqlCheckProblem(text.IndexOf("orders", StringComparison.Ordinal), 6,
            ordersStart, ordersEnd, SqlProblemKind.UnknownObject, "Unknown orders");
        editor.ShowProblems([missingCustomers, missingOrders]);
        editor.ShowScriptProblems([missingCustomers with { Message = "Script failed" }]);

        // Delete both anchors of the customers statement while leaving the orders statement alone.
        var deleteStart = customersStart - 1;
        var deleteLength = customersEnd + 1 - deleteStart;
        editor.Document.Remove(deleteStart, deleteLength);

        var remaining = Assert.Single(editor.VisibleProblems);
        Assert.Equal(missingOrders.Start - deleteLength, remaining.Offset);
        Assert.Equal("Unknown orders", remaining.Message);

        // A whole-document replacement can also delete the remaining anchor.
        editor.Document.Replace(0, editor.Document.TextLength, "select 2;");
        Assert.Empty(editor.VisibleProblems);
    });

    [Fact]
    public void PauseAndContinueAnchors_TrackLiveEditsAccurately() => Sta.Run(() =>
    {
        const string text = "select 1;\ninsert into t values (1);\nselect 2;";
        var editor = CreateEditor(text);

        var start = text.IndexOf("insert", StringComparison.Ordinal);
        var len = "insert into t values (1)".Length;
        editor.BeginPauseEdit(start, len);
        editor.Document.Replace(start + "insert into t values (".Length, 1, "99");

        Assert.Equal("insert into t values (99)", editor.ReadPausedStatementText());
        editor.EndPauseEdit();
        Assert.Null(editor.ReadPausedStatementText());

        var select2Start = editor.Text.IndexOf("select 2", StringComparison.Ordinal);
        editor.SetContinueAnchor(select2Start);
        editor.Document.Insert(0, "-- comment\n");
        var pos = editor.GetContinuePosition();
        Assert.NotNull(pos);
        Assert.Equal((select2Start + "-- comment\n".Length, 4, 1), pos.Value);

        editor.ClearContinueAnchor();
        Assert.Null(editor.GetContinuePosition());
    });

    [Fact]
    public void HidingTheLineNumbers_KeepsTheRestOfTheGutter() => Sta.Run(() =>
    {
        var editor = CreateEditor("select 1;\nselect 2;");
        var margins = editor.TextArea.LeftMargins;
        var before = margins.Count;
        var numbers = margins.OfType<ICSharpCode.AvalonEdit.Editing.LineNumberMargin>().Single();
        Assert.Equal(Visibility.Visible, numbers.Visibility);

        editor.LineNumbersVisible = false;
        editor.SetStatementMark(0, StatementMarkKind.Succeeded);

        Assert.Equal(Visibility.Collapsed, numbers.Visibility);
        Assert.Equal(before, margins.Count);
        Assert.Equal([(1, StatementMarkKind.Succeeded)], editor.VisibleStatementMarks);

        editor.LineNumbersVisible = true;
        Assert.Equal(Visibility.Visible, numbers.Visibility);
        Assert.Equal(before, margins.Count);
    });

    [Fact]
    public void WordWrap_FollowsTheProperty() => Sta.Run(() =>
    {
        var editor = CreateEditor("select 1;");
        Assert.False(editor.WordWrap);

        editor.WordWrap = true;

        Assert.True(editor.WordWrap);
    });

    [Fact]
    public void GoToLineAndBookmarksNavigateAndWrap() => Sta.Run(() =>
    {
        var editor = CreateEditor("one\ntwo\nthree\nfour");
        Assert.False(editor.GoToLine(0));
        Assert.False(editor.GoToLine(5));
        Assert.True(editor.GoToLine(2));
        editor.ToggleBookmark();
        Assert.True(editor.GoToLine(4));
        editor.ToggleBookmark();
        Assert.Equal([2, 4], editor.BookmarkLines);
        editor.GoToBookmark(forward: true);
        Assert.Equal(2, editor.TextArea.Caret.Line);
        editor.GoToBookmark(forward: false);
        Assert.Equal(4, editor.TextArea.Caret.Line);
        editor.ToggleBookmark();
        Assert.Equal([2], editor.BookmarkLines);
    });

    [Fact]
    public void BookmarksFollowDocumentEditsAndViewRecreation() => Sta.Run(() =>
    {
        var editor = CreateEditor("one\ntwo\nthree\nfour");
        editor.BookmarkLines = [2, 4];
        editor.Document.Insert(0, "-- heading\n");
        Assert.Equal([3, 5], editor.BookmarkLines);
        var deleted = editor.Document.GetLineByNumber(3);
        editor.Document.Remove(deleted.Offset, deleted.TotalLength);
        Assert.Equal([4], editor.BookmarkLines);
        var recreated = new SqlTextEditor { Document = editor.Document };
        Assert.Equal([4], recreated.BookmarkLines);
    });

    [Fact]
    public void SqlSessionRestoresBookmarksAndDiscardsInvalidLines() => Sta.Run(() =>
    {
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var dialogs = new FakeDialogService();
        using var model = new SqlEditorViewModel(connections, connections.Add(new FakeSession()), "employee.fdb", 1, dialogs)
        {
            Text = "one\ntwo\nthree",
        };
        var view = new SqlEditorView { DataContext = model };
        var editor = (SqlTextEditor)view.FindName("Editor");
        editor.GoToLine(2);
        editor.ToggleBookmark();
        Assert.Equal([2], model.BookmarkLines);
        var state = model.SaveState(true);
        Assert.Equal([2], state.BookmarkLines);
        using var restored = SqlEditorViewModel.Restore(connections, state with { BookmarkLines = [0, 2, 2, 99] }, dialogs);
        var restoredView = new SqlEditorView { DataContext = restored };
        var restoredEditor = (SqlTextEditor)restoredView.FindName("Editor");
        Assert.Equal([2], restoredEditor.BookmarkLines);
        Assert.Equal([2], restored.BookmarkLines);
    });

    [Fact]
    public void GoToLineDialogRejectsInvalidInput() => Sta.Run(() =>
    {
        var dialog = new GoToLineDialog(currentLine: 3, lineCount: 8);
        ControlGalleryTests.ApplyTheme(dialog.Resources, AppTheme.Forge);
        var input = (TextBox)dialog.FindName("LineBox");
        var go = (Button)dialog.FindName("GoButton");
        Assert.Equal("3", input.Text);
        Assert.True(go.IsEnabled);
        input.Text = "0";
        Assert.False(go.IsEnabled);
        input.Text = "9";
        Assert.False(go.IsEnabled);
        input.Text = "abc";
        Assert.False(go.IsEnabled);
        input.Text = "8";
        Assert.True(go.IsEnabled);
    });
}
