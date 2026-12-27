using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.BlobEditor;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.History;
using FireStudio.App.Features.Metadata;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Shell;
using FireStudio.App.Licensing;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Support;

public sealed class FakeSession(string database = "C:/data/employee.fdb", string host = "localhost") : IDatabaseSession
{
    public ConnectionSettings Settings { get; } = new() { Host = host, Database = database, User = "SYSDBA" };

    public DatabaseDetails Details { get; set; } = new()
    {
        ServerVersion = "WI-V5.0.4.1812 Firebird 5.0",
        OdsMajor = 13,
        OdsMinor = 1,
        PageSize = 16384,
        SqlDialect = 3,
    };

    public int DisposeCount { get; private set; }

    public bool ThrowOnDispose { get; init; }

    // Objects served by ListObjectsAsync, per type. Types not listed have none.
    public Dictionary<DatabaseObjectType, List<DatabaseObjectInfo>> Objects { get; } = [];

    // When set, ListObjectsAsync fails with this.
    public Exception? ListFailure { get; set; }
    public TaskCompletionSource? ListGate { get; set; }

    public int ListCalls { get; private set; }

    public async Task<IReadOnlyList<DatabaseObjectInfo>> ListObjectsAsync(
        DatabaseObjectType type, bool includeSystem = false, CancellationToken cancellationToken = default)
    {
        ListCalls++;
        if (ListGate is not null)
            await ListGate.Task.WaitAsync(cancellationToken);
        if (ListFailure is not null)
            throw ListFailure;

        return Objects.TryGetValue(type, out var list) ? list.ToList() : [];
    }

    // What ExecuteAsync returns: computed from the SQL, so tests can page or filter.
    public Func<string, int, QueryResultData>? Query { get; set; }

    // When set, ExecuteAsync fails with this.
    public Exception? QueryFailure { get; set; }

    public List<string> ExecutedSql { get; } = [];

    // The parameters each ExecutedSql statement ran with.
    public List<IReadOnlyList<object?>> ExecutedParameters { get; } = [];

    // When set, ExecuteAsync waits for it: the task completes with it, or ends with
    // OperationCanceledException when its token is cancelled first (counted in CancelledCount).
    public TaskCompletionSource<QueryResultData>? Pending { get; set; }

    // When set, only this statement waits for Pending; the others answer at once.
    public string? PendingSql { get; set; }

    // When true, a statement waiting for Pending ignores its token, like one Firebird is slow to stop.
    public bool PendingIgnoresCancel { get; set; }

    public int CancelledCount { get; private set; }

    public Task<QueryResultData> ExecuteAsync(
        string sql, IReadOnlyList<object?>? parameters = null, int maxRows = 0, CancellationToken cancellationToken = default)
    {
        ExecutedSql.Add(sql);
        ExecutedParameters.Add(parameters ?? []);
        if (QueryFailure is not null)
            return Task.FromException<QueryResultData>(QueryFailure);
        if (Pending is { } pending && (PendingSql is null || PendingSql == sql))
            return WaitForPending(pending.Task, cancellationToken);

        return Task.FromResult(Query?.Invoke(sql, maxRows) ?? DefaultQueryResult(sql));
    }

    internal static QueryResultData DefaultQueryResult(string sql) => new()
    {
        Columns = [],
        Rows = [],
        Truncated = false,
        StatementType = InferStatementType(sql),
    };

    private static ResultStatementType InferStatementType(string sql)
    {
        string? first = null;
        string? second = null;
        foreach (var token in SqlLexer.Tokenize(sql))
        {
            if (token.Kind == SqlTokenKind.Comment)
                continue;
            var word = SqlLexer.Word(sql, token);
            if (first is null)
            {
                first = word;
                if (first is not "SET")
                    break;
            }
            else
            {
                second = word;
                break;
            }
        }

        return first switch
        {
            "SELECT" or "WITH" => ResultStatementType.Select,
            "INSERT" or "MERGE" => ResultStatementType.Insert,
            "UPDATE" => ResultStatementType.Update,
            "DELETE" => ResultStatementType.Delete,
            "CREATE" or "ALTER" or "RECREATE" or "DROP" or "DECLARE" or "COMMENT" or "GRANT" or "REVOKE" => ResultStatementType.Ddl,
            "SET" when second == "GENERATOR" => ResultStatementType.SetGenerator,
            "EXECUTE" => ResultStatementType.ExecuteProcedure,
            _ => ResultStatementType.Other,
        };
    }

    // The rows that follow the first batch of a query opened with OpenQueryAsync, per SQL; served
    // by its cursor's FetchAsync when the first batch is Truncated.
    public Func<string, IReadOnlyList<object?[]>>? MoreRows { get; set; }

    // Every cursor OpenQueryAsync returned, in order.
    public List<FakeQueryCursor> Cursors { get; } = [];

