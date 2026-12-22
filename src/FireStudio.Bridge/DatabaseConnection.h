#pragma once

#include "QueryResultData.h"
#include "SchemaDefinitions.h"

namespace firestudio::core {
class Connection;
}

namespace FireStudio::Bridge {

ref class DatabaseTransaction;
ref class QueryCursor;

public enum class WireEncryptionMode { Default, Enabled, Required, Disabled };

// App-owned SSH transport settings. The native driver receives the forwarded endpoint instead.
public ref class SshConnectionSettings sealed
{
public:
    property System::String^ Host;
    property int Port;
    property System::String^ User;
    property System::String^ KeyFile;
    property System::String^ Secret;
    property System::String^ Fingerprint;
};

// Where and how to connect. Mirrors firestudio::core::ConnectionParameters.
public ref class ConnectionSettings
{
public:
    ConnectionSettings()
    {
        Port = 3050;
        Charset = "UTF8";
    }

    // Server host name or IP. Empty opens the database locally (embedded).
    property System::String^ Host;
    property int Port;

    // Database file path on the server, or an alias.
    property System::String^ Database;

    property System::String^ User;
    property System::String^ Password;
    property System::String^ Role;
    property System::String^ Charset;
    property bool ReadOnly;
    property WireEncryptionMode WireEncryption;
    property System::String^ AuthClient;
    property int ConnectionTimeoutSeconds;
    property SshConnectionSettings^ Ssh;
};

// Mirrors firestudio::core::ObjectType.
public enum class DatabaseObjectType
{
    Table,
    View,
    Procedure,
    Function,
    Package,
    Trigger,
    Generator,
    Domain,
    Exception,
    Role,
    Index,
};

// One database object. Mirrors firestudio::core::DatabaseObject.
public ref class DatabaseObjectInfo sealed
{
public:
    property DatabaseObjectType Type;
    property System::String^ Name;

    // The table or view an index or trigger belongs to; empty otherwise.
    property System::String^ Parent;

    property System::String^ Description;
    property bool IsSystem;

    // E.g. "unique", "inactive", "global temporary", "legacy UDF".
    property System::Collections::Generic::IReadOnlyList<System::String^>^ Flags;
};

public enum class MetadataField { Name, Description, Definition, Column, DefaultValue, Expression, Constraint, Parameter };

public ref class MetadataMatchData sealed
{
public:
    property DatabaseObjectType Type;
    property System::String^ Name;
    property System::String^ Parent;
    property System::String^ Member;
    property MetadataField Field;
    property System::String^ Excerpt;
};

public ref class MetadataSearchData sealed
{
public:
    property System::Collections::Generic::IReadOnlyList<MetadataMatchData^>^ Matches;
    property bool HasMore;
};

// How one object depends on another, read from the dependent's side. Mirrors
// firestudio::core::DependencyKind.
public enum class DependencyKind
{
    // Its code or definition refers to the other object.
    Reference,

    // Its foreign key Via references the other table.
    ForeignKey,

    // Its column Via is based on the other object, a domain.
    Column,

    // Its CHECK constraint Via refers to the other object.
    CheckConstraint,

    // Its computed column Via refers to the other object.
    ComputedColumn,

    // It is a trigger on the other object.
    Trigger,

