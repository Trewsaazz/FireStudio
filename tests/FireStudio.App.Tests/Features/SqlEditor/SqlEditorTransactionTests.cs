using FireStudio.App.Connections;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SqlEditor;

// Auto-commit, explicit transactions and the production confirmation in a SQL editor tab.
public sealed class SqlEditorTransactionTests : IDisposable
{
    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeSession _session = new();
    private readonly FakeSession _editorSession = new();
    private readonly ActiveConnection _connection;
    private readonly SqlEditorViewModel _editor;

    public SqlEditorTransactionTests()
    {
        _session.Another = _editorSession;
        _connection = _connections.Add(_session);
        _editor = new SqlEditorViewModel(_connections, _connection, "employee.fdb", 1, _dialogs);
        _editor.WarnUnsafeDml = false;
    }

    public void Dispose() => _editor.Dispose();

    private FakeTransaction Transaction => _editorSession.LastTransaction!;

    private static QueryResultData Rows(int count, bool truncated = false) => new()
    {
        Columns = [new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer }],
        Rows = Enumerable.Range(1, count).Select(i => new object[] { (long)i }).ToList(),
        Truncated = truncated,
    };

    private async Task RunAsync(string text, bool all = false)
    {
        _editor.Text = text;
        _editor.CaretOffset = 0;
        _editor.SelectionStart = 0;
        _editor.SelectionLength = all ? text.Length : 0;
        await _editor.RunCommand.ExecuteAsync(null);
    }

    private async Task StartTransactionAsync(TransactionIsolation isolation = TransactionIsolation.ReadCommitted)
    {
        _editor.AutoCommit = false;
        _editor.Isolation = isolation;
        await RunAsync("insert into t values (1)");
    }

    [Fact]
    public async Task AutoCommit_IsOnByDefault_AndRunsWithoutATransaction()
    {
        Assert.True(_editor.AutoCommit);

        await RunAsync("insert into t values (1)");

        Assert.Empty(_editorSession.Transactions);
        Assert.Equal(["insert into t values (1)"], _editorSession.ExecutedSql);
        Assert.False(_editor.IsInTransaction);
        Assert.Null(_editor.TransactionStatus);
    }

    [Fact]
    public async Task AutoCommitOff_TheFirstRunStartsATransactionWithTheChosenIsolation()
    {
        await StartTransactionAsync(TransactionIsolation.Snapshot);

        Assert.Equal(TransactionIsolation.Snapshot, Assert.Single(_editorSession.Transactions).Isolation);
        Assert.Equal(["insert into t values (1)"], Transaction.ExecutedSql);
        Assert.Empty(_editorSession.ExecutedSql);
        Assert.True(_editor.IsInTransaction);
        Assert.Equal("Transaction open · 1 statement", _editor.TransactionStatus);
    }

    [Fact]
    public async Task AutoCommitOff_LaterRunsUseTheSameTransaction()
    {
        await StartTransactionAsync();

        await RunAsync("update t set i = 2");

        Assert.Single(_editorSession.Transactions);
        Assert.Equal(2, Transaction.ExecutedSql.Count);
        Assert.Equal("Transaction open · 2 statements", _editor.TransactionStatus);
    }

    [Fact]
    public async Task AFailedStatement_LeavesTheTransactionOpen_AndIsNotCounted()
    {
        await StartTransactionAsync();
        Transaction.QueryFailure = new CoreException("violation of PRIMARY or UNIQUE KEY constraint", CoreErrorKind.Database);

        await RunAsync("insert into t values (1)");

        Assert.Equal("violation of PRIMARY or UNIQUE KEY constraint", _editor.ErrorMessage);
        Assert.True(_editor.IsInTransaction);
        Assert.Equal("Transaction open · 1 statement", _editor.TransactionStatus);
    }

    [Fact]
    public async Task Stop_LeavesTheTransactionOpen()
    {
        await StartTransactionAsync();
        Transaction.Pending = new TaskCompletionSource<QueryResultData>();

        _editor.Text = "update t set i = 3";
        var running = _editor.RunCommand.ExecuteAsync(null);
        _editor.StopCommand.Execute(null);
        await running;

        Assert.Equal(1, Transaction.CancelledCount);
        Assert.True(_editor.IsInTransaction);
        Assert.StartsWith("Cancelled", _editor.Summary);
    }

    [Fact]
    public async Task Commit_CommitsAndEndsTheTransaction()
    {
        await StartTransactionAsync();
        Assert.True(_editor.CommitCommand.CanExecute(null));

        await _editor.CommitCommand.ExecuteAsync(null);

        Assert.True(Transaction.Committed);
        Assert.False(_editor.IsInTransaction);
        Assert.Null(_editor.TransactionStatus);
        Assert.StartsWith("Committed · ", _editor.Summary);
        Assert.False(_editor.CommitCommand.CanExecute(null));
    }

    [Fact]
    public async Task AutoCommit_DdlChangesTheSchema_OtherStatementsDoNot()
    {
        var changes = 0;
        _connection.SchemaChanged += (_, type) =>
        {
            Assert.Null(type);
            changes++;
        };

        await RunAsync("insert into t values (1)");
        Assert.Equal(0, changes);

        await RunAsync("create table u (id integer)");
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task Transaction_DdlChangesTheSchema_WhenTheTransactionEnds()
    {
        var changes = 0;
        _connection.SchemaChanged += (_, _) => changes++;
        _editor.AutoCommit = false;

        await RunAsync("create table u (id integer)");
        Assert.Equal(0, changes);

        await _editor.CommitCommand.ExecuteAsync(null);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task Commit_Fails_KeepsTheTransactionAndShowsWhy()
    {
        await StartTransactionAsync();
        Transaction.CommitFailure = new CoreException("update conflicts with concurrent update", CoreErrorKind.Database);

        await _editor.CommitCommand.ExecuteAsync(null);

        Assert.Equal("update conflicts with concurrent update", _editor.ErrorMessage);
        Assert.True(_editor.IsInTransaction);
    }

    [Fact]
    public async Task Rollback_RollsBackAndEndsTheTransaction()
    {
        await StartTransactionAsync();

        await _editor.RollbackCommand.ExecuteAsync(null);

        Assert.True(Transaction.RolledBack);
        Assert.False(_editor.IsInTransaction);
        Assert.StartsWith("Rolled back · ", _editor.Summary);
    }

    [Fact]
    public async Task InATransaction_ResultsReadOnThroughItsQuery_AndCommitClosesIt()
    {
        _editor.AutoCommit = false;
        await RunAsync("insert into t values (1)");
        Transaction.Query = (_, _) => Rows(SqlEditorViewModel.MaxRows, truncated: true);
        Transaction.MoreRows = [[1001L], [1002L]];

        await RunAsync("select id from t");
        Assert.True(_editor.HasMoreRows);
        await _editor.LoadMoreCommand.ExecuteAsync(null);
        Assert.Equal(SqlEditorViewModel.MaxRows + 2, _editor.ResultRows.Count);

        Transaction.MoreRows = [];
        Transaction.Query = (_, _) => Rows(SqlEditorViewModel.MaxRows, truncated: true);
        await RunAsync("select id from t");
        await _editor.CommitCommand.ExecuteAsync(null);

        Assert.False(_editor.HasMoreRows);
        Assert.Equal(SqlEditorViewModel.MaxRows, _editor.ResultRows.Count);
    }

    [Fact]
    public async Task WithLock_InATransaction_KeepsTheResultOpen()
    {
        _editor.AutoCommit = false;
        await RunAsync("insert into t values (1)");
        Transaction.Query = (_, _) => Rows(SqlEditorViewModel.MaxRows, truncated: true);

        await RunAsync("select id from t with lock");

        Assert.True(_editor.HasMoreRows);
    }

    [Fact]
    public async Task TypedCommit_CommitsTheTransaction_WithoutSendingIt()
    {
        await StartTransactionAsync();

        await RunAsync("commit work");

        Assert.True(Transaction.Committed);
        Assert.DoesNotContain("commit work", Transaction.ExecutedSql);
        Assert.Empty(_editorSession.ExecutedSql);
        Assert.False(_editor.IsInTransaction);
    }

    [Fact]
    public async Task TypedRollback_RollsBackTheTransaction_WithoutSendingIt()
    {
        await StartTransactionAsync();

        await RunAsync("ROLLBACK");

        Assert.True(Transaction.RolledBack);
        Assert.Single(Transaction.ExecutedSql);
        Assert.False(_editor.IsInTransaction);
    }

    [Fact]
    public async Task TypedCommitRetain_CommitsAndKeepsATransactionOpen()
    {
        await StartTransactionAsync(TransactionIsolation.Snapshot);
        var first = Transaction;

        await RunAsync("commit retain");

        Assert.True(first.Committed);
        Assert.Equal(2, _editorSession.Transactions.Count);
        Assert.Equal(TransactionIsolation.Snapshot, Transaction.Isolation);
        Assert.True(_editor.IsInTransaction);
    }

    [Fact]
    public async Task TypedRollbackToSavepoint_GoesToFirebird()
    {
        await StartTransactionAsync();

        await RunAsync("rollback to savepoint a");

        Assert.Equal("rollback to savepoint a", Transaction.ExecutedSql[^1]);
        Assert.False(Transaction.RolledBack);
        Assert.True(_editor.IsInTransaction);
    }

    [Fact]
    public async Task TypedCommit_WithAutoCommitOn_SaysThereIsNothingToCommit()
    {
        await RunAsync("commit");

        Assert.Empty(_editorSession.ExecutedSql);
        Assert.Empty(_editorSession.Transactions);
        Assert.Equal("Auto-commit is on: each statement was committed when it ran.", _editor.Summary);
    }

    [Fact]
    public async Task AScriptWithACommitInTheMiddle_CommitsThere_AndGoesOnInANewTransaction()
    {
        _editor.AutoCommit = false;

        await RunAsync("insert into t values (1);\ncommit;\ninsert into t values (2);", all: true);

        Assert.Equal(2, _editorSession.Transactions.Count);
        Assert.True(_editorSession.Transactions[0].Committed);
        Assert.Equal(["insert into t values (1)"], _editorSession.Transactions[0].ExecutedSql);
        Assert.Equal(["insert into t values (2)"], _editorSession.Transactions[1].ExecutedSql);
        Assert.Equal("Transaction open · 1 statement", _editor.TransactionStatus);
    }

    [Fact]
    public async Task SetTransaction_StartsOneWithItsIsolation_AndTurnsAutoCommitOff()
    {
        await RunAsync("set transaction isolation level snapshot table stability");

        Assert.False(_editor.AutoCommit);
        Assert.Equal(TransactionIsolation.SnapshotTableStability, _editor.Isolation);
        Assert.Equal(TransactionIsolation.SnapshotTableStability, Transaction.Isolation);
        Assert.Empty(Transaction.ExecutedSql);
        Assert.Equal("Transaction open", _editor.TransactionStatus);
    }

    [Theory]
    [InlineData("set transaction", TransactionIsolation.Snapshot)]
    [InlineData("SET TRANSACTION READ WRITE NO WAIT ISOLATION LEVEL READ COMMITTED RECORD_VERSION", TransactionIsolation.ReadCommitted)]
    [InlineData("set transaction isolation level read committed read consistency", TransactionIsolation.ReadCommitted)]
    [InlineData("set transaction snapshot", TransactionIsolation.Snapshot)]
    public async Task SetTransaction_ReadsTheIsolation(string sql, TransactionIsolation expected)
    {
        await RunAsync(sql);

        Assert.Equal(expected, Transaction.Isolation);
    }

    [Fact]
    public async Task SetTransaction_WithOptionsFireStudioCannotHonour_SaysSoAndStartsNothing()
    {
        await RunAsync("set transaction read only wait lock timeout 5");

        Assert.Empty(_editorSession.Transactions);
        Assert.Equal("SET TRANSACTION here takes only an isolation level (and READ WRITE, NO WAIT): READ ONLY, WAIT, LOCK TIMEOUT 5 cannot be honoured.", _editor.ErrorMessage);
    }

    [Fact]
    public async Task SetTransaction_WhileOneIsOpen_SaysToEndItFirst()
    {
        await StartTransactionAsync();

        await RunAsync("set transaction snapshot");

        Assert.Single(_editorSession.Transactions);
        Assert.Equal("A transaction is already open. Commit or roll it back first.", _editor.ErrorMessage);
    }

    [Fact]
    public async Task TheIsolationCannotChange_WhileATransactionIsOpen()
    {
        Assert.True(_editor.CanChangeIsolation);

        await StartTransactionAsync();

        Assert.False(_editor.CanChangeIsolation);
    }

    [Fact]
    public async Task TurningAutoCommitOn_WithATransactionOpen_AsksAndCommits()
    {
        await StartTransactionAsync();
        _dialogs.ChooseAnswers.Enqueue("Commit");

        _editor.AutoCommit = true;
        await _editor.WhenIdle;

        Assert.True(Transaction.Committed);
        Assert.True(_editor.AutoCommit);
        Assert.False(_editor.IsInTransaction);
        Assert.Equal(["Commit", "Roll Back"], _dialogs.Chosen.Single().Choices);
    }

    [Fact]
    public async Task TurningAutoCommitOn_Cancelled_KeepsTheTransaction()
    {
        await StartTransactionAsync();

        _editor.AutoCommit = true;
        await _editor.WhenIdle;

        Assert.False(_editor.AutoCommit);
        Assert.True(_editor.IsInTransaction);
        Assert.False(Transaction.Committed);
        Assert.False(Transaction.RolledBack);
    }

    [Fact]
    public async Task OnProduction_CommitAsksFirst_AndDecliningKeepsTheTransaction()
    {
        _connection.IsProduction = true;
        Assert.True(_editor.IsProduction);
        await StartTransactionAsync();

        await _editor.CommitCommand.ExecuteAsync(null);
        Assert.False(Transaction.Committed);
        Assert.True(_editor.IsInTransaction);
        Assert.Contains("production", _dialogs.Chosen[^1].Message, StringComparison.OrdinalIgnoreCase);

        _dialogs.ChooseAnswers.Enqueue("Commit");
        await _editor.CommitCommand.ExecuteAsync(null);
        Assert.True(Transaction.Committed);
    }

    [Fact]
    public async Task OnProduction_ATypedCommitAsksToo()
    {
        _connection.IsProduction = true;
        await StartTransactionAsync();

        await RunAsync("commit");

        Assert.Single(_dialogs.Chosen);
        Assert.False(Transaction.Committed);
        Assert.True(_editor.IsInTransaction);
    }

    [Fact]
    public async Task OnProduction_WithAutoCommit_ARunThatChangesDataAsksOnce()
    {
        _connection.IsProduction = true;

        await RunAsync("insert into t values (1);\nupdate t set i = 2;", all: true);
        Assert.Empty(_editorSession.ExecutedSql);
        Assert.Single(_dialogs.Chosen);

        _dialogs.ChooseAnswers.Enqueue("Run and Commit");
        await RunAsync("insert into t values (1);\nupdate t set i = 2;", all: true);
        Assert.Equal(2, _editorSession.ExecutedSql.Count);
        Assert.Equal(2, _dialogs.Chosen.Count);
    }

    [Fact]
    public async Task OnProduction_AQueryRunsWithoutAsking()
    {
        _connection.IsProduction = true;

        await RunAsync("with x as (select 1 a from rdb$database) select * from x");

        Assert.Empty(_dialogs.Chosen);
        Assert.Single(_editorSession.ExecutedSql);
    }

    [Fact]
    public async Task Disconnecting_WithATransactionOpen_SaysItWasRolledBack()
    {
        await StartTransactionAsync();

        _connections.Disconnect(_connection);

        Assert.False(_editor.IsInTransaction);
        Assert.Equal("The database was disconnected; its open transaction was rolled back.", _editor.Summary);
    }

    [Fact]
    public async Task Closing_RollsBackTheOpenTransaction()
    {
        await StartTransactionAsync();
        var transaction = Transaction;

        _editor.Dispose();
        await _connection.Editor.WhenReleased;

        Assert.Equal(1, transaction.DisposeCount);
        Assert.False(transaction.Committed);
    }
}
