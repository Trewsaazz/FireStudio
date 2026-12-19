using FireStudio.Bridge;

namespace FireStudio.App.Connections;

// Connects through the native core.
public sealed class FirebirdConnector : IDatabaseConnector
{
    public Task<IDatabaseSession> ConnectAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) =>
        OpenAsync(settings, DatabaseConnection.Open, cancellationToken);

    public Task<IDatabaseSession> CreateDatabaseAsync(
        ConnectionSettings settings, int pageSize, string? defaultCharset, CancellationToken cancellationToken = default) =>
        OpenAsync(settings, effective => DatabaseConnection.Create(effective, pageSize, defaultCharset), cancellationToken);

    private static async Task<IDatabaseSession> OpenAsync(ConnectionSettings settings,
        Func<ConnectionSettings, DatabaseConnection> attach, CancellationToken token)
    {
        var transport = await Task.Run(() => ConnectionTransport.OpenAsync(settings, token), token).ConfigureAwait(false);
        try
        {
            return await Task.Run<IDatabaseSession>(() =>
            {
                var connection = attach(transport.Effective);
                try
                {
                    token.ThrowIfCancellationRequested();
                    return new Session(connection, settings, connection.GetDetails(), transport);
                }
                catch { connection.Dispose(); throw; }
            }, token).ConfigureAwait(false);
        }
        catch
        {
            transport.Dispose();
            throw;
        }
    }

    private sealed class Session(DatabaseConnection connection, ConnectionSettings settings, DatabaseDetails details, ConnectionTransport transport)
        : IDatabaseSession
    {
        public ConnectionSettings Settings { get; } = settings;
        public ConnectionSettings TransportSettings => transport.Effective;

        public DatabaseDetails Details { get; } = details;

        public bool SupportsExecutionStats => true;

        public Task<IReadOnlyList<DatabaseObjectInfo>> ListObjectsAsync(
            DatabaseObjectType type, bool includeSystem = false, CancellationToken cancellationToken = default) =>
            Task.Run(() => connection.ListObjects(type, includeSystem), cancellationToken);

        public Task<string> ExtractMetadataAsync(CancellationToken cancellationToken = default) =>
            FirebirdMetadata.ExtractAsync(TransportSettings, AppContext.BaseDirectory, cancellationToken);

        public Task<MetadataSearchData> SearchMetadataAsync(string text, int limit, CancellationToken cancellationToken = default) =>
            Task.Run(() => Cancellable(() => connection.SearchMetadata(text, limit, cancellationToken), cancellationToken), cancellationToken);

        public Task<QueryResultData> ExecuteAsync(
            string sql, IReadOnlyList<object?>? parameters = null, int maxRows = 0, CancellationToken cancellationToken = default) =>
            Task.Run(() => Cancellable(() => connection.Execute(sql, parameters?.ToList() ?? [], maxRows, cancellationToken), cancellationToken),
                cancellationToken);

        public Task<IQueryCursor> OpenQueryAsync(
            string sql, IReadOnlyList<object?>? parameters = null, int maxRows = 0, CancellationToken cancellationToken = default) =>
            Task.Run<IQueryCursor>(
                () => new Cursor(Cancellable(() => connection.OpenQuery(sql, parameters?.ToList() ?? [], maxRows, cancellationToken), cancellationToken)),
                cancellationToken);

        public Task<IDatabaseSession> OpenAnotherAsync(CancellationToken cancellationToken = default) =>
            new FirebirdConnector().ConnectAsync(Settings, cancellationToken);

        public Task<SqlProblem?> CheckAsync(string sql, CancellationToken cancellationToken = default) =>
            Task.Run<SqlProblem?>(() => connection.Check(sql), cancellationToken);

        public Task<ExecutionPlanData> GetExecutionPlanAsync(string sql, CancellationToken cancellationToken = default) =>
            Task.Run(() => connection.GetExecutionPlan(sql), cancellationToken);

        public Task<IReadOnlyList<string>> GetPrimaryKeyColumnsAsync(string table, CancellationToken cancellationToken = default) =>
            Task.Run<IReadOnlyList<string>>(() => connection.GetPrimaryKeyColumns(table), cancellationToken);

        public Task<IReadOnlyList<string>> GetForeignKeyColumnsAsync(string table, CancellationToken cancellationToken = default) =>
            Task.Run<IReadOnlyList<string>>(() => connection.GetForeignKeyColumns(table), cancellationToken);

        public Task<DependencyList> GetDependenciesAsync(DatabaseObjectType type, string name, CancellationToken cancellationToken = default) =>
            Task.Run(() => connection.GetDependencies(type, name), cancellationToken);

        public Task<DatabaseProperties> GetPropertiesAsync(CancellationToken cancellationToken = default) =>
            Task.Run(connection.GetProperties, cancellationToken);

        public Task<SchemaOutline> GetSchemaOutlineAsync(CancellationToken cancellationToken = default) =>
            Task.Run(() => connection.GetSchemaOutline(), cancellationToken);

        public Task<TableDefinition> DescribeTableAsync(string name, CancellationToken cancellationToken = default) =>
            Task.Run(() => connection.DescribeTable(name), cancellationToken);

        public Task<ViewDefinition> DescribeViewAsync(string name, CancellationToken cancellationToken = default) =>
            Task.Run(() => connection.DescribeView(name), cancellationToken);

        public Task<IndexDefinition> DescribeIndexAsync(string name, CancellationToken cancellationToken = default) =>
            Task.Run(() => connection.DescribeIndex(name), cancellationToken);

        public Task<DomainDefinition> DescribeDomainAsync(string name, CancellationToken cancellationToken = default) =>
            Task.Run(() => connection.DescribeDomain(name), cancellationToken);

        public Task<ExceptionDefinition> DescribeExceptionAsync(string name, CancellationToken cancellationToken = default) =>
            Task.Run(() => connection.DescribeException(name), cancellationToken);

        public Task<GeneratorDefinition> DescribeGeneratorAsync(string name, CancellationToken cancellationToken = default) =>
            Task.Run(() => connection.DescribeGenerator(name), cancellationToken);

        public Task<ProcedureDefinition> DescribeProcedureAsync(string name, CancellationToken cancellationToken = default) =>
            Task.Run(() => connection.DescribeProcedure(name), cancellationToken);

        public Task<ProcedureDefinition> DescribeProcedureAsync(string name, string? package, CancellationToken cancellationToken = default) =>
            Task.Run(() => connection.DescribeProcedure(name, package), cancellationToken);

        public Task<FunctionDefinition> DescribeFunctionAsync(string name, string? package = null, CancellationToken cancellationToken = default) =>
            Task.Run(() => connection.DescribeFunction(name, package), cancellationToken);

        public Task<PackageDefinition> DescribePackageAsync(string name, CancellationToken cancellationToken = default) =>
            Task.Run(() => connection.DescribePackage(name), cancellationToken);

        public Task<TriggerDefinition> DescribeTriggerAsync(string name, CancellationToken cancellationToken = default) =>
            Task.Run(() => connection.DescribeTrigger(name), cancellationToken);

        public Task<IDatabaseTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default) =>
            BeginTransactionAsync(TransactionIsolation.ReadCommitted, cancellationToken);

        public Task<IDatabaseTransaction> BeginTransactionAsync(TransactionIsolation isolation, CancellationToken cancellationToken = default) =>
            Task.Run<IDatabaseTransaction>(() => new Transaction(connection.BeginTransaction(isolation, readOnly: false)), cancellationToken);

        public Task<IDatabaseTransaction> BeginReadOnlySnapshotAsync(CancellationToken cancellationToken = default) =>
            Task.Run<IDatabaseTransaction>(() => new Transaction(connection.BeginTransaction(TransactionIsolation.Snapshot, readOnly: true)), cancellationToken);

        public Task<IDebugRun> StartDebugRunAsync(
            string blockSql, IReadOnlyList<object?> parameters, DebugRunOptions options, CancellationToken cancellationToken = default) =>
            Task.Run<IDebugRun>(() =>
            {
                // A connection of its own: no editor, grid or explorer shares it, and nothing that commits (the
                // session's own execute and query paths) can reach the debug transaction.
                var debugConnection = DatabaseConnection.Open(TransportSettings);
                DatabaseTransaction? transaction = null;
                try
                {
                    if (Details.OdsMajor >= 13) // Firebird 3.0 has no such timeouts and would refuse the statements.
                    {
                        debugConnection.Execute("set statement timeout 0", [], 0);
                        debugConnection.Execute("set session idle timeout 0", [], 0);
                    }

                    var runAhead = 0;
                    if (!string.IsNullOrWhiteSpace(Settings.Host))
                        runAhead = ProbeRunAhead(debugConnection, cancellationToken);

                    transaction = debugConnection.BeginTransaction(options.Isolation, options.ReadOnly, options.LockWaitSeconds ?? -1);
                    var cursor = Cancellable(() => transaction.OpenPausedQuery(blockSql, parameters.ToList(), cancellationToken), cancellationToken);
                    return new DebugRun(debugConnection, transaction, cursor, runAhead);
                }
                catch
                {
                    transaction?.Dispose(); // Rolls back.
                    debugConnection.Dispose();
                    throw;
                }
            }, cancellationToken);

        public Task DropDatabaseAsync(CancellationToken cancellationToken = default) =>
            Task.Run(connection.Drop, cancellationToken);

        public void Dispose()
        {
            try { connection.Dispose(); } finally { transport.Dispose(); }
        }
    }

    // Wraps a native DatabaseTransaction, moving every call off the UI thread.
    // Runs work whose cancellation token stops it in Firebird (even just before it starts), turning
    // the resulting CoreException into the OperationCanceledException callers expect.
    private static T Cancellable<T>(Func<T> work, CancellationToken cancellationToken)
    {
        try
        {
            return work();
        }
        catch (CoreException ex) when (ex.Kind == CoreErrorKind.Cancelled && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(ex.Message, ex, cancellationToken);
        }
    }

    private static int ProbeRunAhead(DatabaseConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            using var probeTx = connection.BeginTransaction(TransactionIsolation.ReadCommitted, readOnly: true, -1);
            using var probeCursor = Cancellable(() => probeTx.OpenPausedQuery(
                "execute block returns (k integer) as declare i integer = 1; declare d integer; begin "
                + "while (i <= 5) do begin d = rdb$set_context('USER_TRANSACTION', 'FS$PROBE', i); k = i; suspend; i = i + 1; end end",
                [], cancellationToken), cancellationToken);
            var batch = probeCursor.Fetch(1, CancellationToken.None);
            if (batch.Count == 0)
                return 0;
            var check = probeTx.Execute("select cast(rdb$get_context('USER_TRANSACTION', 'FS$PROBE') as integer) from rdb$database", [], 0, cancellationToken);
            if (check.Rows.Count == 0 || check.Rows[0][0] is null)
                return 0;
            return Math.Max(0, Convert.ToInt32(check.Rows[0][0]) - 1);
        }
        catch (CoreException)
        {
            return 0;
        }
    }

    // A debug run: the block's cursor on its own transaction on its own connection. There is no commit
    // here; Dispose ends it all with a rollback.
    private sealed class DebugRun(DatabaseConnection connection, DatabaseTransaction transaction, QueryCursor cursor, int runAhead) : IDebugRun
    {
        private readonly object _gate = new(); // One read or control statement at a time; Dispose waits for it.
        private volatile bool _disposing;
        private bool _disposed;
        private object? _transactionId;

        public IReadOnlyList<ResultColumn> Columns => cursor.First.Columns;

        public bool IsEnded => cursor.IsFinished;

        public int RunAhead { get; } = runAhead;

        public Task<DebugRead> ReadAsync(Func<object?[], bool>? stopAfter, int maxRows, CancellationToken pause)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxRows, 1);
            return Task.Run(() =>
            {
                lock (_gate)
                {
                    var rows = new List<object?[]>();
                    try
                    {
                        while (rows.Count < maxRows && !pause.IsCancellationRequested && !_disposing && !cursor.IsFinished)
                        {
                            var batch = cursor.Fetch(1, CancellationToken.None);
                            if (batch.Count == 0)
                                break; // Only this read finds the end: reads are exact, never one ahead.
                            rows.Add(batch[0]);
                            if (stopAfter?.Invoke(batch[0]) == true)
                                break;
                        }
                        return new DebugRead(rows, cursor.IsFinished, null);
                    }
                    catch (CoreException ex)
                    {
                        // The rows before the error are the trace up to it; the transaction is still usable.
                        return new DebugRead(rows, true, ex);
                    }
                }
            });
        }

        public Task<QueryResultData> ControlAsync(string sql, CancellationToken cancellationToken = default) =>
            Task.Run(() =>
            {
                lock (_gate)
                    return Cancellable(() => transaction.Execute(sql, [], 0, cancellationToken), cancellationToken);
            }, cancellationToken);

        public Task<QueryResultData> ReadContextVariablesAsync(CancellationToken cancellationToken = default) =>
            Task.Run(() =>
            {
                lock (_gate)
                {
                    if (_transactionId is null)
                    {
                        var tx = Cancellable(() => transaction.Execute("select current_transaction from rdb$database", [], 0, cancellationToken), cancellationToken);
                        if (tx.Rows.Count > 0 && tx.Rows[0][0] is not null)
                            _transactionId = Convert.ToString(tx.Rows[0][0], System.Globalization.CultureInfo.InvariantCulture);
                    }

                    // A fresh read-only transaction takes a current MON$ snapshot instead of the debug transaction's frozen one.
                    using var snapshot = connection.BeginTransaction(TransactionIsolation.ReadCommitted, readOnly: true, -1);
                    return Cancellable(() => snapshot.Execute(
                        "select case when mon$transaction_id is null then 'USER_SESSION' else 'USER_TRANSACTION' end, "
                        + "mon$variable_name, mon$variable_value "
                        + "from mon$context_variables "
                        + "where (mon$attachment_id = current_connection and mon$transaction_id is null) "
                        + "or mon$transaction_id = ? "
                        + "order by mon$transaction_id nulls first, mon$variable_name",
                        [_transactionId], 0, cancellationToken), cancellationToken);
                }
            }, cancellationToken);

        public void Stop() => connection.Cancel();

        public void Dispose()
        {
            _disposing = true;
            connection.Cancel(); // A statement the engine is running at this moment ends now.
            lock (_gate)
            {
                if (_disposed)
                    return;
                _disposed = true;
                cursor.Dispose();
                try
                {
                    transaction.Rollback();
                }
                catch (CoreException)
                {
                    // Disposing it below rolls back all the same.
                }
                transaction.Dispose();
                connection.Dispose();
            }
        }
    }

    private sealed class Cursor(QueryCursor cursor) : IQueryCursor
    {
        public QueryResultData First => cursor.First;

        public bool IsFinished => cursor.IsFinished;

        public Task<IReadOnlyList<object?[]>> FetchAsync(int count, CancellationToken cancellationToken = default) =>
            Task.Run<IReadOnlyList<object?[]>>(() => Cancellable(() => cursor.Fetch(count, cancellationToken), cancellationToken), cancellationToken);

        public void Dispose() => cursor.Dispose();
    }

    private sealed class Transaction(DatabaseTransaction transaction) : IDatabaseTransaction
    {
        public Task<QueryResultData> ExecuteAsync(
            string sql, IReadOnlyList<object?>? parameters = null, int maxRows = 0, CancellationToken cancellationToken = default) =>
            Task.Run(() => Cancellable(() => transaction.Execute(sql, parameters?.ToList() ?? [], maxRows, cancellationToken), cancellationToken),
                cancellationToken);

        public Task<IQueryCursor> OpenQueryAsync(string sql, int maxRows, CancellationToken cancellationToken = default) =>
            OpenQueryAsync(sql, maxRows, ddlInOwnTransaction: false, cancellationToken);

        public Task<IQueryCursor> OpenQueryAsync(string sql, int maxRows, bool ddlInOwnTransaction, CancellationToken cancellationToken = default) =>
            Task.Run<IQueryCursor>(
                () => new Cursor(Cancellable(() => transaction.OpenQuery(sql, [], maxRows, ddlInOwnTransaction, cancellationToken), cancellationToken)),
                cancellationToken);

        public Task CommitAsync(CancellationToken cancellationToken = default) =>
            Task.Run(transaction.Commit, cancellationToken);

        public Task RollbackAsync(CancellationToken cancellationToken = default) =>
            Task.Run(transaction.Rollback, cancellationToken);

        public void Dispose() => transaction.Dispose();
    }
}
