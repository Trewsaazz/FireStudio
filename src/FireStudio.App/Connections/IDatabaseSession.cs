using FireStudio.Bridge;

namespace FireStudio.App.Connections;

// An open database connection as the app sees it. Dispose to disconnect.
public interface IDatabaseSession : IDisposable
{
    ConnectionSettings Settings { get; }
    // The local forwarded endpoint when an SSH transport is active, for native utilities only.
    ConnectionSettings TransportSettings => Settings;

    DatabaseDetails Details { get; }

    bool SupportsExecutionStats => false;

    // Lists the objects of one type without blocking the UI. Throws CoreException on failure.
    Task<IReadOnlyList<DatabaseObjectInfo>> ListObjectsAsync(
        DatabaseObjectType type, bool includeSystem = false, CancellationToken cancellationToken = default);

    // Extracts the database's schema through a separate attachment. Throws IOException on extraction failure.
    Task<string> ExtractMetadataAsync(CancellationToken cancellationToken = default);

    // Searches committed user metadata. Throws CoreException on database failure.
    Task<MetadataSearchData> SearchMetadataAsync(string text, int limit, CancellationToken cancellationToken = default);

    // Runs one SQL statement without blocking the UI (see DatabaseConnection.Execute). Parameters
    // are strings (converted by Firebird), byte arrays (BLOB/OCTETS values) or null.
    // Cancelling the token stops the statement in Firebird; the task then ends with
    // OperationCanceledException. Throws CoreException when Firebird rejects it.
    Task<QueryResultData> ExecuteAsync(
        string sql, IReadOnlyList<object?>? parameters = null, int maxRows = 0, CancellationToken cancellationToken = default);

    // Runs one SQL statement like ExecuteAsync, but a SELECT with more than maxRows rows keeps its
    // cursor open so the rest can be read in batches (see IQueryCursor). Cancelling works as for
    // ExecuteAsync. Throws CoreException when Firebird rejects it.
    Task<IQueryCursor> OpenQueryAsync(
        string sql, IReadOnlyList<object?>? parameters = null, int maxRows = 0, CancellationToken cancellationToken = default);

    // Prepares a statement without running it: the problem Firebird finds, or null when it prepares.
    // Throws CoreException (Connection) when the check itself could not be done.
    Task<SqlProblem?> CheckAsync(string sql, CancellationToken cancellationToken = default);

    // Prepares a statement in a read-only transaction and returns Firebird's plan text.
    // Throws CoreException if preparation or plan retrieval fails.
    Task<ExecutionPlanData> GetExecutionPlanAsync(string sql, CancellationToken cancellationToken = default);

    // Column names of a table's primary key, in key order; empty if it has none. Throws
    // CoreException on failure.
    Task<IReadOnlyList<string>> GetPrimaryKeyColumnsAsync(string table, CancellationToken cancellationToken = default);

    // Column names of a table that are in any of its foreign keys, each once; empty if it has none.
    // Throws CoreException on failure.
    Task<IReadOnlyList<string>> GetForeignKeyColumnsAsync(string table, CancellationToken cancellationToken = default);

    // What an object uses and what uses it (see DatabaseConnection.GetDependencies), without
    // blocking the UI. An object that does not exist has none. Throws CoreException on failure.
    Task<DependencyList> GetDependenciesAsync(DatabaseObjectType type, string name, CancellationToken cancellationToken = default);

    // Everything the properties viewer shows about the database (see DatabaseConnection.GetProperties),
    // read fresh each time, without blocking the UI. Throws CoreException on failure.
    Task<DatabaseProperties> GetPropertiesAsync(CancellationToken cancellationToken = default);

    // Every relation with its columns, every callable routine with its parameters, and the
    // packages (see DatabaseConnection.GetSchemaOutline): what SQL completion offers. Read fresh
    // each time without blocking the UI; SchemaCache keeps one per database. Throws CoreException
    // on failure.
    Task<SchemaOutline> GetSchemaOutlineAsync(CancellationToken cancellationToken = default);

    // Each reads one object's definition without blocking the UI. Throws CoreException if there
    // is no such object.
    Task<TableDefinition> DescribeTableAsync(string name, CancellationToken cancellationToken = default);

    Task<ViewDefinition> DescribeViewAsync(string name, CancellationToken cancellationToken = default);

    Task<IndexDefinition> DescribeIndexAsync(string name, CancellationToken cancellationToken = default);

    Task<DomainDefinition> DescribeDomainAsync(string name, CancellationToken cancellationToken = default);

    Task<ExceptionDefinition> DescribeExceptionAsync(string name, CancellationToken cancellationToken = default);

    Task<GeneratorDefinition> DescribeGeneratorAsync(string name, CancellationToken cancellationToken = default);

    Task<ProcedureDefinition> DescribeProcedureAsync(string name, CancellationToken cancellationToken = default);

    Task<ProcedureDefinition> DescribeProcedureAsync(string name, string? package, CancellationToken cancellationToken = default) =>
        DescribeProcedureAsync(name, cancellationToken);