    // Answers like ExecuteAsync (same scripting, same ExecutedSql), then wraps the result in a cursor.
    public async Task<IQueryCursor> OpenQueryAsync(
        string sql, IReadOnlyList<object?>? parameters = null, int maxRows = 0, CancellationToken cancellationToken = default)
    {
        var first = await ExecuteAsync(sql, parameters, maxRows, cancellationToken);
        var cursor = new FakeQueryCursor(first, MoreRows?.Invoke(sql) ?? []);
        Cursors.Add(cursor);
        return cursor;
    }

    public Func<string, CancellationToken, Task<ExecutionPlanData>>? EstimatePlan { get; set; }

    public Func<CancellationToken, Task<string>>? ExtractMetadata { get; set; }

    public Task<string> ExtractMetadataAsync(CancellationToken cancellationToken = default) =>
        ExtractMetadata?.Invoke(cancellationToken) ?? Task.FromResult(string.Empty);

    public Func<string, int, CancellationToken, Task<MetadataSearchData>>? SearchMetadata { get; set; }

    public Task<MetadataSearchData> SearchMetadataAsync(string text, int limit, CancellationToken cancellationToken = default) =>
        SearchMetadata?.Invoke(text, limit, cancellationToken) ?? Task.FromResult(new MetadataSearchData { Matches = [] });

    public Task<ExecutionPlanData> GetExecutionPlanAsync(string sql, CancellationToken cancellationToken = default) =>
        EstimatePlan?.Invoke(sql, cancellationToken) ?? Task.FromResult(new ExecutionPlanData { Detailed = "", Compact = "" });

    // What CheckAsync answers for a statement (null: nothing wrong), and every statement checked.
    public Func<string, SqlProblem?> Check { get; set; } = _ => null;

    public List<string> CheckedSql { get; } = [];

    // When set, CheckAsync waits on it (after recording the statement).
    public TaskCompletionSource? CheckGate { get; set; }

    public async Task<SqlProblem?> CheckAsync(string sql, CancellationToken cancellationToken = default)
    {
        CheckedSql.Add(sql);
        if (CheckGate is { } gate)
            await gate.Task.WaitAsync(cancellationToken);
        return Check(sql);
    }

    // Primary key columns served by GetPrimaryKeyColumnsAsync, per table. Tables not listed report none.
    public Dictionary<string, List<string>> PrimaryKeys { get; } = [];