    // It is an index on the other object.
    Index,
};

// The object on the other side of a dependency. Mirrors firestudio::core::Dependency.
public ref class DependencyInfo sealed
{
public:
    property DatabaseObjectType Type;
    property System::String^ Name;

    // The table or view of a trigger or index; empty otherwise.
    property System::String^ Parent;

    property DependencyKind Kind;

    // The constraint or column the dependency goes through; empty for Reference, Trigger, Index.
    property System::String^ Via;

    // The depended-on object's columns (or package routines) involved; empty for the whole object.
    property System::Collections::Generic::IReadOnlyList<System::String^>^ Parts;
};

// Both sides of an object's dependencies. Mirrors firestudio::core::Dependencies.
public ref class DependencyList sealed
{
public:
    // What the object depends on.
    property System::Collections::Generic::IReadOnlyList<DependencyInfo^>^ Uses;

    // What depends on the object.
    property System::Collections::Generic::IReadOnlyList<DependencyInfo^>^ UsedBy;
};

// Facts about an open database. Mirrors firestudio::core::DatabaseInfo.
public ref class DatabaseDetails sealed
{
public:
    property System::String^ ServerVersion;
    property int OdsMajor;
    property int OdsMinor;
    property int PageSize;
    property int SqlDialect;
};

// Who may attach to the database. Mirrors firestudio::core::ShutdownMode.
public enum class ShutdownMode
{
    Online,
    Multi,
    Single,
    Full,
};

// The nbackup state. Mirrors firestudio::core::BackupState.
public enum class BackupState
{
    Normal,
    Stalled,
    Merge,
};

// Replication. Mirrors firestudio::core::ReplicaMode.
public enum class ReplicaMode
{
    None,
    ReadOnly,
    ReadWrite,
};

// One secondary file of a multi-file database. Mirrors firestudio::core::SecondaryFile.
public ref class SecondaryFileInfo sealed
{
public:
    property System::String^ Name;
    property long long StartPage;

    // In pages; 0 when the file has no fixed length.
    property long long Length;
};

// What the properties viewer shows about a database. Mirrors firestudio::core::DatabaseProperties;
// the nullable properties are only known for Firebird 4 and newer (null for an ODS 12 database).
public ref class DatabaseProperties sealed
{
public:
    // General
    property System::String^ EngineVersion;
    property System::String^ ServerVersion;
    property int OdsMajor;
    property int OdsMinor;
    property int SqlDialect;
    property System::String^ CharacterSet;
    property System::String^ Owner;
    property System::Nullable<System::DateTime> Created;
    property System::String^ Description;
    property System::String^ Guid;
    property System::Nullable<bool> SqlSecurityDefiner;

    // Storage
    property System::String^ File;
    property int PageSize;
    property long long Pages;
    property long long Size;
    property long long PageBuffers;
    property bool ReserveSpace;
    property bool ForcedWrites;
    property bool ReadOnly;
    property System::Collections::Generic::IReadOnlyList<SecondaryFileInfo^>^ SecondaryFiles;

    // State
    property ShutdownMode Shutdown;
    property BackupState Backup;
    property System::Nullable<ReplicaMode> Replica;
    property long long Linger;

    // Transactions
    property long long NextTransaction;
    property long long OldestActive;
    property long long OldestSnapshot;
    property long long OldestInteresting;
    property long long SweepInterval;
};

// An open attachment to a Firebird database. Dispose it to disconnect.
// Methods may be called from any thread, one call at a time. Failures throw CoreException.
// How much of other transactions' work an explicit transaction sees.
public enum class TransactionIsolation
{
    // Each statement sees what was committed when it started.
    ReadCommitted,
    // The whole transaction sees the database as it was when it started.
    Snapshot,
    // Snapshot, and the tables it reads cannot be changed by others until it ends.
    SnapshotTableStability,
};

// What DatabaseConnection.Check found wrong with a statement. Mirrors firestudio::core::ProblemKind.
public enum class SqlProblemKind
{
    // It does not parse.
    Syntax,
    // It names a table, column, procedure or other object that does not exist.
    UnknownObject,
    // Anything else Firebird reports when preparing it.
    Other,
};

public ref class SqlProblem sealed
{
public:
    property SqlProblemKind Kind;

    // Firebird's own text.
    property System::String^ Message;

    property int SqlCode;

    // Where Firebird says the problem is: 1-based line and column, the column counted in UTF-8
    // bytes. 0 when it does not say.
    property int Line;
    property int Column;
};

public ref class ExecutionPlanData sealed
{
public:
    property System::String^ Detailed;
    property System::String^ Compact;
};

public ref class DatabaseConnection sealed
{
public:
    // Attaches to an existing database.
    static DatabaseConnection^ Open(ConnectionSettings^ settings);

    // Creates a new database (dialect 3, 16 KB pages, the connection's character set as its
    // default) and attaches to it.
    static DatabaseConnection^ Create(ConnectionSettings^ settings);

    // As above, with the page size in bytes (4096, 8192, 16384 or 32768; 0: the core's default)
    // and the database's default character set (null or empty: the connection's).
    static DatabaseConnection^ Create(ConnectionSettings^ settings, int pageSize, System::String^ defaultCharset);

    // Disconnects, ignoring errors.
    ~DatabaseConnection();
    !DatabaseConnection();

    property bool IsOpen { bool get(); }

    DatabaseDetails^ GetDetails();

    // Reads everything the properties viewer shows (engine, ODS, character set, size, state, ...).
    DatabaseProperties^ GetProperties();

    // Lists the objects of one type, ordered by name; system objects only if asked for.
    System::Collections::Generic::IReadOnlyList<DatabaseObjectInfo^>^ ListObjects(DatabaseObjectType type, bool includeSystem);

    MetadataSearchData^ SearchMetadata(System::String^ text, int limit, System::Threading::CancellationToken cancellationToken);

    // Runs one SQL statement in its own transaction (committed on success). "?" placeholders take
    // the parameters in order: strings as text, byte arrays as raw bytes (BLOB and OCTETS
    // parameters), null for NULL. maxRows limits how many rows are read (0 = all);
    // QueryResultData.Truncated tells whether more were available.
    QueryResultData^ Execute(System::String^ sql, System::Collections::Generic::IList<System::Object^>^ parameters, int maxRows);

    // As above; cancelling the token stops this statement (a CoreException of kind Cancelled),
    // even when it is cancelled just before the statement starts.
    QueryResultData^ Execute(System::String^ sql, System::Collections::Generic::IList<System::Object^>^ parameters, int maxRows,
        System::Threading::CancellationToken cancellationToken);

    // Runs one SQL statement like Execute, but a SELECT with more than maxRows rows keeps its
    // cursor open to read the rest in batches (see QueryCursor) instead of stopping there.
    // QueryCursor.First holds what Execute would return. Cancelling the token works as for Execute.
    QueryCursor^ OpenQuery(System::String^ sql, System::Collections::Generic::IList<System::Object^>^ parameters,
        int maxRows, System::Threading::CancellationToken cancellationToken);

    // Stops the statement Execute is running on another thread: that Execute then throws a
    // CoreException of kind Cancelled. Callable from any thread; does nothing when no statement runs
    // or the connection is disposed. Never throws.
    void Cancel();

    // Column names of a table's (or view's) primary key, in key order; empty if it has none.
    System::Collections::Generic::IReadOnlyList<System::String^>^ GetPrimaryKeyColumns(System::String^ table);

    // Column names of a table that are in any of its foreign keys, each once; empty if it has none.
    System::Collections::Generic::IReadOnlyList<System::String^>^ GetForeignKeyColumns(System::String^ table);

    // What an object uses and what uses it, each ordered by type, then name.
    DependencyList^ GetDependencies(DatabaseObjectType type, System::String^ name);

    // Every relation with its columns, every callable routine with its parameters, and the
    // packages: what SQL completion offers. Throws CoreException on failure.
    SchemaOutline^ GetSchemaOutline();

    // Each reads one object's definition; throws CoreException if there is no such object.
    TableDefinition^ DescribeTable(System::String^ name);
    ViewDefinition^ DescribeView(System::String^ name);
    IndexDefinition^ DescribeIndex(System::String^ name);
    DomainDefinition^ DescribeDomain(System::String^ name);
    ExceptionDefinition^ DescribeException(System::String^ name);
    GeneratorDefinition^ DescribeGenerator(System::String^ name);
    ProcedureDefinition^ DescribeProcedure(System::String^ name);
    ProcedureDefinition^ DescribeProcedure(System::String^ name, System::String^ package);
    FunctionDefinition^ DescribeFunction(System::String^ name);
    FunctionDefinition^ DescribeFunction(System::String^ name, System::String^ package);
    PackageDefinition^ DescribePackage(System::String^ name);
    TriggerDefinition^ DescribeTrigger(System::String^ name);

    // Begins a multi-statement transaction: run statements with DatabaseTransaction.Execute, then
    // Commit or Rollback explicitly - unlike Execute, nothing is committed until you say so.
    DatabaseTransaction^ BeginTransaction();

    // As above, with the given isolation; a read-only transaction refuses to change anything.
    // Its statements wait for no locks: one that meets another transaction's uncommitted change
    // fails at once.
    DatabaseTransaction^ BeginTransaction(TransactionIsolation isolation, bool readOnly);

    // As above, but a statement that meets another transaction's lock waits for it, lockWaitSeconds
    // long (0 for as long as it takes) instead of failing at once. A negative value waits for nothing.
    DatabaseTransaction^ BeginTransaction(TransactionIsolation isolation, bool readOnly, int lockWaitSeconds);

    // Prepares a statement without running it: the problem Firebird finds with it, or null when it
    // prepares. Throws CoreException (Connection) when the check could not be done.
    SqlProblem^ Check(System::String^ sql);

    // Returns Firebird's estimated plans for a statement without executing it.
    ExecutionPlanData^ GetExecutionPlan(System::String^ sql);

    // Disconnects, reporting errors as CoreException.
    void Close();

    // Drops the database this connection is attached to, and disconnects: the file is gone. Throws
    // CoreException (Database) when Firebird refuses, e.g. while another attachment is open (the
    // connection then stays open and usable), and ObjectDisposedException once disposed.
    void Drop();

internal:
    // Enters a native call against _connection. Throws ObjectDisposedException once disposed.
    firestudio::core::Connection* Enter();

    // Non-throwing Enter: returns nullptr once disposed. Used by Cancel, IsOpen and Close.
    firestudio::core::Connection* TryEnter();

    // Keeps _connection alive during child cleanup even after Dispose started, as long as
    // _connection has not yet been deleted. Must be paired with Leave() when true.
    bool TryPinForCleanup();

    // Releases a slot acquired by Enter, TryEnter, or TryPinForCleanup; after Dispose, the
    // last caller out deletes the native connection.
    void Leave();

private:
    explicit DatabaseConnection(firestudio::core::Connection* connection);

    firestudio::core::Connection* _connection;
    System::Object^ _gate;
    int _inFlight;
    bool _disposed;
};

} // namespace FireStudio::Bridge
