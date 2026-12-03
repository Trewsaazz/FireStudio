using System.IO;
using System.Text;
using FireStudio.App.Connections;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class SqlEditorViewModelTests : IDisposable
{
    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeSession _session = new();

    // The editor's own connection, which statements run on.
    private readonly FakeSession _editorSession = new();
    private readonly SqlEditorViewModel _editor;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"firestudio-sql-{Guid.NewGuid():N}");

    public SqlEditorViewModelTests()
    {
        _session.Another = _editorSession;
        var connection = _connections.Add(_session);
        _editor = new SqlEditorViewModel(_connections, connection, "employee.fdb", 1, _dialogs);
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        _editor.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static QueryResultData Rows(int count, bool truncated = false) => new()
    {
        Columns = [new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer }],
        Rows = Enumerable.Range(1, count).Select(i => new object[] { (long)i }).ToList(),
        Truncated = truncated,
    };

    private static QueryResultData Affected(long count) => new() { Columns = [], Rows = [], RowsAffected = count };

    private async Task RunAsync(string text, int caret = 0, int selectionStart = 0, int selectionLength = 0)
    {
        _editor.Text = text;
        _editor.CaretOffset = caret;
        _editor.SelectionStart = selectionStart;
        _editor.SelectionLength = selectionLength;
        await _editor.RunCommand.ExecuteAsync(null);
    }

    [Fact]
    public void NewEditor_IsNumberedOnItsDatabase_AndMarksChangesInItsTitle()
    {
        Assert.Equal("SQL 1 (employee.fdb)", _editor.Title);
        Assert.False(_editor.HasChanges);
        Assert.Equal("sql:1", _editor.ContentId);

        _editor.Text = "select 1 from rdb$database";

        Assert.True(_editor.HasChanges);
        Assert.Equal("SQL 1* (employee.fdb)", _editor.Title);
    }

    [Fact]
    public async Task Run_WithoutSelection_RunsTheStatementAtTheCaret_ReadingAtMostMaxRows()
    {
        var maxRows = 0;
        _editorSession.Query = (_, max) => { maxRows = max; return Rows(3); };

        await RunAsync("select 1 from a;\nselect 2 from b;\nselect 3 from c;", caret: 20);

        Assert.Equal(["select 2 from b"], _editorSession.ExecutedSql);
        Assert.Equal(SqlEditorViewModel.MaxRows, maxRows);
        Assert.Equal("ID", Assert.Single(_editor.ResultColumns).Name);
        Assert.Equal(3, _editor.ResultRows.Count);
        Assert.StartsWith("3 rows · ", _editor.Summary);
        Assert.EndsWith(" ms", _editor.Summary);
        Assert.Null(_editor.ErrorMessage);
    }

    [Fact]
    public async Task Run_WithASelection_RunsEachStatementInIt_AndShowsTheLastRows()
    {
        _editorSession.Query = (sql, _) => sql.StartsWith("select", StringComparison.Ordinal) ? Rows(2) : Affected(1);
        const string text = "delete from a;\ninsert into b values (1); select * from b;\nselect 9 from c;";

        await RunAsync(text, selectionStart: 0, selectionLength: text.IndexOf("select 9", StringComparison.Ordinal));

        Assert.Equal(["delete from a", "insert into b values (1)", "select * from b"], _editorSession.ExecutedSql);
        Assert.Equal(2, _editor.ResultRows.Count);
        Assert.StartsWith("3 statements executed · ", _editor.Summary);
    }

    [Theory]
    [InlineData(1, false, "1 row")]
    [InlineData(1000, true, "First 1,000 rows (there are more)")]
    public async Task Run_SummarisesTheRows(int count, bool truncated, string expected)
    {
        using var culture = new CultureScope("en-US");
        _editorSession.Query = (_, _) => Rows(count, truncated);

        await RunAsync("select id from t");

        Assert.StartsWith(expected + " · ", _editor.Summary);
    }

    [Fact]
    public async Task Run_DataChangesAndDdl_SayWhatTheyDid_AndClearOldRows()
    {
        _editorSession.Query = (_, _) => Rows(5);
        await RunAsync("select id from t");

        _editorSession.Query = (_, _) => Affected(2);
        await RunAsync("update t set x = 1");
        Assert.StartsWith("2 rows affected · ", _editor.Summary);
        Assert.Empty(_editor.ResultColumns);
        Assert.Empty(_editor.ResultRows);

        _editorSession.Query = (_, _) => Affected(1);
        await RunAsync("delete from t where id = 1");
        Assert.StartsWith("1 row affected · ", _editor.Summary);

        _editorSession.Query = null;
        await RunAsync("create table u (id integer)");
        Assert.StartsWith("Statement executed · ", _editor.Summary);
    }

    [Fact]
    public async Task Run_Error_ShowsFirebirdsMessage_AndPointsAtItsPosition()
    {
        _editorSession.QueryFailure = new CoreException("Dynamic SQL Error\n-Token unknown - line 2, column 3\n-frm", CoreErrorKind.Database);
        var positions = new List<int>();
        _editor.ErrorPositionFound += (_, offset) => positions.Add(offset);
        const string text = "select 1 from a;\nselect *\n  frm b;";

        await RunAsync(text, caret: text.Length);

        Assert.Contains("Token unknown", _editor.ErrorMessage);
        Assert.Equal([text.IndexOf("frm", StringComparison.Ordinal)], positions);
        Assert.StartsWith("Failed · ", _editor.Summary);
        Assert.False(_editor.IsRunning);
    }

    [Fact]
    public async Task Run_ErrorInAScript_SaysWhichStatement_AndStopsThere()
    {
        _editorSession.Query = (sql, _) => sql.Contains("bad", StringComparison.Ordinal)
            ? throw new CoreException("Table unknown BAD", CoreErrorKind.Database)
            : Affected(1);
        const string text = "delete from a; delete from bad; delete from c;";

        await RunAsync(text, selectionStart: 0, selectionLength: text.Length);

        Assert.Equal(["delete from a", "delete from bad"], _editorSession.ExecutedSql);
        Assert.StartsWith("Statement 2 of 3 failed", _editor.ErrorMessage);
        Assert.Contains("Table unknown BAD", _editor.ErrorMessage);
    }

    [Fact]
    public async Task Run_UsesTheEditorConnection()
    {
        await RunAsync("select 1 from rdb$database");

        Assert.Equal(["select 1 from rdb$database"], _editorSession.ExecutedSql);
        Assert.Empty(_session.ExecutedSql);
    }

    [Fact]
    public async Task Stop_CancelsASingleStatement()
    {
        _editorSession.Pending = new TaskCompletionSource<QueryResultData>();
        _editor.Text = "select count(*) from big";

        var run = _editor.RunCommand.ExecuteAsync(null);
        Assert.True(_editor.IsRunning);
        _editor.StopCommand.Execute(null);
        await run;

        Assert.False(_editor.IsRunning);
        Assert.Null(_editor.ErrorMessage);
        Assert.StartsWith("Cancelled · ", _editor.Summary);
        Assert.Equal(1, _editorSession.CancelledCount);
    }

    [Fact]
    public async Task Stop_DuringScript_ReportsHowManyFinished_AndKeepsTheirRows()
    {
        // The first statement answers at once, the second waits until stopped.
        _editorSession.Query = (_, _) => Rows(2);
        _editorSession.Pending = new TaskCompletionSource<QueryResultData>();
        _editorSession.PendingSql = "select * from big";
        _editor.Text = "select * from a; select * from big; select * from c";
        _editor.SelectionStart = 0;
        _editor.SelectionLength = _editor.Text.Length;

        var run = _editor.RunCommand.ExecuteAsync(null);
        _editor.StopCommand.Execute(null);
        await run;

        Assert.StartsWith("Cancelled after 1 of 3 statements · ", _editor.Summary);
        Assert.Equal(["select * from a", "select * from big"], _editorSession.ExecutedSql);
        Assert.Equal(2, _editor.ResultRows.Count);
        Assert.Null(_editor.ErrorMessage);
    }

    [Fact]
    public async Task Stop_IsOnlyAvailableWhileRunning()
    {
        Assert.False(_editor.StopCommand.CanExecute(null));

        _editorSession.Pending = new TaskCompletionSource<QueryResultData>();
        _editor.Text = "select 1 from rdb$database";
        var run = _editor.RunCommand.ExecuteAsync(null);
        Assert.True(_editor.StopCommand.CanExecute(null));
        Assert.False(_editor.RunCommand.CanExecute(null));

        _editorSession.Pending.SetResult(Rows(1));
        await run;
        Assert.False(_editor.StopCommand.CanExecute(null));
    }

    [Fact]
    public async Task Stop_Twice_OrAfterTheRun_DoesNothingMore()
    {
        _editorSession.Pending = new TaskCompletionSource<QueryResultData>();
        _editor.Text = "select 1 from rdb$database";
        var run = _editor.RunCommand.ExecuteAsync(null);

        _editor.StopCommand.Execute(null);
        _editor.StopCommand.Execute(null);
        await run;
        _editor.StopCommand.Execute(null);

        Assert.Equal(1, _editorSession.CancelledCount);
        Assert.StartsWith("Cancelled · ", _editor.Summary);
    }

    [Fact]
    public async Task Close_WhileRunning_StopsTheStatement()
    {
        // Otherwise it would hold the editor connection, which every tab on the database shares.
        _editorSession.Pending = new TaskCompletionSource<QueryResultData>();
        _editor.Text = "select count(*) from big";
        var run = _editor.RunCommand.ExecuteAsync(null);

        _editor.Dispose();
        await run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(1, _editorSession.CancelledCount);
    }

    [Fact]
    public async Task Run_NothingThere_SaysSo()
    {
        await RunAsync("  -- just a note");

        Assert.Empty(_editorSession.ExecutedSql);
        Assert.Equal("There is no statement to run.", _editor.Summary);
    }

    [Fact]
    public void Disconnect_KeepsTheText_AndRunWaitsForTheSameDatabase()
    {
        _editor.Text = "select 1 from rdb$database";

        _connections.Disconnect(_connections.Connections.Single());

        Assert.False(_editor.IsConnected);
        Assert.False(_editor.RunCommand.CanExecute(null));
        Assert.Equal("Not connected. Connect to employee.fdb to run statements.", _editor.StatusText);
        Assert.Equal("select 1 from rdb$database", _editor.Text);

        _connections.Add(new FakeSession("C:/data/other.fdb"));
        Assert.False(_editor.IsConnected);

        var again = _connections.Add(new FakeSession("C:/DATA/EMPLOYEE.FDB"));
        Assert.Same(again, _editor.Connection);
        Assert.True(_editor.RunCommand.CanExecute(null));
    }

    [Fact]
    public void Save_AsksWhereTheFirstTime_ThenWritesThere()
    {
        var path = Path.Combine(_folder, "report.sql");
        _dialogs.FileToSave = path;
        _editor.Text = "select 1 from rdb$database;";

        Assert.True(_editor.Save());
        Assert.Equal(["SQL 1.sql"], _dialogs.SuggestedNames);
        Assert.Equal("select 1 from rdb$database;", File.ReadAllText(path));
        Assert.False(_editor.HasChanges);
        Assert.Equal("report.sql (employee.fdb)", _editor.Title);

        _editor.Text += "\nselect 2 from rdb$database;";
        Assert.True(_editor.Save());
        Assert.Single(_dialogs.SuggestedNames); // No second dialog.
        Assert.EndsWith("select 2 from rdb$database;", File.ReadAllText(path));
    }

    [Fact]
    public void Save_Cancelled_OrFailing_KeepsTheChanges()
    {
        _editor.Text = "select 1";
        Assert.False(_editor.Save());
        Assert.True(_editor.HasChanges);

        _dialogs.FileToSave = Path.Combine(_folder, "missing", "x.sql");
        Assert.False(_editor.Save());
        Assert.True(_editor.HasChanges);
        Assert.StartsWith("Couldn't save x.sql.", _editor.ErrorMessage);
    }

    [Fact]
    public void Load_ReadsTheFile_AndSavingKeepsItsByteOrderMark()
    {
        var path = Path.Combine(_folder, "old.sql");
        File.WriteAllText(path, "select 'é' from rdb$database", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        _editor.Load(path);

        Assert.Equal("select 'é' from rdb$database", _editor.Text);
        Assert.False(_editor.HasChanges);
        Assert.Equal("old.sql (employee.fdb)", _editor.Title);

        _editor.Text = "select 2 from rdb$database";
        _editor.Save();
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(path)[..3]);
    }

    [Theory]
    [InlineData(8, "8 ms")]
    [InlineData(1234, "1.23 s")]
    public void FormatElapsed_MillisecondsThenSeconds(int milliseconds, string expected)
    {
        using var culture = new CultureScope("en-US");
        Assert.Equal(expected, SqlEditorViewModel.FormatElapsed(TimeSpan.FromMilliseconds(milliseconds)));
    }
}