    public Task<IReadOnlyList<string>> GetPrimaryKeyColumnsAsync(string table, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>(PrimaryKeys.TryGetValue(table, out var columns) ? columns : []);

    // Foreign key columns served by GetForeignKeyColumnsAsync, per table. Tables not listed report none.
    public Dictionary<string, List<string>> ForeignKeys { get; } = [];

    public Task<IReadOnlyList<string>> GetForeignKeyColumnsAsync(string table, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>(ForeignKeys.TryGetValue(table, out var columns) ? columns : []);

    // Dependencies served by GetDependenciesAsync, per object. Objects not listed have none.
    public Dictionary<(DatabaseObjectType Type, string Name), DependencyList> Dependencies { get; } = [];

    // When set, GetDependenciesAsync fails with this.
    public Exception? DependencyFailure { get; set; }

    // When set, GetDependenciesAsync waits for it before answering, so tests can overlap loads.
    public TaskCompletionSource? DependencyGate { get; set; }

    public int DependencyCalls { get; private set; }

    public async Task<DependencyList> GetDependenciesAsync(DatabaseObjectType type, string name, CancellationToken cancellationToken = default)
    {
        DependencyCalls++;
        if (DependencyGate is { } gate)
            await gate.Task;
        if (DependencyFailure is not null)
            throw DependencyFailure;
        return Dependencies.TryGetValue((type, name), out var list) ? list : new DependencyList { Uses = [], UsedBy = [] };
    }

    // Served by GetPropertiesAsync: a Firebird 5 database by default.
    public DatabaseProperties Properties { get; set; } = new()
    {
        EngineVersion = "5.0.4",
        ServerVersion = "WI-V5.0.4.1812 Firebird 5.0",
        OdsMajor = 13,
        OdsMinor = 1,
        SqlDialect = 3,
        CharacterSet = "UTF8",
        Owner = "SYSDBA",
        Created = new DateTime(2026, 3, 1, 9, 30, 0),
        Description = string.Empty,
        Guid = "{17ACA2CD-3841-4513-BF69-09DE1B657BF6}",
        SqlSecurityDefiner = false,
        File = @"C:\DATA\EMPLOYEE.FDB",
        PageSize = 16384,
        Pages = 1280,
        Size = 1280L * 16384,
        PageBuffers = 2048,
        ReserveSpace = true,
        ForcedWrites = true,
        ReadOnly = false,
        SecondaryFiles = [],
        Shutdown = ShutdownMode.Online,
        Backup = BackupState.Normal,
        Replica = ReplicaMode.None,
        Linger = 0,
        NextTransaction = 1234,
        OldestActive = 1230,
        OldestSnapshot = 1230,
        OldestInteresting = 1229,
        SweepInterval = 20000,
    };

    // When set, GetPropertiesAsync fails with this.
    public Exception? PropertiesFailure { get; set; }

    public int PropertiesCalls { get; private set; }

    public Task<DatabaseProperties> GetPropertiesAsync(CancellationToken cancellationToken = default)
    {
        PropertiesCalls++;
        return PropertiesFailure is not null
            ? Task.FromException<DatabaseProperties>(PropertiesFailure)
            : Task.FromResult(Properties);
    }

    // What GetSchemaOutlineAsync returns; empty lists by default.
    public SchemaOutline Outline { get; set; } = new() { Relations = [], Routines = [], Packages = [], ForeignKeys = [] };

    // When set, GetSchemaOutlineAsync fails with this.
    public Exception? OutlineFailure { get; set; }

    // When set, GetSchemaOutlineAsync waits for it before answering.
    public TaskCompletionSource? OutlineGate { get; set; }

    public int OutlineCalls { get; private set; }

    public async Task<SchemaOutline> GetSchemaOutlineAsync(CancellationToken cancellationToken = default)
    {
        OutlineCalls++;
        if (OutlineGate is not null)
            await OutlineGate.Task.WaitAsync(cancellationToken);
        if (OutlineFailure is not null)
            throw OutlineFailure;
        return Outline;
    }

    // Definitions served by the Describe*Async methods, by object name. Unknown names fail like
    // the core does, with a CoreException.
    public Dictionary<string, object> Definitions { get; } = [];

    public int DescribeCalls { get; private set; }

    public Task<TableDefinition> DescribeTableAsync(string name, CancellationToken cancellationToken = default) =>
        Describe<TableDefinition>(name, "Table");

    public Task<ViewDefinition> DescribeViewAsync(string name, CancellationToken cancellationToken = default) =>
        Describe<ViewDefinition>(name, "View");

    public Task<IndexDefinition> DescribeIndexAsync(string name, CancellationToken cancellationToken = default) =>
        Describe<IndexDefinition>(name, "Index");

    public Task<DomainDefinition> DescribeDomainAsync(string name, CancellationToken cancellationToken = default) =>
        Describe<DomainDefinition>(name, "Domain");

    public Task<ExceptionDefinition> DescribeExceptionAsync(string name, CancellationToken cancellationToken = default) =>
        Describe<ExceptionDefinition>(name, "Exception");

    public Task<GeneratorDefinition> DescribeGeneratorAsync(string name, CancellationToken cancellationToken = default) =>
        Describe<GeneratorDefinition>(name, "Sequence");

    public Task<ProcedureDefinition> DescribeProcedureAsync(string name, CancellationToken cancellationToken = default) =>
        Describe<ProcedureDefinition>(name, "Procedure");

    public Task<ProcedureDefinition> DescribeProcedureAsync(string name, string? package, CancellationToken cancellationToken = default) =>
        Describe<ProcedureDefinition>(string.IsNullOrEmpty(package) ? name : $"{package}.{name}", "Procedure");

    public Task<FunctionDefinition> DescribeFunctionAsync(string name, string? package = null, CancellationToken cancellationToken = default) =>
        Describe<FunctionDefinition>(string.IsNullOrEmpty(package) ? name : $"{package}.{name}", "Function");

    public Task<PackageDefinition> DescribePackageAsync(string name, CancellationToken cancellationToken = default) =>
        Describe<PackageDefinition>(name, "Package");

    public Task<TriggerDefinition> DescribeTriggerAsync(string name, CancellationToken cancellationToken = default) =>
        Describe<TriggerDefinition>(name, "Trigger");

    private Task<T> Describe<T>(string name, string kind)
    {
        DescribeCalls++;
        return Definitions.TryGetValue(name, out var definition) && definition is T typed
            ? Task.FromResult(typed)
            : Task.FromException<T>(new CoreException($"{kind} \"{name}\" does not exist.", CoreErrorKind.Database));
    }

    // The transaction BeginTransactionAsync last returned, so tests can inspect what happened to it.
    public FakeTransaction? LastTransaction { get; private set; }

    // When set, statements run in the transactions BeginTransactionAsync hands out fail with this.
    public Exception? TransactionFailure { get; set; }

    // What statements run in transactions BeginTransactionAsync hands out return.
    public Func<string, int, QueryResultData>? TransactionQuery { get; set; }

    // When set, the transactions BeginTransactionAsync hands out fail to commit with this.
    public Exception? TransactionCommitFailure { get; set; }

    // When set, BeginTransactionAsync fails with this instead of returning a transaction.
    public Exception? BeginTransactionFailure { get; set; }
    public TaskCompletionSource<QueryResultData>? TransactionPending { get; set; }
    public bool TransactionPendingIgnoresCancel { get; set; }

    // Every transaction BeginTransactionAsync handed out, in order.
    public List<FakeTransaction> Transactions { get; } = [];

    public Task<IDatabaseTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default) =>
        BeginTransactionAsync(TransactionIsolation.ReadCommitted, cancellationToken);

    public Task<IDatabaseTransaction> BeginTransactionAsync(TransactionIsolation isolation, CancellationToken cancellationToken = default)
    {
        if (BeginTransactionFailure is not null)
            return Task.FromException<IDatabaseTransaction>(BeginTransactionFailure);

        LastTransaction = new FakeTransaction
        {
            Query = TransactionQuery, QueryFailure = TransactionFailure, CommitFailure = TransactionCommitFailure, Isolation = isolation,
            Pending = TransactionPending, PendingIgnoresCancel = TransactionPendingIgnoresCancel,
        };
        Transactions.Add(LastTransaction);
        return Task.FromResult<IDatabaseTransaction>(LastTransaction);
    }

    public Task<IDatabaseTransaction> BeginReadOnlySnapshotAsync(CancellationToken cancellationToken = default) =>
        BeginTransactionAsync(TransactionIsolation.Snapshot, cancellationToken);

    public FakeSession WithObjects(DatabaseObjectType type, params string[] names)
    {
        Objects[type] = names.Select(name => new DatabaseObjectInfo
        {
            Type = type,
            Name = name,
            Parent = string.Empty,
            Description = string.Empty,
            Flags = [],
        }).ToList();
        return this;
    }

    private async Task<QueryResultData> WaitForPending(Task<QueryResultData> pending, CancellationToken cancellationToken)
    {
        try
        {
            return PendingIgnoresCancel ? await pending : await pending.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            CancelledCount++;
            throw;
        }
    }

    // What OpenAnotherAsync returns; when null, a new FakeSession on the same database and host.
    public FakeSession? Another { get; set; }

    // When set, OpenAnotherAsync fails with this.
    public Exception? OpenAnotherFailure { get; set; }

    public int OpenAnotherCalls { get; private set; }

    public Task<IDatabaseSession> OpenAnotherAsync(CancellationToken cancellationToken = default)
    {
        OpenAnotherCalls++;
        return OpenAnotherFailure is not null
            ? Task.FromException<IDatabaseSession>(OpenAnotherFailure)
            : Task.FromResult<IDatabaseSession>(Another ?? new FakeSession(Settings.Database, Settings.Host));
    }

    // The debug runs the next StartDebugRunAsync calls hand out, in order; each start is recorded.
    public Queue<FakeDebugRun> DebugRuns { get; } = new();

    public List<(string Sql, IReadOnlyList<object?> Parameters, DebugRunOptions Options)> StartedDebugRuns { get; } = [];

    public Task<IDebugRun> StartDebugRunAsync(
        string blockSql, IReadOnlyList<object?> parameters, DebugRunOptions options, CancellationToken cancellationToken = default)
    {
        StartedDebugRuns.Add((blockSql, parameters, options));
        return DebugRuns.TryDequeue(out var run)
            ? Task.FromResult<IDebugRun>(run)
            : Task.FromException<IDebugRun>(new InvalidOperationException("No fake debug run was queued."));
    }

    // When set, DropDatabaseAsync fails with this (the session stays open).
    public Exception? DropFailure { get; set; }

    // Whether DropDatabaseAsync succeeded; the fake session counts as closed after that.
    public bool Dropped { get; private set; }

    public Task DropDatabaseAsync(CancellationToken cancellationToken = default)
    {
        if (DropFailure is not null)
            return Task.FromException(DropFailure);
        Dropped = true;
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        DisposeCount++;
        if (ThrowOnDispose)
            throw new CoreException("Connection lost", CoreErrorKind.Connection);
    }
}

// A transaction FakeSession.BeginTransactionAsync hands out; tracks what happened to it.
public sealed class FakeTransaction : IDatabaseTransaction
{
    // What ExecuteAsync returns: computed from the SQL, so tests can shape results per statement.
    public Func<string, int, QueryResultData>? Query { get; set; }

