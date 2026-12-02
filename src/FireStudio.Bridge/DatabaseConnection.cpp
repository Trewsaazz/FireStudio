#include "DatabaseConnection.h"
#include "CoreErrors.h"
#include "DatabaseTransaction.h"
#include "Interop.h"
#include "QueryResultConversion.h"
#include "SchemaConversion.h"

#include <firestudio/core/connection.h>
#include <firestudio/core/dependencies.h>
#include <firestudio/core/metadata.h>
#include <firestudio/core/query.h>
#include <firestudio/core/schema.h>

namespace {

using namespace FireStudio::Bridge;

firestudio::core::ConnectionParameters ToNative(ConnectionSettings^ settings)
{
    if (settings == nullptr)
        throw gcnew System::ArgumentNullException("settings");
    if (settings->Port < 1 || settings->Port > 65535)
        throw gcnew System::ArgumentOutOfRangeException("settings", settings->Port, "Port must be between 1 and 65535.");

    firestudio::core::ConnectionParameters parameters;
    parameters.host = Interop::ToNative(settings->Host);
    parameters.port = static_cast<std::uint16_t>(settings->Port);
    parameters.database = Interop::ToNative(settings->Database);
    parameters.user = Interop::ToNative(settings->User);
    parameters.password = Interop::ToNative(settings->Password);
    parameters.role = Interop::ToNative(settings->Role);
    parameters.charset = Interop::ToNative(settings->Charset);
    return parameters;
}

System::Collections::Generic::IReadOnlyList<DependencyInfo^>^ ToManagedDependencies(const std::vector<firestudio::core::Dependency>& list)
{
    auto result = gcnew System::Collections::Generic::List<DependencyInfo^>(static_cast<int>(list.size()));
    for (const auto& dependency : list)
    {
        auto parts = gcnew System::Collections::Generic::List<System::String^>(static_cast<int>(dependency.parts.size()));
        for (const auto& part : dependency.parts)
            parts->Add(Interop::ToManaged(part));

        auto info = gcnew DependencyInfo();
        info->Type = static_cast<DatabaseObjectType>(static_cast<int>(dependency.type));
        info->Name = Interop::ToManaged(dependency.name);
        info->Parent = Interop::ToManaged(dependency.parent);
        info->Kind = static_cast<DependencyKind>(static_cast<int>(dependency.kind));
        info->Via = Interop::ToManaged(dependency.via);
        info->Parts = parts->AsReadOnly();
        result->Add(info);
    }
    return result->AsReadOnly();
}

// Runs one of the core's describe_* functions on a name and converts what it returns.
template <typename Definition>
auto DescribeObject(firestudio::core::Connection* connection, System::String^ name,
    Definition (*describe)(firestudio::core::Connection&, std::string_view))
{
    if (connection == nullptr)
        throw gcnew System::ObjectDisposedException("DatabaseConnection");
    if (name == nullptr)
        throw gcnew System::ArgumentNullException("name");

    const auto native = Interop::ToNative(name);
    try
    {
        return ToManaged(describe(*connection, native));
    }
    catch (const std::exception& e)
    {
        throw ToManagedException(e);
    }
}

} // namespace

