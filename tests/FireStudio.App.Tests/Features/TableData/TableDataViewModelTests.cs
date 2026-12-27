using System.IO;
using System.Text.RegularExpressions;
using FireStudio.App.Connections;
using FireStudio.App.Features.TableData;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.TableData;

public class TableDataViewModelTests
{
    private readonly FakeSession _session = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly TableDataViewModel _table;

    public TableDataViewModelTests()
    {
        _table = new TableDataViewModel(new ActiveConnection(_session, null), "employee.fdb", "CUSTOMERS", _dialogs);
    }

    // Serves `total` rows of (ID) through the ROWS clause, like Firebird would.
    private void ServeRows(int total) => _session.Query = (sql, maxRows) =>
    {
        var match = Regex.Match(sql, @"rows (\d+) to (\d+)");
        var first = int.Parse(match.Groups[1].Value);
        var last = Math.Min(int.Parse(match.Groups[2].Value), total);
        var rows = Enumerable.Range(first, Math.Max(0, last - first + 1)).Select(i => new object?[] { (long)i }).ToList();
        return new QueryResultData
        {
            Columns = [new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer }],
            Rows = rows.Take(maxRows).ToList(),
            Truncated = rows.Count > maxRows,
        };
    };

    [Fact]
    public async Task CancelledCsvImportDisposesTheTransactionWithoutCommitting()
    {
        var path = Path.GetTempFileName();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        try
        {
            File.WriteAllText(path, "ID\r\n1\r\n2\r\n");
            _session.TransactionPending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var importing = TableDataImport.AppendCsvAsync(_session, _table.Table,
                [new ResultColumn { Name = "ID", Kind = ResultColumnKind.Integer }], path, cts.Token);
            await cts.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => importing);
            var transaction = Assert.Single(_session.Transactions);
            Assert.Single(transaction.ExecutedSql);
            Assert.Equal(1, transaction.DisposeCount);
            Assert.False(transaction.Committed);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Title_NamesTheTableAndDatabase()
    {
        Assert.Equal("CUSTOMERS (employee.fdb)", _table.Title);
    }

    [Fact]
    public async Task Load_ShowsTheFirstPageAndSaysIfThereIsMore()
    {
        ServeRows(450);

        await _table.LoadAsync();

        Assert.Equal(TableDataViewModel.PageSize, _table.Rows.Count);
        Assert.True(_table.HasMoreRows);
        Assert.True(_table.LoadMoreCommand.CanExecute(null));
        Assert.Equal("ID", Assert.Single(_table.Columns).Name);
        Assert.Contains("more", _table.StatusText);
    }

    [Fact]
    public async Task LoadMore_AppendsTheNextPageUntilAllRowsAreLoaded()
    {
        ServeRows(450);
        await _table.LoadAsync();

        await _table.LoadMoreCommand.ExecuteAsync(null);
        await _table.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal(450, _table.Rows.Count);
        Assert.Equal(450L, _table.Rows[^1][0]);
        Assert.False(_table.HasMoreRows);
        Assert.False(_table.LoadMoreCommand.CanExecute(null));
        Assert.Equal("450 rows", _table.StatusText);
    }

    [Fact]
    public async Task SortBy_SortsOnTheServerAndTogglesDirection()
    {
        ServeRows(10);
        await _table.LoadAsync();

        await _table.SortByCommand.ExecuteAsync("NAME");
        Assert.Contains("order by \"NAME\" asc", _session.ExecutedSql[^1]);

        await _table.SortByCommand.ExecuteAsync("NAME");
        Assert.Contains("order by \"NAME\" desc", _session.ExecutedSql[^1]);
        Assert.True(_table.SortDescending);

        await _table.SortByCommand.ExecuteAsync("ID");
        Assert.Contains("order by \"ID\" asc", _session.ExecutedSql[^1]);
    }

    [Fact]
    public async Task ApplyFilter_ReloadsWithTheCondition()
    {
        ServeRows(10);
        await _table.LoadAsync();
        _table.Filter = "ID > 5";

        await _table.ApplyFilterCommand.ExecuteAsync(null);

        Assert.Contains("where (\nID > 5\n)", _session.ExecutedSql[^1]);
        Assert.Equal("ID > 5", _table.AppliedFilter);
    }

    [Fact]
    public async Task BadFilter_ShowsFirebirdsErrorAndKeepsTheRows()
    {
        ServeRows(10);
        await _table.LoadAsync();
        _session.QueryFailure = new CoreException("Column unknown: NOPE", CoreErrorKind.Database);
        _table.Filter = "NOPE = 1";

        await _table.ApplyFilterCommand.ExecuteAsync(null);

        Assert.Equal("Column unknown: NOPE", _table.ErrorMessage);
        Assert.Equal(10, _table.Rows.Count);
        Assert.False(_table.IsLoading);

        _session.QueryFailure = null;
        await _table.RefreshCommand.ExecuteAsync(null);
        Assert.Null(_table.ErrorMessage);
    }

    [Fact]
    public async Task Reloading_KeepsTheSameColumnsObject()
    {
        ServeRows(10);
        await _table.LoadAsync();
        var columns = _table.Columns;

        await _table.RefreshCommand.ExecuteAsync(null);

        Assert.Same(columns, _table.Columns); // So the grid keeps its column widths.
    }

    // Serves a small CUSTOMERS(ID, NAME) table keyed on ID.
    private void ServeCustomers()
    {
        _session.PrimaryKeys["CUSTOMERS"] = ["ID"];
        _session.Query = (_, _) => new QueryResultData
        {
            Columns =
            [
                new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer },
                new ResultColumn { Name = "NAME", TypeName = "VARCHAR(40)", Kind = ResultColumnKind.Text, IsNullable = true },
            ],
            Rows = [[1L, "Ann"], [2L, "Bo"], [3L, "Cy"]],
            Truncated = false,
        };
    }

    [Fact]
    public async Task TableWithoutPrimaryKey_IsReadOnly()
    {
        ServeRows(3);

        await _table.LoadAsync();

        Assert.False(_table.IsEditable);
        Assert.False(_table.AddNewRowCommand.CanExecute(null));
    }

    [Fact]
    public async Task TableWithPrimaryKey_IsEditable()
    {
        ServeCustomers();

        await _table.LoadAsync();

        Assert.True(_table.IsEditable);
        Assert.True(_table.IsColumnEditable(1));
        Assert.Equal(["ID"], _table.PrimaryKey);
    }

    [Fact]
    public async Task Load_ReadsTheForeignKeyColumnsOnce()
    {
        ServeCustomers();
        _session.ForeignKeys["CUSTOMERS"] = ["COUNTRY"];

        await _table.LoadAsync();
        _session.ForeignKeys["CUSTOMERS"] = [];
        await _table.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(["COUNTRY"], _table.ForeignKeyColumns);
    }

    [Fact]
    public async Task EditingACell_StagesAChange_AndBlocksReloading()
    {
        ServeCustomers();
        await _table.LoadAsync();

        _table.Rows[1][1] = "Bob";

        Assert.Equal(1, _table.PendingChanges);
        Assert.True(_table.CommitCommand.CanExecute(null));
        Assert.False(_table.RefreshCommand.CanExecute(null));
        Assert.False(_table.SortByCommand.CanExecute("NAME"));
        Assert.Contains("1 unsaved", _table.StatusText);
    }

    [Fact]
    public async Task Commit_SendsDeletesUpdatesThenInserts_InOneTransaction_ThenReloads()
    {
        ServeCustomers();
        await _table.LoadAsync();
        _table.Rows[1][1] = "Bob";
        _table.DeleteRowsCommand.Execute(new List<TableRow> { _table.Rows[2] });
        _table.AddRow()[1] = "Di";
        var loadsBefore = _session.ExecutedSql.Count;

        await _table.CommitCommand.ExecuteAsync(null);

        var transaction = Assert.IsType<FakeTransaction>(_session.LastTransaction);
        Assert.Equal(
        [
            "delete from \"CUSTOMERS\" where \"ID\" = ?",
            "update \"CUSTOMERS\" set \"NAME\" = ? where \"ID\" = ?",
            "insert into \"CUSTOMERS\" (\"NAME\") values (?)",
        ], transaction.ExecutedSql);
        Assert.Equal(["3"], transaction.ExecutedParameters[0]);
        Assert.Equal(["Bob", "2"], transaction.ExecutedParameters[1]);
        Assert.True(transaction.Committed);
        Assert.Equal(1, transaction.DisposeCount);

        Assert.Equal(loadsBefore + 1, _session.ExecutedSql.Count); // Reloaded.
        Assert.Equal(0, _table.PendingChanges);
        Assert.Equal(3, _table.Rows.Count);
    }

    [Fact]
    public async Task FailedCommit_ShowsTheError_RollsBack_AndKeepsTheStagedEdits()
    {
        ServeCustomers();
        await _table.LoadAsync();
        _table.Rows[0][1] = "Anna";
        _table.AddRow();
        // Fails inside the transaction, as a NOT NULL violation would.
        _session.TransactionFailure = new CoreException("validation error for column NAME", CoreErrorKind.Database);

        await _table.CommitCommand.ExecuteAsync(null);

        var transaction = Assert.IsType<FakeTransaction>(_session.LastTransaction);
        Assert.False(transaction.Committed);
        Assert.Equal(1, transaction.DisposeCount); // Disposing uncommitted rolls back.
        Assert.Equal("validation error for column NAME", _table.ErrorMessage);
        Assert.Equal(2, _table.PendingChanges);
        Assert.Equal("Anna", _table.Rows[0][1]);
        Assert.False(_table.IsLoading);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task Commit_WhenUpdateDoesNotAffectOneRow_RollsBackAndKeepsStagedEdits(long rowsAffected)
    {
        ServeCustomers();
        await _table.LoadAsync();
        _table.Rows[0][1] = "Anna";
        _session.TransactionQuery = (_, _) => new QueryResultData
        {
            Columns = [],
            Rows = [],
            Truncated = false,
            StatementType = ResultStatementType.Update,
            RowsAffected = rowsAffected,
        };

        await _table.CommitCommand.ExecuteAsync(null);

        var transaction = Assert.IsType<FakeTransaction>(_session.LastTransaction);
        Assert.False(transaction.Committed);
        Assert.Equal(1, transaction.DisposeCount);
        Assert.Equal(FireStudio.App.Resources.Strings.TableData_RowChangedElsewhere, _table.ErrorMessage);
        Assert.Equal(1, _table.PendingChanges);
        Assert.Equal("Anna", _table.Rows[0][1]);
        Assert.False(_table.IsLoading);
    }

    [Fact]
    public async Task Commit_WhenDeleteAffectsZeroRows_RollsBackAndKeepsStagedEdits()
    {
        ServeCustomers();
        await _table.LoadAsync();
        _table.DeleteRowsCommand.Execute(new List<TableRow> { _table.Rows[0] });
        _session.TransactionQuery = (_, _) => new QueryResultData
        {
            Columns = [],
            Rows = [],
            Truncated = false,
            StatementType = ResultStatementType.Delete,
            RowsAffected = 0,
        };

        await _table.CommitCommand.ExecuteAsync(null);

        var transaction = Assert.IsType<FakeTransaction>(_session.LastTransaction);
        Assert.False(transaction.Committed);
        Assert.Equal(1, transaction.DisposeCount);
        Assert.Equal(FireStudio.App.Resources.Strings.TableData_RowChangedElsewhere, _table.ErrorMessage);
        Assert.Equal(1, _table.PendingChanges);
        Assert.True(_table.Rows[0].IsDeleted);
        Assert.False(_table.IsLoading);
    }

    [Fact]
    public async Task Rollback_DiscardsEditsDeletesAndNewRows()
    {
        ServeCustomers();
        await _table.LoadAsync();
        _table.Rows[0][1] = "Annie";
        _table.DeleteRowsCommand.Execute(new List<TableRow> { _table.Rows[1] });
        _table.AddRow();

        _table.RollbackCommand.Execute(null);

        Assert.Equal(3, _table.Rows.Count);
        Assert.Equal("Ann", _table.Rows[0][1]);
        Assert.False(_table.Rows[1].IsDeleted);
        Assert.Equal(0, _table.PendingChanges);
        Assert.True(_table.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public async Task DeletingANewRow_JustRemovesIt()
    {
        ServeCustomers();
        await _table.LoadAsync();
        var added = _table.AddRow();

        _table.DeleteRowsCommand.Execute(new List<TableRow> { added });

        Assert.DoesNotContain(added, _table.Rows);
        Assert.Equal(0, _table.PendingChanges);
    }

    [Fact]
    public async Task EditValue_StagesWhatTheEditorReturns()
    {
        ServeCustomers();
        await _table.LoadAsync();
        _dialogs.BlobEditor = editor =>
        {
            Assert.True(editor.IsEditable);
            editor.Text = "Annabel";
            return true;
        };

        _table.EditValue(_table.Rows[0], 1);

        Assert.Equal("Annabel", _table.Rows[0][1]);
        Assert.Equal(1, _table.PendingChanges);
    }

    [Fact]
    public async Task EditValue_Cancelled_ChangesNothing()
    {
        ServeCustomers();
        await _table.LoadAsync();
        _dialogs.BlobEditor = editor =>
        {
            editor.Text = "Annabel";
            return false;
        };

        _table.EditValue(_table.Rows[0], 1);

        Assert.Equal("Ann", _table.Rows[0][1]);
        Assert.Equal(0, _table.PendingChanges);
    }

    [Fact]
    public async Task EditValue_OnAReadOnlyTable_OnlyViews()
    {
        ServeRows(1);
        await _table.LoadAsync();

        _table.EditValue(_table.Rows[0], 0);

        Assert.True(Assert.Single(_dialogs.BlobEditorsShown).IsReadOnly);
    }

    [Fact]
    public async Task DeletingTwice_KeepsTheRow()
    {
        ServeCustomers();
        await _table.LoadAsync();
        var rows = new List<TableRow> { _table.Rows[0] };

        _table.DeleteRowsCommand.Execute(rows);
        _table.DeleteRowsCommand.Execute(rows);

        Assert.False(_table.Rows[0].IsDeleted);
        Assert.Equal(0, _table.PendingChanges);
    }

    [Fact]
    public async Task SetNull_ClearsEditableCells_AndIgnoresReadOnlyOrDeletedRows()
    {
        ServeCustomers();
        await _table.LoadAsync();

        Assert.True(_table.CanSetNull(_table.Rows[0], 1));
        _table.SetNull(_table.Rows[0], 1);
        Assert.Null(_table.Rows[0][1]);
        Assert.Equal(1, _table.PendingChanges);

        _table.Rows[0].ToggleDeleted();
        Assert.False(_table.CanSetNull(_table.Rows[0], 0));
        _table.SetNull(_table.Rows[0], 0);
        Assert.Equal(1L, _table.Rows[0][0]);

        // Read-only table (no primary key).
        ServeRows(1);
        _session.PrimaryKeys.Clear();
        var readOnlyTable = new TableDataViewModel(new ActiveConnection(_session, null), "employee.fdb", "CUSTOMERS", _dialogs);
        await readOnlyTable.LoadAsync();
        Assert.False(readOnlyTable.CanSetNull(readOnlyTable.Rows[0], 0));
        readOnlyTable.SetNull(readOnlyTable.Rows[0], 0);
        Assert.Equal(1L, readOnlyTable.Rows[0][0]);
    }

    [Fact]
    public async Task Commit_OnProduction_AsksAndRespectsChoice()
    {
        ServeCustomers();
        var prodTable = new TableDataViewModel(new ActiveConnection(_session, null, isProduction: true), "prod.fdb", "CUSTOMERS", _dialogs);
        await prodTable.LoadAsync();
        prodTable.Rows[0][1] = "Anna";

        _dialogs.ConfirmAnswer = false;
        await prodTable.CommitCommand.ExecuteAsync(null);
        Assert.Single(_dialogs.ConfirmMessages);
        Assert.Empty(_session.Transactions);
        Assert.Equal(1, prodTable.PendingChanges);

        _dialogs.ConfirmAnswer = true;
        await prodTable.CommitCommand.ExecuteAsync(null);
        Assert.Equal(2, _dialogs.ConfirmMessages.Count);
        Assert.Single(_session.Transactions);
        Assert.True(_session.LastTransaction!.Committed);
    }

    [Fact]
    public async Task Commit_OnNonProduction_DoesNotPrompt()
    {
        ServeCustomers();
        await _table.LoadAsync();
        _table.Rows[0][1] = "Anna";

        await _table.CommitCommand.ExecuteAsync(null);

        Assert.Empty(_dialogs.ConfirmMessages);
        Assert.True(_session.LastTransaction!.Committed);
    }

    [Fact]
    public async Task EditingCellBackToOriginalString_ClearsDirtyAndPendingChanges()
    {
        ServeCustomers();
        await _table.LoadAsync();
        var original = _table.Rows[0][1];

        _table.Rows[0][1] = "Changed";
        Assert.True(_table.Rows[0].IsDirty);
        Assert.Equal(1, _table.PendingChanges);

        _table.Rows[0][1] = original;
        Assert.False(_table.Rows[0].IsDirty);
        Assert.False(_table.Rows[0].IsColumnDirty(1));
        Assert.Equal(0, _table.PendingChanges);
    }

    [Fact]
    public void EditingCellBackToOriginalBytes_ClearsDirtyAndPendingChanges()
    {
        var row = new TableRow([1L, new byte[] { 1, 2, 3 }], isNew: false);

        row[1] = new byte[] { 1, 2, 4 };
        Assert.True(row.IsDirty);
        Assert.True(row.IsColumnDirty(1));

        row[1] = new byte[] { 1, 2, 3 };
        Assert.False(row.IsDirty);
        Assert.False(row.IsColumnDirty(1));
    }
}