    // When set, ExecuteAsync fails with this.
    public Exception? QueryFailure { get; set; }

    public List<string> ExecutedSql { get; } = [];

    // The parameters each ExecutedSql statement ran with.
    public List<IReadOnlyList<object?>> ExecutedParameters { get; } = [];

    public bool Committed { get; private set; }

    public bool RolledBack { get; private set; }

    public int DisposeCount { get; private set; }

    public TransactionIsolation Isolation { get; init; }

    // The queries OpenQueryAsync handed out, in order.
    public List<FakeQueryCursor> Cursors { get; } = [];

    // Rows OpenQueryAsync's queries have after their first batch (first comes from Query).
    public IReadOnlyList<object?[]> MoreRows { get; set; } = [];

    // Whether each OpenQueryAsync statement asked for its DDL to run in its own transaction.
    public List<bool> DdlInOwnTransaction { get; } = [];

    // Runs like ExecuteAsync (recorded there, honouring Pending and QueryFailure); the rest of the
    // rows come from MoreRows.
    public Task<IQueryCursor> OpenQueryAsync(string sql, int maxRows, CancellationToken cancellationToken = default) =>
        OpenQueryAsync(sql, maxRows, ddlInOwnTransaction: false, cancellationToken);

    public async Task<IQueryCursor> OpenQueryAsync(string sql, int maxRows, bool ddlInOwnTransaction, CancellationToken cancellationToken = default)
    {
        DdlInOwnTransaction.Add(ddlInOwnTransaction);
        var first = await ExecuteAsync(sql, null, maxRows, cancellationToken);
        var cursor = new FakeQueryCursor(first, MoreRows);
        Cursors.Add(cursor);
        return cursor;
    }

