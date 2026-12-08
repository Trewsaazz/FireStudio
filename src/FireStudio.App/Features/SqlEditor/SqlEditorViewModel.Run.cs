using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.History;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

public sealed partial class SqlEditorViewModel
{
    private bool CanRun() => IsConnected && !IsRunning;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunAsync()
    {
        if (Connection is not { } connection)
            return;

        var text = Text;
        IReadOnlyList<SqlStatement> statements;
        if (SelectionLength > 0 && SelectionStart + SelectionLength <= text.Length)
        {
            statements = SqlScript.Split(text.Substring(SelectionStart, SelectionLength), SelectionStart);
        }
        else
        {
            var all = SqlScript.Split(text);
            statements = SqlScript.StatementAt(all, Math.Clamp(CaretOffset, 0, text.Length)) is { } statement ? [statement] : [];
        }

        ErrorMessage = null;
        if (statements.Count == 0)
        {
            Summary = Strings.SqlEditor_NothingToRun;
            return;
        }

        if (!IsProduction)
            CloseQuery();
        _stop = new CancellationTokenSource();
        IsRunning = true;
        var source = new ScriptSource.Statements(statements, text, FilePath is null ? null : Path.GetDirectoryName(FilePath));
        var options = new ScriptOptions
        {
            Mode = AutoCommit ? ScriptMode.EachStatement : ScriptMode.OneTransaction,
            OnError = ScriptOnError.Stop,
            IgnoreHarmlessErrors = false,
            AtEnd = ScriptAtEnd.LeaveOpen,
            WarnDmlOnNewObjects = false,
            Isolation = Isolation,
            RowsPerResult = MaxRows,
            MaxResults = 1,
        };
        var changedSchemas = new HashSet<ActiveConnection>();
        var scriptConnection = new EditorScriptConnection(this, changedSchemas);
        var host = new EditorScriptHost(this, _scriptDatabases, changedSchemas);
        var runner = new ScriptRunner(host, options);
        ScriptRunOutcome outcome;

        try
        {
            outcome = await runner.RunAsync(scriptConnection, source, startAt: null, _stop.Token);
        }
        finally
        {
            IsRunning = false;
            _stop.Dispose();
            _stop = null;
            _checker.Forget();
            ScheduleCheck();
        }

        foreach (var changed in changedSchemas)
            changed.NotifySchemaChanged();

        if (outcome.DdlCommittedOnItsOwn && changedSchemas.Count == 0)
            connection.NotifySchemaChanged();

        if (outcome.End == ScriptRunEnd.Declined)
        {
            Summary = Strings.SqlEditor_NotRun;
            return;
        }

        if (outcome.FirstFailure is { } failure)
        {
            ErrorMessage = failure.Command is ScriptCommand.Commit or ScriptCommand.Rollback
                || outcome.Total == 1
                || failure.Error is null
                ? failure.Message
                : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_StatementFailed,
                    outcome.Completed + 1, outcome.Total, failure.Message);

            if (failure.ErrorOffset is { } offset && offset >= 0 && offset <= text.Length)
                ErrorPositionFound?.Invoke(this, (int)offset);
        }

        var shown = outcome.LastRows ?? host.LastResult;
        if (shown is not null)
        {
            ShowResult(shown);
            if (outcome.OpenCursor is { } open && !open.IsFinished && !_isDisposed && Connection is not null)
                _cursor = open;
            else
                outcome.OpenCursor?.Dispose();
            HasMoreRows = _cursor is not null;
        }
        else if (outcome.Completed > 0 && !IsSingleTransactionNote(outcome))
        {
            ShowResult(null);
        }

