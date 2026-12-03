using FireStudio.Bridge;

namespace FireStudio.App.Connections;

// An open database connection as the app sees it. Dispose to disconnect.
public interface IDatabaseSession : IDisposable
{
    ConnectionSettings Settings { get; }

    DatabaseDetails Details { get; }

    // Lists the objects of one type without blocking the UI. Throws CoreException on failure.
    Task<IReadOnlyList<DatabaseObjectInfo>> ListObjectsAsync(
        DatabaseObjectType type, bool includeSystem = false, CancellationToken cancellationToken = default);

    // Runs one SQL statement without blocking the UI (see DatabaseConnection.Execute). Parameters
    // are strings (converted by Firebird), byte arrays (BLOB/OCTETS values) or null.
    // Cancelling the token stops the statement in Firebird; the task then ends with
    // OperationCanceledException. Throws CoreException when Firebird rejects it.
    Task<QueryResultData> ExecuteAsync(
        string sql, IReadOnlyList<object?>? parameters = null, int maxRows = 0, CancellationToken cancellationToken = default);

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

    // Each reads one object's definition without blocking the UI. Throws CoreException if there
    // is no such object.
    Task<TableDefinition> DescribeTableAsync(string name, CancellationToken cancellationToken = default);

    Task<ViewDefinition> DescribeViewAsync(string name, CancellationToken cancellationToken = default);

    Task<IndexDefinition> DescribeIndexAsync(string name, CancellationToken cancellationToken = default);

    Task<DomainDefinition> DescribeDomainAsync(string name, CancellationToken cancellationToken = default);

    Task<ExceptionDefinition> DescribeExceptionAsync(string name, CancellationToken cancellationToken = default);

    Task<GeneratorDefinition> DescribeGeneratorAsync(string name, CancellationToken cancellationToken = default);

    // Begins a multi-statement transaction without blocking the UI. Throws CoreException on
    // failure to start.
    Task<IDatabaseTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default);

    // Opens another connection to the same database with the same settings, without blocking the
    // UI. The caller owns it. Throws CoreException if it cannot.
    Task<IDatabaseSession> OpenAnotherAsync(CancellationToken cancellationToken = default);
}

// A multi-statement transaction, from IDatabaseSession.BeginTransactionAsync. Held open until you
// call CommitAsync or RollbackAsync; disposing without either rolls everything back.
public interface IDatabaseTransaction : IDisposable
{
    // Runs one SQL statement within this transaction without blocking the UI; nothing is
    // committed. Throws CoreException when Firebird rejects it.
    Task<QueryResultData> ExecuteAsync(
        string sql, IReadOnlyList<object?>? parameters = null, int maxRows = 0, CancellationToken cancellationToken = default);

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
}