    // When set, ExecuteAsync waits for it; cancelling the token ends the wait as Firebird's cancel would.
    public TaskCompletionSource<QueryResultData>? Pending { get; set; }

    public int CancelledCount { get; private set; }

    public bool PendingIgnoresCancel { get; set; }

    // When set, CommitAsync fails with this and the transaction stays open.
    public Exception? CommitFailure { get; set; }

    public async Task<QueryResultData> ExecuteAsync(
        string sql, IReadOnlyList<object?>? parameters = null, int maxRows = 0, CancellationToken cancellationToken = default)
    {
        ExecutedSql.Add(sql);
        ExecutedParameters.Add(parameters ?? []);
        if (Pending is { } pending)
        {
            if (PendingIgnoresCancel)
                return await pending.Task;
            try
            {
                return await pending.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                CancelledCount++;
                throw;
            }
        }
        if (QueryFailure is not null)
            throw QueryFailure;

        return Query?.Invoke(sql, maxRows) ?? FakeSession.DefaultQueryResult(sql);
    }

    public Task CommitAsync(CancellationToken cancellationToken = default)
    {
        if (CommitFailure is not null)
            return Task.FromException(CommitFailure);
        Committed = true;
        return Task.CompletedTask;
    }

    public Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        RolledBack = true;
        return Task.CompletedTask;
    }

    public void Dispose() => DisposeCount++;
}

// Succeeds with a FakeSession, or fails with the configured exception.
public sealed class FakeConnector : IDatabaseConnector
{
    public Exception? Failure { get; set; }

    public ConnectionSettings? LastSettings { get; private set; }

    // Optional sessions returned by ConnectAsync in order; falls back to a new FakeSession.
    public Queue<IDatabaseSession> Sessions { get; } = new();

    public Task<IDatabaseSession> ConnectAsync(ConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        LastSettings = settings;
        if (Failure is not null)
            return Task.FromException<IDatabaseSession>(Failure);
        var session = Sessions.Count > 0 ? Sessions.Dequeue() : new FakeSession(settings.Database, settings.Host);
        return Task.FromResult(session);
    }

    // The databases CreateDatabaseAsync was asked for: settings, page size, default charset.
    public List<(ConnectionSettings Settings, int PageSize, string? DefaultCharset)> Created { get; } = [];

    // Records the call, then answers like ConnectAsync.
    public Task<IDatabaseSession> CreateDatabaseAsync(
        ConnectionSettings settings, int pageSize, string? defaultCharset, CancellationToken cancellationToken = default)
    {
        Created.Add((settings, pageSize, defaultCharset));
        return ConnectAsync(settings, cancellationToken);
    }
}

public sealed class FakeDialogService : IDialogService
{
    // What the Connect dialog "returns": a result, or null for Cancel.
    public ConnectResult? ConnectResult { get; set; }

    public List<SavedConnection?> ConnectDialogPrefills { get; } = [];

    public List<string?> ConnectDialogErrors { get; } = [];

    public List<bool> ConnectDialogPrefillIsSaved { get; } = [];

    public ConnectResult? ShowConnectDialog(SavedConnection? prefill, string? error = null, bool prefillIsSaved = true)
    {
        ConnectDialogPrefills.Add(prefill);
        ConnectDialogErrors.Add(error);
        ConnectDialogPrefillIsSaved.Add(prefillIsSaved);
        return ConnectResult;
    }

    public Action<FireStudio.App.Features.Connect.ConnectionManagerViewModel>? ConnectionManagerHandler { get; set; }
    public int ConnectionManagerOpenedCount { get; private set; }
    public void ShowConnectionManager(FireStudio.App.Features.Connect.ConnectionManagerViewModel manager)
    {
        ConnectionManagerOpenedCount++;
        if (ConnectionManagerHandler is not null)
            ConnectionManagerHandler(manager);
        else if (ConnectResult is { } result)
            manager.AcceptConnection(result.Session, result.SavedAs);
    }