namespace FireStudio::Bridge {

DatabaseConnection::DatabaseConnection(firestudio::core::Connection* connection)
    : _connection(connection)
{
}

DatabaseConnection^ DatabaseConnection::Open(ConnectionSettings^ settings)
{
    const auto parameters = ToNative(settings);
    try
    {
        return gcnew DatabaseConnection(firestudio::core::Connection::open(parameters).release());
    }
    catch (const std::exception& e)
    {
        throw ToManagedException(e);
    }
}

DatabaseConnection^ DatabaseConnection::Create(ConnectionSettings^ settings)
{
    const auto parameters = ToNative(settings);
    try
    {
        return gcnew DatabaseConnection(firestudio::core::Connection::create(parameters).release());
    }
    catch (const std::exception& e)
    {
        throw ToManagedException(e);
    }
}

DatabaseConnection::~DatabaseConnection()
{
    this->!DatabaseConnection();
}

DatabaseConnection::!DatabaseConnection()
{
    // The native destructor detaches and swallows errors.
    delete _connection;
    _connection = nullptr;
}

bool DatabaseConnection::IsOpen::get()
{
    return _connection != nullptr && _connection->is_open();
}

DatabaseDetails^ DatabaseConnection::GetDetails()
{
    if (_connection == nullptr)
        throw gcnew System::ObjectDisposedException("DatabaseConnection");

    try
    {
        const auto info = _connection->info();

        auto details = gcnew DatabaseDetails();
        details->ServerVersion = Interop::ToManaged(info.server_version);
        details->OdsMajor = info.ods_major;
        details->OdsMinor = info.ods_minor;
        details->PageSize = info.page_size;
        details->SqlDialect = info.sql_dialect;
        return details;
    }
    catch (const std::exception& e)
    {
        throw ToManagedException(e);
    }
}

System::Collections::Generic::IReadOnlyList<DatabaseObjectInfo^>^ DatabaseConnection::ListObjects(
    DatabaseObjectType type, bool includeSystem)
{
    if (_connection == nullptr)
        throw gcnew System::ObjectDisposedException("DatabaseConnection");

    try
    {
        const auto objects = firestudio::core::list_objects(
            *_connection, static_cast<firestudio::core::ObjectType>(static_cast<int>(type)), includeSystem);

        auto result = gcnew System::Collections::Generic::List<DatabaseObjectInfo^>(static_cast<int>(objects.size()));
        for (const auto& object : objects)
        {
            auto flags = gcnew System::Collections::Generic::List<System::String^>();
            for (const auto& flag : object.flags)
                flags->Add(Interop::ToManaged(flag));

            auto info = gcnew DatabaseObjectInfo();
            info->Type = type;
            info->Name = Interop::ToManaged(object.name);
            info->Parent = Interop::ToManaged(object.parent);
            info->Description = Interop::ToManaged(object.description);
            info->IsSystem = object.is_system;
            info->Flags = flags->AsReadOnly();
            result->Add(info);
        }
        return result->AsReadOnly();
    }
    catch (const std::exception& e)
    {
        throw ToManagedException(e);
    }
}

QueryResultData^ DatabaseConnection::Execute(
    System::String^ sql, System::Collections::Generic::IList<System::Object^>^ parameters, int maxRows)
{
    if (_connection == nullptr)
        throw gcnew System::ObjectDisposedException("DatabaseConnection");
    if (sql == nullptr)
        throw gcnew System::ArgumentNullException("sql");
    if (maxRows < 0)
        throw gcnew System::ArgumentOutOfRangeException("maxRows");

    const auto native = ToNativeParameters(parameters);

    firestudio::core::QueryOptions options;
    if (maxRows > 0)
        options.max_rows = static_cast<std::size_t>(maxRows);

    const auto text = Interop::ToNative(sql);
    try
    {
        return ToManagedQueryResult(_connection->execute(text, native, options));
    }
    catch (const std::exception& e)
    {
        throw ToManagedException(e);
    }
}

System::Collections::Generic::IReadOnlyList<System::String^>^ DatabaseConnection::GetPrimaryKeyColumns(System::String^ table)
{
    if (_connection == nullptr)
        throw gcnew System::ObjectDisposedException("DatabaseConnection");
    if (table == nullptr)
        throw gcnew System::ArgumentNullException("table");

    try
    {
        const auto columns = firestudio::core::get_primary_key_columns(*_connection, Interop::ToNative(table));

        auto result = gcnew System::Collections::Generic::List<System::String^>(static_cast<int>(columns.size()));
        for (const auto& column : columns)
            result->Add(Interop::ToManaged(column));
        return result->AsReadOnly();
    }
    catch (const std::exception& e)
    {
        throw ToManagedException(e);
    }
}

System::Collections::Generic::IReadOnlyList<System::String^>^ DatabaseConnection::GetForeignKeyColumns(System::String^ table)
{
    if (_connection == nullptr)
        throw gcnew System::ObjectDisposedException("DatabaseConnection");
    if (table == nullptr)
        throw gcnew System::ArgumentNullException("table");

    try
    {
        const auto columns = firestudio::core::get_foreign_key_columns(*_connection, Interop::ToNative(table));

        auto result = gcnew System::Collections::Generic::List<System::String^>(static_cast<int>(columns.size()));
        for (const auto& column : columns)
            result->Add(Interop::ToManaged(column));
        return result->AsReadOnly();
    }
    catch (const std::exception& e)
    {
        throw ToManagedException(e);
    }
}

DependencyList^ DatabaseConnection::GetDependencies(DatabaseObjectType type, System::String^ name)
{
    if (_connection == nullptr)
        throw gcnew System::ObjectDisposedException("DatabaseConnection");
    if (name == nullptr)
        throw gcnew System::ArgumentNullException("name");

    try
    {
        const auto dependencies = firestudio::core::get_dependencies(
            *_connection, static_cast<firestudio::core::ObjectType>(static_cast<int>(type)), Interop::ToNative(name));

        auto result = gcnew DependencyList();
        result->Uses = ToManagedDependencies(dependencies.uses);
        result->UsedBy = ToManagedDependencies(dependencies.used_by);
        return result;
    }
    catch (const std::exception& e)
    {
        throw ToManagedException(e);
    }
}

TableDefinition^ DatabaseConnection::DescribeTable(System::String^ name)
{
    return DescribeObject(_connection, name, &firestudio::core::describe_table);
}

ViewDefinition^ DatabaseConnection::DescribeView(System::String^ name)
{
    return DescribeObject(_connection, name, &firestudio::core::describe_view);
}

IndexDefinition^ DatabaseConnection::DescribeIndex(System::String^ name)
{
    return DescribeObject(_connection, name, &firestudio::core::describe_index);
}

DomainDefinition^ DatabaseConnection::DescribeDomain(System::String^ name)
{
    return DescribeObject(_connection, name, &firestudio::core::describe_domain);
}

ExceptionDefinition^ DatabaseConnection::DescribeException(System::String^ name)
{
    return DescribeObject(_connection, name, &firestudio::core::describe_exception);
}

GeneratorDefinition^ DatabaseConnection::DescribeGenerator(System::String^ name)
{
    return DescribeObject(_connection, name, &firestudio::core::describe_generator);
}

DatabaseTransaction^ DatabaseConnection::BeginTransaction()
{
    if (_connection == nullptr)
        throw gcnew System::ObjectDisposedException("DatabaseConnection");

    try
    {
        return gcnew DatabaseTransaction(_connection->begin_transaction().release());
    }
    catch (const std::exception& e)
    {
        throw ToManagedException(e);
    }
}

void DatabaseConnection::Close()
{
    if (_connection == nullptr)
        return;

    try
    {
        _connection->close();
    }
    catch (const std::exception& e)
    {
        throw ToManagedException(e);
    }
}

} // namespace FireStudio::Bridge
