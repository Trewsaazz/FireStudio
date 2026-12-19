using System.IO;
using System.Text;
using FireStudio.App.Connections;
using FireStudio.App.Features.History;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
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
        _editor.WarnUnsafeDml = false;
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

    [Fact]
    public async Task ExportCsv_UsesTheShownRowsAndDoesNotAdvanceTheCursor()
    {
        _editorSession.Query = (_, _) => Rows(3, truncated: true);
        _editorSession.MoreRows = _ => [[11L]];
        await RunAsync("select id from t");
        _editor.FilterText = "1";
        var path = Path.Combine(_folder, "result.csv");
        _dialogs.FileToSave = path;

        await _editor.ExportCsvCommand.ExecuteAsync(null);

        Assert.Null(_editor.ErrorMessage);
        Assert.True(_editor.HasMoreRows);
        Assert.Equal("ID\r\n1\r\n", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    private async Task RunAsync(string text, int caret = 0, int selectionStart = 0, int selectionLength = 0)
    {
        _editor.Text = text;
        _editor.CaretOffset = caret;
        _editor.SelectionStart = selectionStart;
        _editor.SelectionLength = selectionLength;
        await _editor.RunCommand.ExecuteAsync(null);
    }

    [Fact]
    public void Format_WithoutSelection_FormatsEverything_KeepingTheCaretByTheSameCode()
    {
        _editor.Text = "select a from t";
        _editor.CaretOffset = "select a from".Length; // Before " t".
        int? moved = null;
        _editor.CaretMoveRequested += (_, offset) => moved = offset;

        _editor.FormatCommand.Execute(null);

        Assert.Equal("SELECT a\nFROM t", _editor.Text);
        Assert.Equal("SELECT a\nFROM".Length, _editor.CaretOffset);
        Assert.Equal(_editor.CaretOffset, moved);
    }

    [Fact]
    public void Format_WithASelection_FormatsOnlyIt_InTheKeywordCaseOfPreferences()
    {
        _editor.KeywordCase = FireStudio.App.Features.Preferences.KeywordCase.Lower;
        _editor.Text = "SELECT 1 FROM A;\nSELECT 2 FROM B;";
        _editor.SelectionStart = "SELECT 1 FROM A;\n".Length;
        _editor.SelectionLength = "SELECT 2 FROM B;".Length;

        _editor.FormatCommand.Execute(null);

        Assert.Equal("SELECT 1 FROM A;\nselect 2\nfrom B;", _editor.Text);
    }

    [Theory]
    [InlineData(1, 1.1)]
    [InlineData(25, 3.0)]
    public void ZoomIn_GrowsTheFontInSteps_UpToTheMaximum(int times, double expected)
    {
        for (var i = 0; i < times; i++)
            _editor.ZoomInCommand.Execute(null);

        Assert.Equal(expected, _editor.Zoom);
        Assert.Equal(Math.Round(13 * expected, 1), _editor.EditorFontSize);
    }

    [Fact]
    public void ZoomOut_StopsAtTheMinimum_ResetGoesBack_AndTheChipShowsOnlyWhileZoomed()
    {
        Assert.Null(_editor.ZoomText);
        for (var i = 0; i < 10; i++)
            _editor.ZoomOutCommand.Execute(null);
        Assert.Equal(SqlEditorViewModel.MinZoom, _editor.Zoom);
        Assert.NotNull(_editor.ZoomText);

        _editor.ResetZoomCommand.Execute(null);

        Assert.Equal(1.0, _editor.Zoom);
        Assert.Null(_editor.ZoomText);
        _editor.Zoom = double.NaN;
        Assert.Equal(1.0, _editor.Zoom);
    }

    [Fact]
    public void NewEditor_IsNumberedOnItsDatabase_AndMarksChangesInItsTitle()
    {
        Assert.Equal("SQL 1 (employee.fdb)", _editor.Title);
        Assert.False(_editor.HasChanges);
        Assert.Equal("sql:1", _editor.ContentId);

        _editor.Text = "select 1 from rdb$database";

        Assert.True(_editor.HasChanges);
        Assert.True(_editor.HasUnsavedChanges);
        Assert.Equal("SQL 1 (employee.fdb)", _editor.Title);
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

    // ---- Loading more rows ----

    // A query whose first batch is rows 1 to first, with rows first+1 to total left to fetch.
    private void BigQuery(int first, int total)
    {
        _editorSession.Query = (_, _) => Rows(first, truncated: total > first);
        _editorSession.MoreRows = _ => Enumerable.Range(first + 1, total - first).Select(i => new object?[] { (long)i }).ToList();
    }

    private static long Id(object?[] row) => (long)row[0]!;

    // Closing a query waits its turn on the editor connection, off the caller's thread.
    private Task CursorsClosed() => _connections.Connections[0].Editor.WhenReleased;

    [Fact]
    public async Task Run_TruncatedResult_KeepsItsQueryOpen_AndLoadMoreAddsTheNextRows()
    {
        using var culture = new CultureScope("en-US");
        BigQuery(1000, 2500);
        await RunAsync("select id from t");
        Assert.True(_editor.HasMoreRows);

        await _editor.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal(2000, _editor.ResultRows.Count);
        Assert.Equal(1001L, Id(_editor.ResultRows[1000]));
        Assert.Equal([SqlEditorViewModel.MaxRows], _editorSession.Cursors[0].FetchCounts);
        Assert.True(_editor.HasMoreRows);
        Assert.StartsWith("2,000 rows loaded, more available · ", _editor.Summary);

        await _editor.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal(2500, _editor.ResultRows.Count);
        Assert.False(_editor.HasMoreRows);
        Assert.False(_editor.LoadMoreCommand.CanExecute(null));
        Assert.StartsWith("2,500 rows · ", _editor.Summary);
        await CursorsClosed();
        Assert.Equal(1, _editorSession.Cursors[0].DisposeCount);
    }

    [Fact]
    public async Task Run_ResultThatFits_HasNoMoreRows()
    {
        BigQuery(10, 10);

        await RunAsync("select id from t");

        Assert.False(_editor.HasMoreRows);
        Assert.False(_editor.LoadMoreCommand.CanExecute(null));
        Assert.False(_editor.LoadAllCommand.CanExecute(null));
    }

    [Fact]
    public async Task LoadAll_ReadsToTheEndInBatches()
    {
        BigQuery(1000, 25_000);
        await RunAsync("select id from t");

        await _editor.LoadAllCommand.ExecuteAsync(null);

        Assert.Equal(25_000, _editor.ResultRows.Count);
        Assert.Equal(25_000L, Id(_editor.ResultRows[^1]));
        Assert.All(_editorSession.Cursors[0].FetchCounts, count => Assert.Equal(SqlEditorViewModel.LoadAllBatch, count));
        Assert.False(_editor.HasMoreRows);
    }

    [Fact]
    public async Task Stop_WhileLoading_KeepsTheRowsLoaded_AndMoreCanStillBeLoaded()
    {
        using var culture = new CultureScope("en-US");
        BigQuery(1000, 5000);
        await RunAsync("select id from t");
        _editorSession.Cursors[0].FetchPending = new TaskCompletionSource();

        var loading = _editor.LoadAllCommand.ExecuteAsync(null);
        Assert.True(_editor.IsRunning);
        Assert.True(_editor.StopCommand.CanExecute(null));
        _editor.StopCommand.Execute(null);
        await loading;

        Assert.False(_editor.IsRunning);
        Assert.Equal(1000, _editor.ResultRows.Count);
        Assert.True(_editor.HasMoreRows);
        Assert.StartsWith("Stopped at 1,000 rows · ", _editor.Summary);
        Assert.Null(_editor.ErrorMessage);

        _editorSession.Cursors[0].FetchPending = null;
        await _editor.LoadMoreCommand.ExecuteAsync(null);
        Assert.Equal(1001L, Id(_editor.ResultRows[1000]));
    }

    [Fact]
    public async Task LoadMore_Fails_ShowsTheError_AndKeepsTheRows()
    {
        BigQuery(1000, 5000);
        await RunAsync("select id from t");
        _editorSession.Cursors[0].FetchFailure = new CoreException("connection lost", CoreErrorKind.Connection);

        await _editor.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal("connection lost", _editor.ErrorMessage);
        Assert.Equal(1000, _editor.ResultRows.Count);
        Assert.False(_editor.HasMoreRows);
    }

    [Fact]
    public async Task Run_Again_ClosesTheOpenQuery()
    {
        BigQuery(1000, 5000);
        await RunAsync("select id from t");

        await RunAsync("select id from t");
        await CursorsClosed();

        Assert.Equal(1, _editorSession.Cursors[0].DisposeCount);
        Assert.Equal(0, _editorSession.Cursors[1].DisposeCount);
        Assert.True(_editor.HasMoreRows);
    }

    [Fact]
    public async Task Run_Script_KeepsOnlyTheShownResultsQueryOpen()
    {
        BigQuery(1000, 5000);
        const string text = "select id from a; select id from b";

        await RunAsync(text, selectionStart: 0, selectionLength: text.Length);
        await CursorsClosed();

        Assert.Equal(1, _editorSession.Cursors[0].DisposeCount);
        Assert.Equal(0, _editorSession.Cursors[1].DisposeCount);
    }

    [Fact]
    public async Task Run_Script_ClosesAResultsQueryBeforeTheNextStatementRuns()
    {
        // An open query keeps the tables it reads in use: a later DROP or ALTER in the script would fail.
        BigQuery(1000, 5000);
        var closedBeforeDrop = -1;
        var select = _editorSession.Query;
        _editorSession.Query = (sql, max) =>
        {
            if (sql.StartsWith("drop", StringComparison.Ordinal))
            {
                closedBeforeDrop = _editorSession.Cursors[0].DisposeCount;
                return Affected(0);
            }
            return select!(sql, max);
        };
        const string text = "select id from t; drop table t";

        await RunAsync(text, selectionStart: 0, selectionLength: text.Length);

        Assert.Equal(1, closedBeforeDrop);
        Assert.Equal(1000, _editor.ResultRows.Count);
        Assert.False(_editor.HasMoreRows);
    }

    [Theory]
    [InlineData("select id from t with lock")]
    [InlineData("select id from t\n  WITH /* rows */ LOCK skip locked")]
    public async Task Run_WithLock_DoesNotKeepItsQueryOpen(string sql)
    {
        // Its row locks would stay held for as long as the result is open.
        BigQuery(1000, 5000);

        await RunAsync(sql);
        await CursorsClosed();

        Assert.Equal(1, _editorSession.Cursors[0].DisposeCount);
        Assert.False(_editor.HasMoreRows);
        Assert.Equal(1000, _editor.ResultRows.Count);
    }

    [Fact]
    public async Task Close_ClosesTheOpenQuery()
    {
        BigQuery(1000, 5000);
        await RunAsync("select id from t");

        _editor.Dispose();
        await CursorsClosed();

        Assert.Equal(1, _editorSession.Cursors[0].DisposeCount);
    }

    [Fact]
    public async Task Disconnect_ClosesTheOpenQuery()
    {
        BigQuery(1000, 5000);
        await RunAsync("select id from t");

        _connections.Disconnect(_connections.Connections[0]);

        Assert.False(_editor.HasMoreRows);
        Assert.False(_editor.LoadMoreCommand.CanExecute(null));
    }

    // ---- Sorting and filtering the loaded rows ----

    private static QueryResultData Names(params string?[] names) => new()
    {
        Columns =
        [
            new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer },
            new ResultColumn { Name = "NAME", TypeName = "VARCHAR(20)", Kind = ResultColumnKind.Text },
        ],
        Rows = names.Select((name, i) => new object[] { (long)(i + 1), name! }).ToList(),
        Truncated = false,
    };

    [Fact]
    public async Task SortBy_CyclesAscendingDescendingOff()
    {
        _editorSession.Query = (_, _) => Names("cherry", "apple", "Banana");
        await RunAsync("select id, name from t");

        _editor.SortBy(1);
        Assert.Equal([2L, 3L, 1L], _editor.ResultRows.Select(Id));
        Assert.Equal(1, _editor.SortColumn);
        Assert.Equal(System.ComponentModel.ListSortDirection.Ascending, _editor.SortDirection);

        _editor.SortBy(1);
        Assert.Equal([1L, 3L, 2L], _editor.ResultRows.Select(Id));

        _editor.SortBy(1);
        Assert.Equal([1L, 2L, 3L], _editor.ResultRows.Select(Id));
        Assert.Null(_editor.SortColumn);
    }

    [Fact]
    public async Task Filter_ShowsRowsWithAMatchingCell_IgnoringCase()
    {
        using var culture = new CultureScope("en-US");
        _editorSession.Query = (_, _) => Names("Anna", "Bob", "hannah", null);
        await RunAsync("select id, name from t");

        _editor.FilterText = "ANN";

        Assert.Equal([1L, 3L], _editor.ResultRows.Select(Id));
        Assert.Equal("2 of 4 rows", _editor.FilterStatus);

        _editor.FilterText = "";
        Assert.Equal(4, _editor.ResultRows.Count);
        Assert.Null(_editor.FilterStatus);
    }

    [Fact]
    public async Task Filter_WhileMoreRowsRemain_SaysItCoversLoadedRows()
    {
        using var culture = new CultureScope("en-US");
        BigQuery(1000, 5000);
        await RunAsync("select id from t");

        _editor.FilterText = "99";

        Assert.Equal("19 of 1,000 loaded rows", _editor.FilterStatus);
    }

    [Fact]
    public async Task LoadMore_KeepsTheSortAndFilter()
    {
        BigQuery(1000, 2000);
        await RunAsync("select id from t");
        _editor.FilterText = "5";
        _editor.SortBy(0);
        _editor.SortBy(0); // Descending.

        await _editor.LoadMoreCommand.ExecuteAsync(null);

        var ids = _editor.ResultRows.Select(Id).ToList();
        Assert.Equal(ids.OrderDescending(), ids);
        Assert.All(ids, id => Assert.Contains("5", id.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
        Assert.Contains(1995L, ids);
    }

    [Fact]
    public async Task Run_Again_KeepsTheFilterButClearsTheSort()
    {
        _editorSession.Query = (_, _) => Names("Anna", "Bob");
        await RunAsync("select id, name from t");
        _editor.FilterText = "bob";
        _editor.SortBy(1);

        await RunAsync("select id, name from t");

        Assert.Null(_editor.SortColumn);
        Assert.Equal([2L], _editor.ResultRows.Select(Id));
    }

    // ---- Copying ----

    [Fact]
    public async Task CopyText_WritesTheGivenRowsAndColumns()
    {
        _editorSession.Query = (_, _) => Names("Anna", "Bob");
        await RunAsync("select id, name from t");

        Assert.Equal("NAME\r\nBob\r\n", _editor.CopyText(ResultCopyFormat.Tsv, [_editor.ResultRows[1]], [1]));
        Assert.Equal("ID,NAME\r\n1,Anna\r\n2,Bob\r\n", _editor.CopyText(ResultCopyFormat.Csv, _editor.ResultRows, [0, 1]));
        Assert.StartsWith("insert into \"TABLE_NAME\" (\"ID\", \"NAME\") values (1, 'Anna');", _editor.CopyText(ResultCopyFormat.Inserts, _editor.ResultRows, [0, 1]), StringComparison.Ordinal);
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
    [InlineData("select 1", "No EOL")]
    [InlineData("select 1\r\nselect 2\r\n", "CRLF")]
    [InlineData("select 1\nselect 2", "LF")]
    [InlineData("select 1\rselect 2", "CR")]
    [InlineData("select 1\r\nselect 2\n", "Mixed EOL")]
    public void FormatStatusReportsActualLineEndings(string text, string expected)
    {
        _editor.Text = text;
        Assert.Equal($"UTF-8 · {expected}", _editor.StatusFileFormatText);
    }

    [Fact]
    public void Load_InvalidBytesForTheDetectedEncoding_IsAnIoError_NotAnUncaughtDecoderError()
    {
        var path = Path.Combine(_folder, "bad.sql");
        File.WriteAllBytes(path, [.. "set names utf8;\nselect '"u8.ToArray(), 0xE9, .. "';"u8.ToArray()]);

        var error = Assert.Throws<IOException>(() => _editor.Load(path));

        Assert.Contains("utf-8", error.Message);
        Assert.Equal(string.Empty, _editor.Text);
    }

    [Fact]
    public void Save_KeepsUtf16AndItsByteOrderMark()
    {
        var path = Path.Combine(_folder, "wide.sql");
        File.WriteAllText(path, "select 1 from rdb$database;", Encoding.Unicode);
        _editor.Load(path);
        Assert.Equal("UTF-16 BOM · No EOL", _editor.StatusFileFormatText);

        _editor.Text = "select 'é' from rdb$database;";
        Assert.True(_editor.Save());

        Assert.Equal([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("select 'é' from rdb$database;")], File.ReadAllBytes(path));
    }

    private string WriteWindows1252(string name)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, [.. "set names win1252;\nselect 'caf"u8.ToArray(), 0xE9, .. "';"u8.ToArray()]);
        return path;
    }

    [Fact]
    public void Save_KeepsAnsiEncoding_WithoutAByteOrderMark()
    {
        var path = WriteWindows1252("ansi.sql");
        _editor.Load(path);
        Assert.Contains("café", _editor.Text);

        _editor.Text += "\nselect 'ü';";
        Assert.True(_editor.Save());

        var bytes = File.ReadAllBytes(path);
        Assert.Equal((byte)'s', bytes[0]); // No byte order mark.
        Assert.Contains((byte)0xE9, bytes); // é and ü are single Windows-1252 bytes, not UTF-8 pairs.
        Assert.Contains((byte)0xFC, bytes);
        Assert.DoesNotContain((byte)0xC3, bytes);
    }

    [Fact]
    public void Save_TextTheEncodingCannotHold_AsksAndSavesUtf8WhenAccepted()
    {
        var path = WriteWindows1252("ansi.sql");
        _editor.Load(path);
        Assert.Equal("WINDOWS-1252 · LF", _editor.StatusFileFormatText);
        _editor.Text += "\nselect '日本';";
        _dialogs.ConfirmAnswer = true;

        Assert.True(_editor.Save());

        Assert.Equal([Strings.Script_SaveAsUtf8], _dialogs.ConfirmMessages);
        Assert.Equal("UTF-8 · LF", _editor.StatusFileFormatText);
        Assert.Equal((byte)'s', File.ReadAllBytes(path)[0]); // UTF-8 without a byte order mark.
        Assert.Equal(_editor.Text, File.ReadAllText(path, new UTF8Encoding(false, true)));
    }

    [Fact]
    public void Save_TextTheEncodingCannotHold_Declined_LeavesFileAndEditorUntouched()
    {
        var path = WriteWindows1252("ansi.sql");
        _editor.Load(path);
        var original = File.ReadAllBytes(path);
        _editor.Text += "\nselect '日本';";
        _dialogs.ConfirmAnswer = false;

        Assert.False(_editor.Save());

        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.True(_editor.HasChanges);
        Assert.Equal([path], Directory.GetFiles(_folder)); // No temporary file left behind.
    }

    [Theory]
    [InlineData(8, "8 ms")]
    [InlineData(1234, "1.23 s")]
    public void FormatElapsed_MillisecondsThenSeconds(int milliseconds, string expected)
    {
        using var culture = new CultureScope("en-US");
        Assert.Equal(expected, SqlEditorViewModel.FormatElapsed(TimeSpan.FromMilliseconds(milliseconds)));
    }

    // ---- History ----

    private List<QueryHistoryEntry> Recorded()
    {
        List<QueryHistoryEntry> entries = [];
        _editor.StatementRan += (_, entry) => entries.Add(entry);
        return entries;
    }

    [Fact]
    public async Task EachStatementRun_IsRecordedWithItsOutcome()
    {
        var recorded = Recorded();
        _editorSession.Query = (sql, _) => sql.StartsWith("update", StringComparison.Ordinal) ? Affected(3)
            : sql.StartsWith("create", StringComparison.Ordinal) ? new QueryResultData { Columns = [], Rows = [] }
            : Rows(2);

        const string script = "select * from a;\nupdate b set x = 1;\ncreate table c (i int)";
        await RunAsync(script, selectionStart: 0, selectionLength: script.Length);

        Assert.Equal(["select * from a", "update b set x = 1", "create table c (i int)"], recorded.Select(entry => entry.Sql));
        Assert.Equal([QueryOutcome.Rows, QueryOutcome.Affected, QueryOutcome.Executed], recorded.Select(entry => entry.Outcome));
        Assert.Equal([2L, 3L, null], recorded.Select(entry => entry.Count));
        Assert.All(recorded, entry => Assert.Equal(_editor.Target, entry.Target));
        Assert.All(recorded, entry => Assert.Equal("employee.fdb", entry.DatabaseName));
    }

    [Fact]
    public async Task AFailedStatement_IsRecordedWithFirebirdsMessage()
    {
        var recorded = Recorded();
        _editorSession.QueryFailure = new CoreException("Table unknown T", CoreErrorKind.Database);

        await RunAsync("select * from t");

        var entry = Assert.Single(recorded);
        Assert.Equal(QueryOutcome.Failed, entry.Outcome);
        Assert.Equal("Table unknown T", entry.Error);
    }

    [Fact]
    public async Task AStoppedStatement_IsRecordedAsCancelled()
    {
        var recorded = Recorded();
        _editorSession.Pending = new TaskCompletionSource<QueryResultData>();

        var run = RunAsync("select * from big");
        _editor.StopCommand.Execute(null);
        await run;

        Assert.Equal(QueryOutcome.Cancelled, Assert.Single(recorded).Outcome);
    }

    [Fact]
    public async Task ATypedCommit_IsRecorded()
    {
        var recorded = Recorded();
        _editor.AutoCommit = false;
        await RunAsync("insert into t values (1)");

        await RunAsync("commit");

        Assert.Equal(["insert into t values (1)", "commit"], recorded.Select(entry => entry.Sql));
        Assert.Equal(QueryOutcome.Executed, recorded[1].Outcome);
    }
}