    // The launch dialogs shown, and what each "does": the handler may edit the view model (type values, change options)
    // and returns whether the user chose Start. Without a handler the dialog is accepted as it opened.
    public List<DebugLaunchViewModel> DebugLaunches { get; } = [];

    public Func<DebugLaunchViewModel, bool>? DebugLaunchHandler { get; set; }

    public bool ShowDebugLaunch(DebugLaunchViewModel launch)
    {
        DebugLaunches.Add(launch);
        return DebugLaunchHandler?.Invoke(launch) ?? true;
    }

    public Func<Breakpoint, int, Breakpoint?>? EditBreakpointHandler { get; set; }

    public Breakpoint? EditBreakpoint(Breakpoint current, int line) => EditBreakpointHandler?.Invoke(current, line);

    public Func<string, string, string, int, int, (string Value, bool IsNull)?>? PromptSetValueHandler { get; set; }

    public (string Value, bool IsNull)? PromptSetValue(string variableName, string typeName, string currentValue, int hitNumber, int line) =>
        PromptSetValueHandler?.Invoke(variableName, typeName, currentValue, hitNumber, line);

    public Func<IReadOnlyList<SqlParameterInput>, IReadOnlyDictionary<string, SqlParameterValue>?>? PromptSqlParametersHandler { get; set; }

    public IReadOnlyDictionary<string, SqlParameterValue>? PromptSqlParameters(IReadOnlyList<SqlParameterInput> parameters) =>
        PromptSqlParametersHandler?.Invoke(parameters);

    public List<ExecutionPlanViewModel> ExecutionPlans { get; } = [];
    public Action<ExecutionPlanViewModel>? ExecutionPlanHandler { get; set; }
    public void ShowExecutionPlan(ExecutionPlanViewModel plan)
    {
        ExecutionPlans.Add(plan);
        ExecutionPlanHandler?.Invoke(plan);
    }

    public Action<MetadataViewModel>? MetadataHandler { get; set; }

    public void ShowMetadata(MetadataViewModel preview) => MetadataHandler?.Invoke(preview);
    public Action<string>? CopyTextHandler { get; set; }
    public List<string> CopiedText { get; } = [];
    public void CopyText(string text)
    {
        CopyTextHandler?.Invoke(text);
        CopiedText.Add(text);
    }

    public Action<MetadataSearchViewModel>? MetadataSearchHandler { get; set; }

    public void ShowMetadataSearch(MetadataSearchViewModel search) => MetadataSearchHandler?.Invoke(search);

    // What Confirm answers.
    public bool ConfirmAnswer { get; set; }

    public Queue<bool> ConfirmAnswers { get; } = new();

    public List<string> ConfirmMessages { get; } = [];

    public bool Confirm(string title, string message)
    {
        ConfirmMessages.Add(message);
        return ConfirmAnswers.Count > 0 ? ConfirmAnswers.Dequeue() : ConfirmAnswer;
    }

    // What ConfirmTyped "types" (null plays Cancel). Matched against expected, as the real dialog does.
    public Queue<string?> ConfirmTypedInputs { get; } = new();

    public List<(string Message, string Expected, string ConfirmLabel)> ConfirmedTyped { get; } = [];

    public bool ConfirmTyped(string title, string message, string expected, string confirmLabel)
    {
        ConfirmedTyped.Add((message, expected, confirmLabel));
        var typed = ConfirmTypedInputs.Count > 0 ? ConfirmTypedInputs.Dequeue() : null;
        return typed == expected;
    }

    // What Choose answers, in order (the label of the choice, or null for Cancel); Cancel once empty.
    public Queue<string?> ChooseAnswers { get; } = new();

    // The message of each Choose call, and the labels it offered.
    public List<(string Message, IReadOnlyList<string> Choices)> Chosen { get; } = [];

    public int? Choose(string title, string message, params IReadOnlyList<DialogChoice> choices)
    {
        var labels = choices.Select(choice => choice.Label).ToList();
        Chosen.Add((message, labels));
        var answer = ChooseAnswers.Count > 0 ? ChooseAnswers.Dequeue() : null;
        if (answer is null)
            return null;
        var index = labels.IndexOf(answer);
        return index >= 0 ? index : throw new InvalidOperationException($"No choice \"{answer}\" in: {string.Join(", ", labels)}");
    }

    // Plays the user in the blob editor: gets the editor, may change it, returns what OK/Cancel would.
    public Func<BlobEditorViewModel, bool>? BlobEditor { get; set; }

    public List<BlobEditorViewModel> BlobEditorsShown { get; } = [];

    public List<PreferencesViewModel> PreferencesShown { get; } = [];

    public void ShowPreferences(PreferencesViewModel preferences) => PreferencesShown.Add(preferences);

