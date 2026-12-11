using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.History;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class SqlEditorScriptRunTests : IDisposable
{
    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);
    private readonly FakeDialogService _dialogs = new();
    private readonly List<SqlEditorViewModel> _editors = [];
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"firestudio-script-vm-{Guid.NewGuid():N}");

    public SqlEditorScriptRunTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        foreach (var editor in _editors)
            editor.Dispose();
        _connections.Dispose();
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    private (SqlEditorViewModel Editor, FakeSession EditorSession) CreateEditor(
        bool production = false, TimeProvider? time = null)
    {
        var editorSession = new FakeSession();
        var active = _connections.Add(new FakeSession { Another = editorSession }, isProduction: production);
        var editor = new SqlEditorViewModel(_connections, active, "employee.fdb", _editors.Count + 1, _dialogs, time: time);
        _editors.Add(editor);
        return (editor, editorSession);
    }

    private static QueryResultData Rows(params long[] ids) => new()
    {
        Columns = [new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer }],
        Rows = ids.Select(id => new object?[] { id }).ToList(),
    };

    private static CoreException FirebirdError(string message = "Table unknown") =>
        new(message, CoreErrorKind.Database, [335544580L], -204, "42S02");

    [Fact]
    public async Task RunScript_RunsWholeTextOrSelection_AndRecordsOneHistoryEntry()
    {
        var (editor, session) = CreateEditor();
        var history = new List<QueryHistoryEntry>();
        editor.StatementRan += (_, e) => history.Add(e);
        editor.Text = "insert into t values (1);\ninsert into t values (2);\nselect 3 from rdb$database;";
        session.TransactionQuery = (sql, _) => sql.StartsWith("select", StringComparison.OrdinalIgnoreCase)
            ? Rows(3)
            : new QueryResultData { Columns = [], Rows = [], RowsAffected = 1 };

        await editor.RunScriptCommand.ExecuteAsync(null);

        Assert.Equal(3, editor.LogCount);
        Assert.Equal(0, editor.LogErrorCount);
        var entry = Assert.Single(history);
        Assert.Equal(QueryOutcome.Executed, entry.Outcome);
        Assert.Equal(3, entry.Count);
        Assert.Equal(2, editor.OutputTabs.Count); // Results + Log
        Assert.False(editor.IsLogTabSelected);
        Assert.Equal([3L], editor.ResultRows.Select(r => (long)r[0]!));

        // Selection runs only the selected range.
        session.Transactions.Clear();
        editor.SelectionStart = editor.Text.IndexOf("insert into t values (2)", StringComparison.Ordinal);
        editor.SelectionLength = "insert into t values (2);".Length;
        await editor.RunScriptCommand.ExecuteAsync(null);
        Assert.Equal(1, editor.LogCount);
        Assert.Equal(["insert into t values (2)"], Assert.Single(session.Transactions).ExecutedSql);
    }

    [Fact]
    public async Task RunFromCaret_StartsAtCaretStatement_AndRespectsSetTerm()
    {
        var (editor, session) = CreateEditor();
        editor.Text = "select 1;\nset term ^ ;\ncreate procedure p as begin end^\nselect 2^";
        editor.CaretOffset = editor.Text.IndexOf("create procedure", StringComparison.Ordinal);

        await editor.RunFromCaretCommand.ExecuteAsync(null);

        Assert.Equal(2, editor.LogCount);
        Assert.Equal(["create procedure p as begin end"], session.ExecutedSql);
        Assert.Equal(["select 2"], Assert.Single(session.Transactions).ExecutedSql);
    }

    [Fact]
    public async Task MultipleSelects_CreateNumberedTabsCappedAt20_WithLoadMoreOnlyOnLast()
    {
        var (editor, session) = CreateEditor();
        var counter = 0L;
        session.TransactionQuery = (_, _) =>
        {
            counter++;
            return new QueryResultData
            {
                Columns = [new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer }],
                Rows = [[counter]],
                Truncated = true,
            };
        };
        session.MoreRows = _ => [[999L]];
        editor.ScriptMode = ScriptMode.EachStatement;
        session.Query = session.TransactionQuery;

        editor.Text = string.Join("\n", Enumerable.Range(1, 22).Select(i => $"select {i} from t;"));
        await editor.RunScriptCommand.ExecuteAsync(null);

        // 20 result tabs (Results 3 .. Results 22) + Log tab = 21 tabs.
        Assert.Equal(21, editor.OutputTabs.Count);
        var resultTabs = editor.OutputTabs.OfType<ResultOutputTab>().ToList();
        Assert.Equal("Results 3", resultTabs[0].Header);
        Assert.Equal("Results 22", resultTabs[^1].Header);
        Assert.Same(resultTabs[^1], editor.SelectedOutputTab);

        // Only the last tab can LoadMore.
        Assert.True(editor.HasMoreRows);
        Assert.True(editor.LoadMoreCommand.CanExecute(null));

        editor.FilterText = "22";
        editor.SelectedOutputTab = resultTabs[0];
        Assert.False(editor.HasMoreRows);
        Assert.False(editor.LoadMoreCommand.CanExecute(null));
        Assert.Equal(string.Empty, editor.FilterText); // Independent filter per tab.

        editor.SelectedOutputTab = resultTabs[^1];
        Assert.Equal("22", editor.FilterText);
        Assert.True(editor.LoadMoreCommand.CanExecute(null));
    }

    [Fact]
    public async Task Pause_EditAndRetry_UpdatesOffsetDelta_AndCompletesScript()
    {
        var (editor, session) = CreateEditor();
        editor.ScriptMode = ScriptMode.EachStatement;
        editor.ScriptOnError = ScriptOnError.Pause;
        session.Query = (sql, _) => sql.Contains("bad", StringComparison.Ordinal)
            ? throw FirebirdError("Table unknown: BAD")
            : Rows(1);

        editor.Text = "select 1;\nselect * from bad;\nselect * from good2;";
        var marks = new List<ScriptStatementMarkEventArgs>();
        editor.StatementMarkUpdated += (_, e) => marks.Add(e);

        var run = editor.RunScriptCommand.ExecuteAsync(null);
        await Task.Yield();

        Assert.True(editor.IsPaused);
        Assert.False(editor.IsEditorReadOnly);
        Assert.NotNull(editor.PausedErrorHeader);
        Assert.Contains("BAD", editor.PausedErrorDetail);

        // Edit "bad" -> "good_table" directly in editor Text.
        editor.Text = "select 1;\nselect * from good_table;\nselect * from good2;";
        editor.RetryCommand.Execute(null);
        await run;

        Assert.False(editor.IsPaused);
        Assert.Equal(0, editor.LogErrorCount);
        Assert.Equal(["select 1", "select * from bad", "select * from good_table", "select * from good2"], session.ExecutedSql);
        // The 3rd statement mark should point to "select * from good2" in the edited text.
        var lastMark = marks.Last(m => m.Action == ScriptMarkAction.Mark && m.Kind == StatementMarkKind.Succeeded);
        Assert.Equal(editor.Text.IndexOf("select * from good2", StringComparison.Ordinal), lastMark.Offset);
    }

    [Fact]
    public async Task Pause_SkipSkipAllStopAndContinue_WorkAsDesigned()
    {
        var (editor, session) = CreateEditor();
        editor.ScriptMode = ScriptMode.EachStatement;
        editor.ScriptOnError = ScriptOnError.Pause;
        session.Query = (sql, _) => sql.Contains("bad", StringComparison.Ordinal)
            ? throw FirebirdError()
            : Rows(1);

        editor.Text = "bad 1;\nbad 2;\nbad 3;\nselect 4;";
        var run = editor.RunScriptCommand.ExecuteAsync(null);
        await Task.Yield();
        Assert.True(editor.IsPaused);

        editor.SkipCommand.Execute(null);
        await Task.Yield();
        Assert.True(editor.IsPaused);

        editor.StopPausedCommand.Execute(null);
        await run;

        Assert.True(editor.CanContinue);
        Assert.Equal(2, editor.LogErrorCount);

        // Continue from bad 3 with SkipAll.
        var continueRun = editor.ContinueCommand.ExecuteAsync(null);
        await Task.Yield();
        Assert.True(editor.IsPaused);
        editor.SkipAllCommand.Execute(null);
        await continueRun;

        Assert.False(editor.CanContinue);
        Assert.Equal(["select 4"], session.ExecutedSql.TakeLast(1));
    }

    [Fact]
    public async Task DisconnectWhilePaused_UnblocksRunCleanly()
    {
        var (editor, session) = CreateEditor();
        editor.ScriptMode = ScriptMode.EachStatement;
        editor.ScriptOnError = ScriptOnError.Pause;
        session.Query = (_, _) => throw FirebirdError();
        editor.Text = "bad 1;";

        var run = editor.RunScriptCommand.ExecuteAsync(null);
        await Task.Yield();
        Assert.True(editor.IsPaused);

        _connections.Disconnect(editor.Connection!);
        await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.False(editor.IsRunning);
        Assert.False(editor.IsPaused);
        Assert.False(editor.CanContinue);
    }

    [Fact]
    public async Task LogFiltering_Copy_SaveLog_AndJumpToEditorOrInputFile()
    {
        var subPath = Path.Combine(_folder, "sub.sql");
        File.WriteAllText(subPath, "select 10;");
        var (editor, session) = CreateEditor();
        editor.ScriptMode = ScriptMode.EachStatement;
        editor.ScriptOnError = ScriptOnError.Continue;
        session.Query = (sql, _) => sql.Contains("bad", StringComparison.Ordinal)
            ? throw FirebirdError()
            : sql.Contains("missing_t", StringComparison.Ordinal)
                ? throw new CoreException("Table unknown", CoreErrorKind.Database, [335544351L, 336397206L], -607, "42000")
                : Rows(1);
        editor.Text = $"bad 1;\ndrop table missing_t;\ninput '{subPath}';";

        await editor.RunScriptCommand.ExecuteAsync(null);

        Assert.Equal(4, editor.LogCount);
        Assert.Equal(1, editor.LogErrorCount);
        Assert.Equal(1, editor.LogSkippedCount); // Ignored harmless drop counts under Skipped/Ignored filter.

        editor.SetLogFilterCommand.Execute(ScriptLogFilter.Errors);
        Assert.Single(editor.FilteredLogRows);
        Assert.Equal(ScriptEntryStatus.Failed, editor.FilteredLogRows[0].Status);

        editor.SetLogFilterCommand.Execute(ScriptLogFilter.Skipped);
        Assert.Single(editor.FilteredLogRows);
        Assert.Equal(ScriptEntryStatus.Ignored, editor.FilteredLogRows[0].Status);

        editor.SetLogFilterCommand.Execute(ScriptLogFilter.All);
        Assert.Equal(4, editor.FilteredLogRows.Count);

        var tsv = editor.CopyLogText(null);
        Assert.Contains("bad 1", tsv);

        var savePath = Path.Combine(_folder, "run.csv");
        _dialogs.FileToSave = savePath;
        editor.SaveLogCommand.Execute(null);
        Assert.True(File.Exists(savePath));
        Assert.Contains("#,Status,Line,Statement,Outcome,Time,Message", File.ReadAllText(savePath));

        // Double-clicking editor row moves caret; double-clicking INPUT row raises OpenFileAtLineRequested.
        int? movedTo = null;
        (string File, int Line)? openedFile = null;
        editor.CaretMoveRequested += (_, offset) => movedTo = offset;
        editor.OpenFileAtLineRequested += (_, target) => openedFile = target;

        editor.ActivateLogRow(editor.FilteredLogRows[0]);
        Assert.Equal(0, movedTo);

        var inputRow = editor.FilteredLogRows.First(r => r.InputFilePath is not null);
        editor.ActivateLogRow(inputRow);
        Assert.Equal((subPath, 1), openedFile);
    }

    [Fact]
    public async Task Production_OneTransactionWarning_AndAtEndModes()
    {
        var (editor, session) = CreateEditor(production: true);
        editor.ScriptMode = ScriptMode.OneTransaction;
        editor.ScriptAtEnd = ScriptAtEnd.LeaveOpen;
        editor.Text = "create table t (id int);\ninsert into t values (1);";

        // Production run prompt (Danger) + OneTransaction prompt (Use isql-compatible mode).
        _dialogs.ChooseAnswers.Enqueue("Run on Production");
        _dialogs.ChooseAnswers.Enqueue("Use isql-compatible mode");

        await editor.RunScriptCommand.ExecuteAsync(null);

        Assert.Equal(2, _dialogs.Chosen.Count);
        Assert.Contains("2 statements", _dialogs.Chosen[0].Message);
        Assert.True(editor.IsInTransaction);
        Assert.False(editor.AutoCommit); // LeaveOpen flipped AutoCommit off so user can Commit/Rollback.
        Assert.Equal(TransactionIsolation.Snapshot, editor.Isolation);
    }

    [Fact]
    public async Task CommitIfNoErrors_KeepsAutoCommitOnWhenCommitted()
    {
        var (editor, session) = CreateEditor();
        editor.ScriptMode = ScriptMode.IsqlCompatible;
        editor.ScriptAtEnd = ScriptAtEnd.CommitIfNoErrors;
        editor.Text = "insert into t values (1);";

        await editor.RunScriptCommand.ExecuteAsync(null);

        Assert.True(editor.AutoCommit);
        Assert.False(editor.IsInTransaction);
        Assert.True(Assert.Single(session.Transactions).Committed);
    }
}