        if (outcome.Total == 1 && outcome.FirstFailure is null && ErrorMessage is null
            && GetSingleTransactionNote(outcome) is { } note)
        {
            Summary = note.Outcome == ScriptEntryOutcome.NothingToEnd
                ? note.Message
                : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_SummaryWithTime,
                    note.Message, FormatElapsed(outcome.Elapsed));
            return;
        }

        var summary = outcome.End is ScriptRunEnd.Cancelled
            ? outcome.Total == 1
                ? Strings.SqlEditor_Cancelled
                : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_CancelledAfter, outcome.Completed, outcome.Total)
            : outcome.Completed == 0
                ? Strings.SqlEditor_Failed
                : DescribeEditorOutcome(outcome, shown);
        Summary = string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_SummaryWithTime, summary, FormatElapsed(outcome.Elapsed));
    }

    private static string DescribeEditorOutcome(ScriptRunOutcome outcome, QueryResultData? shown)
    {
        if (outcome.Total == 1 && outcome.LastEntry is { Outcome: ScriptEntryOutcome.Affected, Count: { } count })
            return count == 1
                ? Strings.SqlEditor_OneRowAffected
                : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_RowsAffected, count);
        if (outcome.Total == 1 && outcome.LastEntry is { Command: ScriptCommand.Sql, Outcome: ScriptEntryOutcome.Executed })
            return Strings.SqlEditor_Executed;
        return Describe(outcome.Completed, outcome.Total == 1 ? shown : null);
    }

    private static bool IsSingleTransactionNote(ScriptRunOutcome outcome) =>
        outcome.Total == 1 && GetSingleTransactionNote(outcome) is not null;

    private static ScriptLogEntry? GetSingleTransactionNote(ScriptRunOutcome outcome) =>
        outcome.LastEntry is { Status: ScriptEntryStatus.Noted, Outcome: ScriptEntryOutcome.NothingToEnd }
            or { Status: ScriptEntryStatus.Succeeded, Outcome: ScriptEntryOutcome.Committed or ScriptEntryOutcome.RolledBack or ScriptEntryOutcome.TransactionStarted }
            ? outcome.LastEntry
            : null;

    private sealed class EditorScriptConnection(
        SqlEditorViewModel owner,
        HashSet<ActiveConnection> changedSchemas) : IScriptConnection
    {
        public string DatabaseName => owner.DatabaseName;

        public bool IsProduction => owner.IsProduction;

        public ConnectionSettings Settings => owner.Connection!.Session.Settings;

        public bool InTransaction => owner.IsInTransaction;

        public TransactionIsolation? TransactionIsolation => owner._transaction?.Isolation;

        public async Task<IQueryCursor> RunAsync(string sql, int maxRows, CancellationToken cancellationToken)
        {
            var cursor = await owner.Connection!.Editor.OpenQueryAsync(sql, maxRows, cancellationToken);
            if (cursor.First.StatementType == ResultStatementType.Ddl && owner.Connection is { } connection)
                changedSchemas.Add(connection);
            return cursor;
        }

        public async Task BeginAsync(TransactionIsolation isolation, CancellationToken cancellationToken)
        {
            owner.Isolation = isolation;
            owner.SetAutoCommit(false);
            await owner.BeginTransactionAsync(isolation, cancellationToken);
        }

        public async Task<IQueryCursor> RunInTransactionAsync(
            string sql, int maxRows, bool ddlInOwnTransaction, CancellationToken cancellationToken)
        {
            var transaction = owner._transaction
                ?? throw new InvalidOperationException("The script transaction has not been started.");
            var cursor = await transaction.OpenQueryAsync(sql, maxRows, ddlInOwnTransaction, cancellationToken);
            var isDdl = cursor.First.StatementType == ResultStatementType.Ddl;
            var committedOnItsOwn = ddlInOwnTransaction && isDdl;
            if (committedOnItsOwn && owner.Connection is { } connection)
                changedSchemas.Add(connection);
            else
                owner._transactionHadDdl |= isDdl;

            if (!committedOnItsOwn)
                owner._transactionStatements++;
            owner.TransactionChanged();
            return cursor;
        }

        public async Task CommitAsync(bool retain, CancellationToken cancellationToken) =>
            _ = await owner.EndTransactionAsync(commit: true, retain, confirm: false);

        public async Task RollbackAsync(bool retain, CancellationToken cancellationToken) =>
            _ = await owner.EndTransactionAsync(commit: false, retain, confirm: false);
    }

    private sealed class EditorScriptHost(
        SqlEditorViewModel owner, IScriptDatabases? databases, HashSet<ActiveConnection> changedSchemas) : IScriptHost
    {
        public QueryResultData? LastResult { get; private set; }

        public Task<bool> ConfirmProductionRunAsync(
            IScriptConnection connection, ScriptAnalysis analysis, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var confirm = !owner.AutoCommit || analysis.Counts.ChangingData == 0
                || owner.ConfirmProduction(Strings.SqlEditor_ProductionRunPrompt, Strings.SqlEditor_RunAndCommitChoice);
            if (confirm)
                owner.CloseQuery();
            return Task.FromResult(confirm);
        }

        public Task<bool> ConfirmProductionCommitAsync(IScriptConnection connection, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(owner.ConfirmProduction(
                Strings.SqlEditor_ProductionCommitPrompt, Strings.SqlEditor_CommitChoice));
        }

        public Task<OneTransactionChoice> ConfirmOneTransactionAsync(
            IReadOnlyList<DmlOnNewObject> risks, CancellationToken cancellationToken) =>
            Task.FromResult(OneTransactionChoice.RunAnyway);

        public Task<ErrorDecision> DecideOnErrorAsync(ScriptLogEntry failure, CancellationToken cancellationToken) =>
            Task.FromResult<ErrorDecision>(new ErrorDecision.Stop());

        public Task<EndChoice?> ChooseAtEndAsync(
            IScriptConnection connection, int failures, bool allowLeaveOpen, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (allowLeaveOpen)
                return Task.FromResult<EndChoice?>(EndChoice.LeaveOpen);

            var choice = owner._dialogs.Choose(
                Strings.SqlEditor_OpenTransactionTitle,
                Strings.Script_EndBeforeMovePrompt,
                new DialogChoice(Strings.SqlEditor_CommitChoice, DialogChoiceKind.Primary),
                new DialogChoice(Strings.SqlEditor_RollbackChoice));
            return Task.FromResult<EndChoice?>(choice switch
            {
                0 => EndChoice.Commit,
                1 => EndChoice.Rollback,
                _ => null,
            });
        }

        public async Task<IScriptConnection?> ConnectAsync(ScriptConnectRequest request, CancellationToken cancellationToken)
        {
            if (databases is null)
                throw NotAvailableHere();
            if (await databases.ConnectAsync(request, cancellationToken) is not { } database)
                return null;
            owner.MoveTo(database.Connection, database.Name);
            return new EditorScriptConnection(owner, changedSchemas);
        }

        public async Task<IScriptConnection?> CreateDatabaseAsync(ScriptCreateRequest request, CancellationToken cancellationToken)
        {
            if (databases is null)
                throw NotAvailableHere();
            if (await databases.CreateAsync(request, cancellationToken) is not { } database)
                return null;
            owner.MoveTo(database.Connection, database.Name);
            return new EditorScriptConnection(owner, changedSchemas);
        }

        public Task<bool> DropDatabaseAsync(IScriptConnection connection, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (databases is null)
                throw NotAvailableHere();
            return databases.DropAsync(owner.Connection!, owner.DatabaseName, cancellationToken);
        }

        public Task<TextReader> OpenInputAsync(string fullPath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<TextReader>(new StreamReader(fullPath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true));
        }

        public void OnStatement(ScriptLogEntry entry)
        {
            if (entry.Statement is not { } statement)
                return;

            var outcome = entry.Status switch
            {
                ScriptEntryStatus.Cancelled => QueryOutcome.Cancelled,
                ScriptEntryStatus.Failed when entry.Error is not null => QueryOutcome.Failed,
                ScriptEntryStatus.Succeeded when entry.Outcome == ScriptEntryOutcome.Rows => QueryOutcome.Rows,
                ScriptEntryStatus.Succeeded when entry.Outcome == ScriptEntryOutcome.Affected => QueryOutcome.Affected,
                ScriptEntryStatus.Succeeded when entry.Outcome is ScriptEntryOutcome.Executed
                    or ScriptEntryOutcome.Committed or ScriptEntryOutcome.RolledBack
                    or ScriptEntryOutcome.TransactionStarted or ScriptEntryOutcome.Command => QueryOutcome.Executed,
                _ => (QueryOutcome?)null,
            };
            if (outcome is { } value)
                owner.Record(statement.Text, entry.Elapsed, value, entry.Count,
                    value == QueryOutcome.Failed ? entry.Message : null);
        }

        public void OnResult(ScriptResultSet result) => LastResult = result.Data;

        public void OnProgress(ScriptProgress progress)
        {
        }

        private static CoreException NotAvailableHere() =>
            new(Strings.Script_NotAvailableHere, CoreErrorKind.InvalidArgument);
    }
}