    public Func<string, string?, string?>? PickFolderHandler { get; set; }
    public string? PickFolder(string title, string? initialDirectory = null) => PickFolderHandler?.Invoke(title, initialDirectory);

    public Func<FireStudio.App.Features.SavedQueries.SaveQueryRequest, FireStudio.App.Features.SavedQueries.SaveQueryResult?>? SaveQueryHandler { get; set; }
    public FireStudio.App.Features.SavedQueries.SaveQueryResult? ShowSaveQuery(FireStudio.App.Features.SavedQueries.SaveQueryRequest request) =>
        SaveQueryHandler?.Invoke(request);

    public Func<FireStudio.App.Features.SavedQueries.SharedLibrariesDialogViewModel, bool>? SharedLibrariesHandler { get; set; }
    public bool ShowSharedLibraries(FireStudio.App.Features.SavedQueries.SharedLibrariesDialogViewModel model) =>
        SharedLibrariesHandler?.Invoke(model) ?? false;

    public Func<string, string, IReadOnlyList<FireStudio.App.Features.SavedQueries.SavedQueryRevision>, FireStudio.App.Features.SavedQueries.SavedQueryRevision?>? QueryRevisionsHandler { get; set; }
    public FireStudio.App.Features.SavedQueries.SavedQueryRevision? ShowQueryRevisions(
        string title, string currentSql, IReadOnlyList<FireStudio.App.Features.SavedQueries.SavedQueryRevision> revisions) =>
        QueryRevisionsHandler?.Invoke(title, currentSql, revisions);

    public Func<string, IReadOnlyList<ActiveConnection>, IReadOnlyList<ActiveConnection>?>? MultiDbHandler { get; set; }
    public IReadOnlyList<ActiveConnection>? PickMultiDbConnections(string queryTitle, IReadOnlyList<ActiveConnection> connected) =>
        MultiDbHandler?.Invoke(queryTitle, connected);

    public bool ShowBlobEditor(BlobEditorViewModel editor)
    {
        BlobEditorsShown.Add(editor);
        return BlobEditor?.Invoke(editor) ?? false;
    }

    // What the file pickers return; null plays Cancel.
    public string? FileToOpen { get; set; }

    public string? FileToSave { get; set; }

    public string? PickFileToOpen(string title, string? filter = null) => FileToOpen;

    // The names suggested by each PickFileToSave.
    public List<string> SuggestedNames { get; } = [];

    public string? PickFileToSave(string title, string suggestedName, string? filter = null)
    {
        SuggestedNames.Add(suggestedName);
        return FileToSave;
    }
}

// Reversible stand-in for DPAPI, so tests can see what would be stored.
public sealed class FakeProtector : ICredentialProtector
{
    public string Protect(string password) => "protected:" + password;

    public string? Unprotect(string protectedPassword) =>
        protectedPassword.StartsWith("protected:", StringComparison.Ordinal) ? protectedPassword["protected:".Length..] : null;
}

// A SavedConnections backed by a temporary file, deleted on dispose.
public sealed class TempSavedConnections : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"firestudio-tests-{Guid.NewGuid():N}");

    public TempSavedConnections()
    {
        Store = new ConnectionStore(Path.Combine(_directory, "connections.json"), NullLogger<ConnectionStore>.Instance);
        Saved = new SavedConnections(Store, NullLogger<SavedConnections>.Instance);
        RecentStore = new RecentConnectionStore(Path.Combine(_directory, "recent.json"), NullLogger<RecentConnectionStore>.Instance);
    }

    public ConnectionStore Store { get; }

    public SavedConnections Saved { get; }

    public RecentConnectionStore RecentStore { get; }

    public ManualTime Time { get; } = new();

    public RecentConnections CreateRecent(ConnectionManager connections) => new(RecentStore, connections, Saved, Time);

    // The license service, on a license.json in the temporary folder.
    public string LicenseFile => Path.Combine(_directory, "license.json");

    public LocalLicenseService License(TimeProvider? clock = null) =>
        new(LicenseFile, clock ?? TimeProvider.System, NullLogger<LocalLicenseService>.Instance);

    // The query history panel, on a history.jsonl in the temporary folder.
    public QueryHistoryViewModel History => _history ??= new(new QueryHistory(Path.Combine(_directory, "history.jsonl"), NullLogger<QueryHistory>.Instance));

    private QueryHistoryViewModel? _history;

    // The user's settings, on a settings.json in the temporary folder (one store per test).
    public SettingsStore Settings => _settings ??= new(Path.Combine(_directory, "settings.json"), NullLogger<SettingsStore>.Instance);

    private SettingsStore? _settings;

    // The SQL tabs kept across restarts (session.json).
    public SqlSessionStore Session => new(Path.Combine(_directory, "session.json"), NullLogger<SqlSessionStore>.Instance);

    // The query builder tabs kept across restarts (query-builders.json).
    public FireStudio.App.Features.QueryBuilder.QueryBuilderSessionStore Builders =>
        new(Path.Combine(_directory, "query-builders.json"), NullLogger<FireStudio.App.Features.QueryBuilder.QueryBuilderSessionStore>.Instance);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }
}

