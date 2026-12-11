using FireStudio.Bridge;

namespace FireStudio.App.Connections;

// Connects through the native core.
public sealed class FirebirdConnector : IDatabaseConnector
{
    public Task<IDatabaseSession> ConnectAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) =>
        // Attaching is a blocking network call, so it runs off the UI thread.
        Task.Run(() => Wrap(DatabaseConnection.Open(settings), settings), cancellationToken);

    public Task<IDatabaseSession> CreateDatabaseAsync(
        ConnectionSettings settings, int pageSize, string? defaultCharset, CancellationToken cancellationToken = default) =>
        Task.Run(() => Wrap(DatabaseConnection.Create(settings, pageSize, defaultCharset), settings), cancellationToken);

    private static IDatabaseSession Wrap(DatabaseConnection connection, ConnectionSettings settings)
    {
        try
        {
            return new Session(connection, settings, connection.GetDetails());
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private sealed class Session(DatabaseConnection connection, ConnectionSettings settings, DatabaseDetails details)
        : IDatabaseSession
    {
        public ConnectionSettings Settings { get; } = settings;

        public DatabaseDetails Details { get; } = details;

        public Task<IReadOnlyList<DatabaseObjectInfo>> ListObjectsAsync(
            DatabaseObjectType type, bool includeSystem = false, CancellationToken cancellationToken = default) =>
            Task.Run(() => connection.ListObjects(type, includeSystem), cancellationToken);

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

        public Task<TriggerDefinition> DescribeTriggerAsync(string name, CancellationToken cancellationToken = default) =>
            Task.Run(() => connection.DescribeTrigger(name), cancellationToken);

        public Task<IDatabaseTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default) =>
            BeginTransactionAsync(TransactionIsolation.ReadCommitted, cancellationToken);

        public Task<IDatabaseTransaction> BeginTransactionAsync(TransactionIsolation isolation, CancellationToken cancellationToken = default) =>
            Task.Run<IDatabaseTransaction>(() => new Transaction(connection.BeginTransaction(isolation, readOnly: false)), cancellationToken);

        public Task DropDatabaseAsync(CancellationToken cancellationToken = default) =>
            Task.Run(connection.Drop, cancellationToken);

        public void Dispose() => connection.Dispose();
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
