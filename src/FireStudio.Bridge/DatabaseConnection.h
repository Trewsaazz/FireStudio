#pragma once

#include "QueryResultData.h"
#include "SchemaDefinitions.h"

namespace firestudio::core {
class Connection;
}

namespace FireStudio::Bridge {

ref class DatabaseTransaction;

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

// An open attachment to a Firebird database. Dispose it to disconnect.
// Methods may be called from any thread, one call at a time. Failures throw CoreException.
public ref class DatabaseConnection sealed
{
public:
    // Attaches to an existing database.
    static DatabaseConnection^ Open(ConnectionSettings^ settings);

    // Creates a new database and attaches to it.
    static DatabaseConnection^ Create(ConnectionSettings^ settings);

    // Disconnects, ignoring errors.
    ~DatabaseConnection();
    !DatabaseConnection();

    property bool IsOpen { bool get(); }

    DatabaseDetails^ GetDetails();

    // Lists the objects of one type, ordered by name; system objects only if asked for.
    System::Collections::Generic::IReadOnlyList<DatabaseObjectInfo^>^ ListObjects(DatabaseObjectType type, bool includeSystem);

    // Runs one SQL statement in its own transaction (committed on success). "?" placeholders take
    // the parameters in order: strings as text, byte arrays as raw bytes (BLOB and OCTETS
    // parameters), null for NULL. maxRows limits how many rows are read (0 = all);
    // QueryResultData.Truncated tells whether more were available.
    QueryResultData^ Execute(System::String^ sql, System::Collections::Generic::IList<System::Object^>^ parameters, int maxRows);

    // Column names of a table's (or view's) primary key, in key order; empty if it has none.
    System::Collections::Generic::IReadOnlyList<System::String^>^ GetPrimaryKeyColumns(System::String^ table);

    // Column names of a table that are in any of its foreign keys, each once; empty if it has none.
    System::Collections::Generic::IReadOnlyList<System::String^>^ GetForeignKeyColumns(System::String^ table);

    // Each reads one object's definition; throws CoreException if there is no such object.
    TableDefinition^ DescribeTable(System::String^ name);
    ViewDefinition^ DescribeView(System::String^ name);
    IndexDefinition^ DescribeIndex(System::String^ name);
    DomainDefinition^ DescribeDomain(System::String^ name);
    ExceptionDefinition^ DescribeException(System::String^ name);
    GeneratorDefinition^ DescribeGenerator(System::String^ name);

    // Begins a multi-statement transaction: run statements with DatabaseTransaction.Execute, then
    // Commit or Rollback explicitly - unlike Execute, nothing is committed until you say so.
    DatabaseTransaction^ BeginTransaction();

    // Disconnects, reporting errors as CoreException.
    void Close();

private:
    explicit DatabaseConnection(firestudio::core::Connection* connection);

    firestudio::core::Connection* _connection;
};

} // namespace FireStudio::Bridge