// A clock the test controls; each read moves it one minute forward so entries get distinct times.
public sealed class ManualTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 9, 23, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now = Now.AddMinutes(1);
}

public static class TestData
{
    public static ConnectionCoordinator Coordinator(
        IDialogService dialogs, ConnectionManager connections, SavedConnections saved, IDatabaseConnector? connector = null) =>
        new(dialogs, connector ?? new FakeConnector(), new FakeProtector(), connections, saved);

    public static SavedConnection Saved(string name = "Employee", string database = "C:/data/employee.fdb", string host = "localhost") =>
        new() { Name = name, Database = database, Host = host, IsLocal = host.Length == 0 };
}



// A scripted IQueryCursor: First, then `rest` served in batches.
public sealed class FakeQueryCursor(QueryResultData first, IReadOnlyList<object?[]> rest) : IQueryCursor
{
    private int _next;

    public QueryResultData First => first;

    public bool IsFinished { get; private set; } = !first.Truncated;

    // The count of each FetchAsync call, in order.
    public List<int> FetchCounts { get; } = [];

    // When set, FetchAsync waits for it. Cancelling its token first ends the read the way the core's
    // stop flag does: it returns the rows read so far (none here) and the query stays open.
    public TaskCompletionSource? FetchPending { get; set; }

    // When set, FetchAsync fails with this and finishes the query.
    public Exception? FetchFailure { get; set; }

    public int FetchCancelledCount { get; private set; }

    public int DisposeCount { get; private set; }

    public async Task<IReadOnlyList<object?[]>> FetchAsync(int count, CancellationToken cancellationToken = default)
    {
        FetchCounts.Add(count);
        if (FetchPending is { } pending)
        {
            try
            {
                await pending.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                FetchCancelledCount++;
                return [];
            }
        }
        if (FetchFailure is not null)
        {
            IsFinished = true;
            throw FetchFailure;
        }
        if (IsFinished)
            return [];

        var batch = rest.Skip(_next).Take(count).ToArray();
        _next += batch.Length;
        if (_next >= rest.Count)
            IsFinished = true;
        return batch;
    }

    public void Dispose()
    {
        DisposeCount++;
        IsFinished = true;
    }
}

// A debug run that hands out scripted rows, one at a time like the real one, then ends, or fails with
// `ErrorAfterRows` once they are read. Control statements are answered by `Control`.
public sealed class FakeDebugRun(IEnumerable<object?[]> rows, CoreException? errorAfterRows = null) : IDebugRun
{
    private readonly Queue<object?[]> _rows = new(rows);
    private bool _ended;

    public IReadOnlyList<ResultColumn> Columns { get; init; } = [];

    public bool IsEnded => _ended;

    // Every row ReadAsync handed out, and every control statement, in order.
    public List<object?[]> RowsRead { get; } = [];

    public List<string> ControlSql { get; } = [];

    // What ControlAsync answers for a statement; by default one row with one NULL.
    public Func<string, QueryResultData> Control { get; set; } = _ => new QueryResultData { Columns = [], Rows = [[null]] };

    // When set, ControlAsync fails with this.
    public Exception? ControlFailure { get; set; }

    public Func<CancellationToken, Task<QueryResultData>>? PendingControl { get; set; }

    public int RunAhead { get; set; }

    // What ReadContextVariablesAsync answers; empty by default.
    public Func<QueryResultData>? ContextVariables { get; set; }

    public Task<QueryResultData> ReadContextVariablesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(ContextVariables?.Invoke() ?? new QueryResultData { Columns = [], Rows = [] });

    public int StopCount { get; private set; }

    public bool Disposed { get; private set; }

    public Task<DebugRead> ReadAsync(Func<object?[], bool>? stopAfter, int maxRows, CancellationToken pause)
    {
        var read = new List<object?[]>();
        while (read.Count < maxRows && !pause.IsCancellationRequested && !_ended)
        {
            if (!_rows.TryDequeue(out var row))
            {
                _ended = true;
                return Task.FromResult(new DebugRead(read, true, errorAfterRows));
            }

            read.Add(row);
            RowsRead.Add(row);
            if (stopAfter?.Invoke(row) == true)
                break;
        }

        return Task.FromResult(new DebugRead(read, _ended, null));
    }

    public Task<QueryResultData> ControlAsync(string sql, CancellationToken cancellationToken = default)
    {
        ControlSql.Add(sql);
        if (PendingControl is not null)
            return PendingControl(cancellationToken);
        return ControlFailure is not null ? Task.FromException<QueryResultData>(ControlFailure) : Task.FromResult(Control(sql));
    }

    public void Stop() => StopCount++;

    public void Dispose() => Disposed = true;
}