    Task<FunctionDefinition> DescribeFunctionAsync(string name, string? package = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("DescribeFunctionAsync is not implemented by this session.");

    Task<PackageDefinition> DescribePackageAsync(string name, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("DescribePackageAsync is not implemented by this session.");

    Task<TriggerDefinition> DescribeTriggerAsync(string name, CancellationToken cancellationToken = default);

    // Begins a multi-statement transaction without blocking the UI. Throws CoreException on
    // failure to start.
    Task<IDatabaseTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default);

    // As above, with the given isolation (the one above is ReadCommitted). Its statements wait for
    // no locks: one that meets another transaction's uncommitted change fails at once.
    Task<IDatabaseTransaction> BeginTransactionAsync(TransactionIsolation isolation, CancellationToken cancellationToken = default);

    // Begins a read-only snapshot for repeatable reads. Throws CoreException on failure.
    Task<IDatabaseTransaction> BeginReadOnlySnapshotAsync(CancellationToken cancellationToken = default);

    // Opens another connection to the same database with the same settings, without blocking the
    // UI. The caller owns it. Throws CoreException if it cannot.
    Task<IDatabaseSession> OpenAnotherAsync(CancellationToken cancellationToken = default);

    // Starts a debug run of a selectable EXECUTE BLOCK (its `?` inputs bound to `parameters`, in order) on a connection of its own, in a transaction that
    // is never committed (see IDebugRun), without blocking the UI. On Firebird 4+ the statement and
    // session idle timeouts are switched off on that connection first, as a paused block would be killed
    // by them. The caller owns the run: Dispose rolls everything back. Throws CoreException when the
    // block does not prepare, or the connection or transaction cannot be had.
    Task<IDebugRun> StartDebugRunAsync(
        string blockSql, IReadOnlyList<object?> parameters, DebugRunOptions options, CancellationToken cancellationToken = default);

    // Drops the database this session is attached to and closes the session (like DROP DATABASE in
    // isql), without blocking the UI. Throws CoreException when Firebird refuses, e.g. while another
    // connection to the database is open (the session then stays open), and
    // OperationCanceledException when cancelled before it started.
    Task DropDatabaseAsync(CancellationToken cancellationToken = default);
}

// A query from IDatabaseSession.OpenQueryAsync. While IsFinished is false its cursor and its own
// transaction stay open; Dispose ends it (committed). One call at a time.
public interface IQueryCursor : IDisposable
{
    // The columns and the first batch of rows; Truncated when more rows were left.
    QueryResultData First { get; }

    // Whether every row has been read, or the query was closed, failed or cancelled.
    bool IsFinished { get; }

    // Reads up to count more rows without blocking the UI; fewer at the end, which finishes the
    // query; empty once finished. Cancelling the token ends the read early with the rows read so
    // far, the query still open; if it was cancelled before the read started, or Firebird itself was
    // interrupted (which ends the query), the task ends with OperationCanceledException. Throws
    // CoreException on failure.
    Task<IReadOnlyList<object?[]>> FetchAsync(int count, CancellationToken cancellationToken = default);
}

// A multi-statement transaction, from IDatabaseSession.BeginTransactionAsync. Held open until you
// call CommitAsync or RollbackAsync; disposing without either rolls everything back. A statement
// that fails or is cancelled undoes only itself: the transaction keeps its earlier work.
public interface IDatabaseTransaction : IDisposable
{
    // Runs one SQL statement within this transaction without blocking the UI; nothing is
    // committed. Throws CoreException when Firebird rejects it; cancelling the token stops the
    // statement (OperationCanceledException).
    Task<QueryResultData> ExecuteAsync(
        string sql, IReadOnlyList<object?>? parameters = null, int maxRows = 0, CancellationToken cancellationToken = default);

    // Runs one SQL statement like ExecuteAsync, keeping a SELECT's cursor open past maxRows rows so
    // the rest can be read in batches. Reading or closing the query commits nothing; CommitAsync
    // and RollbackAsync end it. Cancelling works as for ExecuteAsync.
    Task<IQueryCursor> OpenQueryAsync(string sql, int maxRows, CancellationToken cancellationToken = default);

    // As above. With ddlInOwnTransaction, a statement Firebird prepares as DDL (or SET GENERATOR)
    // runs in a transaction of its own that commits at once, as isql does with AUTODDL ON (its
    // result's StatementType says Ddl or SetGenerator); this transaction is left as it was, also
    // when that statement fails or is cancelled.
    Task<IQueryCursor> OpenQueryAsync(string sql, int maxRows, bool ddlInOwnTransaction, CancellationToken cancellationToken = default);

    // Commits everything run so far. Throws CoreException on failure.
    Task CommitAsync(CancellationToken cancellationToken = default);

    // Discards everything run so far. Throws CoreException on failure.
    Task RollbackAsync(CancellationToken cancellationToken = default);
}

// Opens database sessions. Abstracted so view models can be tested without a Firebird server.
public interface IDatabaseConnector
{
    // Connects without blocking the UI. Throws CoreException when Firebird refuses.
    Task<IDatabaseSession> ConnectAsync(ConnectionSettings settings, CancellationToken cancellationToken = default);

    // Creates a database (dialect 3) and connects to it, without blocking the UI. pageSize is in
    // bytes (4096, 8192, 16384 or 32768); defaultCharset is the database's default character set,
    // null for the connection's. Throws CoreException when Firebird refuses (e.g. the file exists).
    Task<IDatabaseSession> CreateDatabaseAsync(
        ConnectionSettings settings, int pageSize, string? defaultCharset, CancellationToken cancellationToken = default);
}
