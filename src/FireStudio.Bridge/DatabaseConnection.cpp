#include "DatabaseConnection.h"
#include "CoreErrors.h"
#include "DatabaseTransaction.h"
#include "Interop.h"
#include "QueryCursor.h"
#include "QueryResultConversion.h"
#include "SchemaConversion.h"
#include "StopRelay.h"

#include <firestudio/core/connection.h>
#include <firestudio/core/dependencies.h>
#include <firestudio/core/metadata.h>
#include <firestudio/core/properties.h>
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
    if (settings->Ssh != nullptr)
        throw gcnew CoreException("Resolve the SSH tunnel before opening the database.", CoreErrorKind::InvalidArgument);

    firestudio::core::ConnectionParameters parameters;
    parameters.host = Interop::ToNative(settings->Host);
    parameters.port = static_cast<std::uint16_t>(settings->Port);
    parameters.database = Interop::ToNative(settings->Database);
    parameters.user = Interop::ToNative(settings->User);
    parameters.password = Interop::ToNative(settings->Password);
    parameters.role = Interop::ToNative(settings->Role);
    parameters.charset = Interop::ToNative(settings->Charset);
    parameters.read_only = settings->ReadOnly;
    parameters.wire_encryption = static_cast<firestudio::core::WireEncryption>(static_cast<int>(settings->WireEncryption));
    parameters.auth_client = Interop::ToNative(settings->AuthClient);
    parameters.connection_timeout_seconds = settings->ConnectionTimeoutSeconds;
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
    , _gate(gcnew System::Object())
    , _inFlight(0)
    , _disposed(false)
{
}

firestudio::core::Connection* DatabaseConnection::Enter()
{
    System::Threading::Monitor::Enter(_gate);
    try
    {
        if (_disposed || _connection == nullptr)
            throw gcnew System::ObjectDisposedException("DatabaseConnection");
        ++_inFlight;
        return _connection;
    }
    finally
    {
        System::Threading::Monitor::Exit(_gate);
    }
}

firestudio::core::Connection* DatabaseConnection::TryEnter()
{
    System::Threading::Monitor::Enter(_gate);
    try
    {
        if (_disposed || _connection == nullptr)
            return nullptr;
        ++_inFlight;
        return _connection;
    }
    finally
    {
        System::Threading::Monitor::Exit(_gate);
    }
}

bool DatabaseConnection::TryPinForCleanup()
{
    System::Threading::Monitor::Enter(_gate);
    try
    {
        if (_connection == nullptr)
            return false;
        ++_inFlight;
        return true;
    }
    finally
    {
        System::Threading::Monitor::Exit(_gate);
    }
}

void DatabaseConnection::Leave()
{
    firestudio::core::Connection* doomed = nullptr;
    System::Threading::Monitor::Enter(_gate);
    try
    {
        if (--_inFlight == 0 && _disposed)
        {
            doomed = _connection;
            _connection = nullptr;
        }
    }
    finally
    {
        System::Threading::Monitor::Exit(_gate);
    }
    delete doomed;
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
    return Create(settings, 0, nullptr);
}

DatabaseConnection^ DatabaseConnection::Create(ConnectionSettings^ settings, int pageSize, System::String^ defaultCharset)
{
    const auto parameters = ToNative(settings);
    // Anything not given stays at the core's own default (CreateOptions).
    firestudio::core::CreateOptions options;
    if (pageSize > 0)
        options.page_size = pageSize;
    if (!System::String::IsNullOrEmpty(defaultCharset))
        options.default_charset = Interop::ToNative(defaultCharset);
    try
    {
        return gcnew DatabaseConnection(firestudio::core::Connection::create(parameters, options).release());
    }
    catch (const std::exception& e)
    {
        throw ToManagedException(e);
    }
}

DatabaseConnection::~DatabaseConnection()
{
    firestudio::core::Connection* connection = nullptr;
    System::Threading::Monitor::Enter(_gate);
    try
    {
        if (_disposed || _connection == nullptr)
            return;
        _disposed = true;
        ++_inFlight; // Keeps _connection alive while cancelling/closing.
        connection = _connection;
    }
    finally
    {
        System::Threading::Monitor::Exit(_gate);
    }

    try
    {
        try
        {
            // Interrupt any running statement so close() does not wait indefinitely, then close.
            connection->cancel();
            connection->close();
        }
        catch (...)
        {
            // Destructor ignores errors, matching the contract.
        }
    }
    finally
    {
        Leave();
    }
}

DatabaseConnection::!DatabaseConnection()
{
    // Only reached when never disposed: no caller can be inside it any more.
    delete _connection;
    _connection = nullptr;
}

bool DatabaseConnection::IsOpen::get()
{
    auto* connection = TryEnter();
    if (connection == nullptr)
        return false;

    try
    {
        return connection->is_open();
    }
    finally
    {
        Leave();
    }
}

DatabaseDetails^ DatabaseConnection::GetDetails()
{
    auto* connection = Enter();
    try
    {
        try
        {
            const auto info = connection->info();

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
    finally
    {
        Leave();
    }
}

SqlProblem^ DatabaseConnection::Check(System::String^ sql)
{
    auto* connection = Enter();
    try
    {
        try
        {
            const auto found = connection->check(Interop::ToNative(sql));
            if (!found)
                return nullptr;

            auto problem = gcnew SqlProblem();
            problem->Kind = static_cast<SqlProblemKind>(found->kind);
            problem->Message = Interop::ToManaged(found->message);
            problem->SqlCode = found->sqlcode;
            problem->Line = found->line;
            problem->Column = found->column;
            return problem;
        }
        catch (const std::exception& e)
        {
            throw ToManagedException(e);
        }
    }
    finally
    {
        Leave();
    }
}

ExecutionPlanData^ DatabaseConnection::GetExecutionPlan(System::String^ sql)
{
    auto* connection = Enter();
    try
    {
        try
        {
            const auto plan = connection->get_execution_plan(Interop::ToNative(sql));
            auto result = gcnew ExecutionPlanData();
            result->Detailed = Interop::ToManaged(plan.detailed);
            result->Compact = Interop::ToManaged(plan.compact);
            return result;
        }
        catch (const std::exception& e)
        {
            throw ToManagedException(e);
        }
    }
    finally
    {
        Leave();
    }
}

DatabaseProperties^ DatabaseConnection::GetProperties()
{
    auto* connection = Enter();
    try
    {
        try
        {
            const auto p = firestudio::core::get_database_properties(*connection);

            auto result = gcnew DatabaseProperties();
            result->EngineVersion = Interop::ToManaged(p.engine_version);
            result->ServerVersion = Interop::ToManaged(p.server_version);
            result->OdsMajor = p.ods_major;
            result->OdsMinor = p.ods_minor;
            result->SqlDialect = p.sql_dialect;
            result->CharacterSet = Interop::ToManaged(p.character_set);
            result->Owner = Interop::ToManaged(p.owner);
            if (p.created)
            {
                const auto& c = *p.created;
                result->Created = System::DateTime(c.date.year, c.date.month, c.date.day, c.time.hours, c.time.minutes, c.time.seconds)
                    .AddTicks(c.time.fractions * 1000LL);
            }
            result->Description = Interop::ToManaged(p.description);
            result->Guid = p.guid ? Interop::ToManaged(*p.guid) : nullptr;
            if (p.sql_security_definer)
                result->SqlSecurityDefiner = *p.sql_security_definer;

            result->File = Interop::ToManaged(p.file);
            result->PageSize = p.page_size;
            result->Pages = p.pages;
            result->Size = p.size;
            result->PageBuffers = p.page_buffers;
            result->ReserveSpace = p.reserve_space;
            result->ForcedWrites = p.forced_writes;
            result->ReadOnly = p.read_only;
            auto files = gcnew System::Collections::Generic::List<SecondaryFileInfo^>(static_cast<int>(p.secondary_files.size()));
            for (const auto& file : p.secondary_files)
            {
                auto info = gcnew SecondaryFileInfo();
                info->Name = Interop::ToManaged(file.name);
                info->StartPage = file.start_page;
                info->Length = file.length;
                files->Add(info);
            }
            result->SecondaryFiles = files->AsReadOnly();

            result->Shutdown = static_cast<ShutdownMode>(static_cast<int>(p.shutdown_mode));
            result->Backup = static_cast<BackupState>(static_cast<int>(p.backup_state));
            if (p.replica_mode)
                result->Replica = static_cast<ReplicaMode>(static_cast<int>(*p.replica_mode));
            result->Linger = p.linger;

            result->NextTransaction = p.next_transaction;
            result->OldestActive = p.oldest_active;
            result->OldestSnapshot = p.oldest_snapshot;
            result->OldestInteresting = p.oldest_interesting;
            result->SweepInterval = p.sweep_interval;
            return result;
        }
        catch (const std::exception& e)
        {
            throw ToManagedException(e);
        }
    }
    finally
    {
        Leave();
    }
}

System::Collections::Generic::IReadOnlyList<DatabaseObjectInfo^>^ DatabaseConnection::ListObjects(
    DatabaseObjectType type, bool includeSystem)
{
    auto* connection = Enter();
    try
    {
        try
        {
            const auto objects = firestudio::core::list_objects(
                *connection, static_cast<firestudio::core::ObjectType>(static_cast<int>(type)), includeSystem);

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
    finally
    {
        Leave();
    }
}

MetadataSearchData^ DatabaseConnection::SearchMetadata(System::String^ text, int limit,
    System::Threading::CancellationToken cancellationToken)
{
    auto* connection = Enter();
    try
    {
        if (text == nullptr)
            throw gcnew System::ArgumentNullException("text");
        if (limit < 1)
            throw gcnew System::ArgumentOutOfRangeException("limit");

        auto relay = gcnew StopRelay(gcnew System::Action(this, &DatabaseConnection::Cancel));
        System::Threading::CancellationTokenRegistration registration;
        if (cancellationToken.CanBeCanceled)
            registration = cancellationToken.Register(gcnew System::Action(relay, &StopRelay::Fire));
        try
        {
            try
            {
                const auto search = firestudio::core::search_metadata(*connection, Interop::ToNative(text),
                    static_cast<std::size_t>(limit), relay->Flag());
                auto matches = gcnew System::Collections::Generic::List<MetadataMatchData^>(static_cast<int>(search.matches.size()));
                for (const auto& match : search.matches)
                {
                    auto item = gcnew MetadataMatchData();
                    item->Type = static_cast<DatabaseObjectType>(static_cast<int>(match.type));
                    item->Name = Interop::ToManaged(match.name);
                    item->Parent = Interop::ToManaged(match.parent);
                    item->Member = Interop::ToManaged(match.member);
                    item->Field = static_cast<MetadataField>(static_cast<int>(match.field));
                    item->Excerpt = Interop::ToManaged(match.excerpt);
                    matches->Add(item);
                }
                auto result = gcnew MetadataSearchData();
                result->Matches = matches->AsReadOnly();
                result->HasMore = search.has_more;
                return result;
            }
            catch (const std::exception& e)
            {
                throw ToManagedException(e);
            }
        }
        finally
        {
            delete static_cast<System::IDisposable^>(registration);
            delete relay;
        }
    }
    finally
    {
        Leave();
    }
}

void DatabaseConnection::Cancel()
{
    auto* connection = TryEnter();
    if (connection == nullptr)
        return;

    try
    {
        connection->cancel();
    }
    finally
    {
        Leave();
    }
}

QueryResultData^ DatabaseConnection::Execute(
    System::String^ sql, System::Collections::Generic::IList<System::Object^>^ parameters, int maxRows)
{
    return Execute(sql, parameters, maxRows, System::Threading::CancellationToken::None);
}

QueryResultData^ DatabaseConnection::Execute(System::String^ sql,
    System::Collections::Generic::IList<System::Object^>^ parameters, int maxRows,
    System::Threading::CancellationToken cancellationToken)
{
    auto* connection = Enter();
    try
    {
        if (sql == nullptr)
            throw gcnew System::ArgumentNullException("sql");
        if (maxRows < 0)
            throw gcnew System::ArgumentOutOfRangeException("maxRows");

        const auto native = ToNativeParameters(parameters);

        firestudio::core::QueryOptions options;
        if (maxRows > 0)
            options.max_rows = static_cast<std::size_t>(maxRows);

        const auto text = Interop::ToNative(sql);

        // Disposing the registration below waits for a running callback, so the flag is only freed
        // once nothing can set it.
        auto relay = gcnew StopRelay(gcnew System::Action(this, &DatabaseConnection::Cancel));
        System::Threading::CancellationTokenRegistration registration;
        if (cancellationToken.CanBeCanceled)
            registration = cancellationToken.Register(gcnew System::Action(relay, &StopRelay::Fire));
        try
        {
            try
            {
                return ToManagedQueryResult(connection->execute(text, native, options, relay->Flag()));
            }
            catch (const std::exception& e)
            {
                throw ToManagedException(e);
            }
        }
        finally
        {
            // Waits for a callback that is running. (delete on the IDisposable is C++/CLI for Dispose.)
            delete static_cast<System::IDisposable^>(registration);
            delete relay;
        }
    }
    finally
    {
        Leave();
    }
}

QueryCursor^ DatabaseConnection::OpenQuery(System::String^ sql,
    System::Collections::Generic::IList<System::Object^>^ parameters, int maxRows,
    System::Threading::CancellationToken cancellationToken)
{
    auto* connection = Enter();
    try
    {
        if (sql == nullptr)
            throw gcnew System::ArgumentNullException("sql");
        if (maxRows < 0)
            throw gcnew System::ArgumentOutOfRangeException("maxRows");

        const auto native = ToNativeParameters(parameters);

        firestudio::core::QueryOptions options;
        if (maxRows > 0)
            options.max_rows = static_cast<std::size_t>(maxRows);

        const auto text = Interop::ToNative(sql);

        auto relay = gcnew StopRelay(gcnew System::Action(this, &DatabaseConnection::Cancel));
        System::Threading::CancellationTokenRegistration registration;
        if (cancellationToken.CanBeCanceled)
            registration = cancellationToken.Register(gcnew System::Action(relay, &StopRelay::Fire));
        try
        {
            firestudio::core::QueryCursor* cursor = nullptr;
            try
            {
                cursor = connection->open_query(text, native, options, relay->Flag()).release();
            }
            catch (const std::exception& e)
            {
                throw ToManagedException(e);
            }
            return gcnew QueryCursor(cursor, this);
        }
        finally
        {
            delete static_cast<System::IDisposable^>(registration);
            delete relay;
        }
    }
    finally
    {
        Leave();
    }
}

System::Collections::Generic::IReadOnlyList<System::String^>^ DatabaseConnection::GetPrimaryKeyColumns(System::String^ table)
{
    auto* connection = Enter();
    try
    {
        if (table == nullptr)
            throw gcnew System::ArgumentNullException("table");

        try
        {
            const auto columns = firestudio::core::get_primary_key_columns(*connection, Interop::ToNative(table));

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
    finally
    {
        Leave();
    }
}

System::Collections::Generic::IReadOnlyList<System::String^>^ DatabaseConnection::GetForeignKeyColumns(System::String^ table)
{
    auto* connection = Enter();
    try
    {
        if (table == nullptr)
            throw gcnew System::ArgumentNullException("table");

        try
        {
            const auto columns = firestudio::core::get_foreign_key_columns(*connection, Interop::ToNative(table));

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
    finally
    {
        Leave();
    }
}

DependencyList^ DatabaseConnection::GetDependencies(DatabaseObjectType type, System::String^ name)
{
    auto* connection = Enter();
    try
    {
        if (name == nullptr)
            throw gcnew System::ArgumentNullException("name");

        try
        {
            const auto dependencies = firestudio::core::get_dependencies(
                *connection, static_cast<firestudio::core::ObjectType>(static_cast<int>(type)), Interop::ToNative(name));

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
    finally
    {
        Leave();
    }
}

SchemaOutline^ DatabaseConnection::GetSchemaOutline()
{
    auto* connection = Enter();
    try
    {
        try
        {
            return ToManaged(firestudio::core::get_schema_outline(*connection));
        }
        catch (const std::exception& e)
        {
            throw ToManagedException(e);
        }
    }
    finally
    {
        Leave();
    }
}

TableDefinition^ DatabaseConnection::DescribeTable(System::String^ name)
{
    auto* connection = Enter();
    try { return DescribeObject(connection, name, &firestudio::core::describe_table); }
    finally { Leave(); }
}

ViewDefinition^ DatabaseConnection::DescribeView(System::String^ name)
{
    auto* connection = Enter();
    try { return DescribeObject(connection, name, &firestudio::core::describe_view); }
    finally { Leave(); }
}

IndexDefinition^ DatabaseConnection::DescribeIndex(System::String^ name)
{
    auto* connection = Enter();
    try { return DescribeObject(connection, name, &firestudio::core::describe_index); }
    finally { Leave(); }
}

DomainDefinition^ DatabaseConnection::DescribeDomain(System::String^ name)
{
    auto* connection = Enter();
    try { return DescribeObject(connection, name, &firestudio::core::describe_domain); }
    finally { Leave(); }
}

ExceptionDefinition^ DatabaseConnection::DescribeException(System::String^ name)
{
    auto* connection = Enter();
    try { return DescribeObject(connection, name, &firestudio::core::describe_exception); }
    finally { Leave(); }
}

GeneratorDefinition^ DatabaseConnection::DescribeGenerator(System::String^ name)
{
    auto* connection = Enter();
    try { return DescribeObject(connection, name, &firestudio::core::describe_generator); }
    finally { Leave(); }
}

ProcedureDefinition^ DatabaseConnection::DescribeProcedure(System::String^ name)
{
    return DescribeProcedure(name, nullptr);
}

ProcedureDefinition^ DatabaseConnection::DescribeProcedure(System::String^ name, System::String^ package)
{
    auto* connection = Enter();
    try
    {
        if (name == nullptr)
            throw gcnew System::ArgumentNullException("name");

        const auto nativeName = Interop::ToNative(name);
        const auto nativePackage = System::String::IsNullOrEmpty(package) ? std::string{} : Interop::ToNative(package);
        try
        {
            return ToManaged(firestudio::core::describe_procedure(*connection, nativeName, nativePackage));
        }
        catch (const std::exception& e)
        {
            throw ToManagedException(e);
        }
    }
    finally
    {
        Leave();
    }
}

FunctionDefinition^ DatabaseConnection::DescribeFunction(System::String^ name)
{
    return DescribeFunction(name, nullptr);
}

FunctionDefinition^ DatabaseConnection::DescribeFunction(System::String^ name, System::String^ package)
{
    auto* connection = Enter();
    try
    {
        if (name == nullptr)
            throw gcnew System::ArgumentNullException("name");

        const auto nativeName = Interop::ToNative(name);
        const auto nativePackage = System::String::IsNullOrEmpty(package) ? std::string{} : Interop::ToNative(package);
        try
        {
            return ToManaged(firestudio::core::describe_function(*connection, nativeName, nativePackage));
        }
        catch (const std::exception& e)
        {
            throw ToManagedException(e);
        }
    }
    finally
    {
        Leave();
    }
}

PackageDefinition^ DatabaseConnection::DescribePackage(System::String^ name)
{
    auto* connection = Enter();
    try { return DescribeObject(connection, name, &firestudio::core::describe_package); }
    finally { Leave(); }
}

TriggerDefinition^ DatabaseConnection::DescribeTrigger(System::String^ name)
{
    auto* connection = Enter();
    try { return DescribeObject(connection, name, &firestudio::core::describe_trigger); }
    finally { Leave(); }
}

DatabaseTransaction^ DatabaseConnection::BeginTransaction()
{
    return BeginTransaction(TransactionIsolation::ReadCommitted, false);
}

DatabaseTransaction^ DatabaseConnection::BeginTransaction(TransactionIsolation isolation, bool readOnly)
{
    return BeginTransaction(isolation, readOnly, -1);
}

DatabaseTransaction^ DatabaseConnection::BeginTransaction(TransactionIsolation isolation, bool readOnly, int lockWaitSeconds)
{
    auto* connection = Enter();
    try
    {
        firestudio::core::TransactionOptions options;
        options.read_only = readOnly;
        if (lockWaitSeconds >= 0)
            options.lock_timeout_seconds = lockWaitSeconds;
        switch (isolation)
        {
        case TransactionIsolation::ReadCommitted:
            options.isolation = firestudio::core::Isolation::ReadCommitted;
            break;
        case TransactionIsolation::Snapshot:
            options.isolation = firestudio::core::Isolation::Snapshot;
            break;
        case TransactionIsolation::SnapshotTableStability:
            options.isolation = firestudio::core::Isolation::SnapshotTableStability;
            break;
        default:
            throw gcnew System::ArgumentOutOfRangeException("isolation");
        }

        try
        {
            return gcnew DatabaseTransaction(connection->begin_transaction(options).release(), this);
        }
        catch (const std::exception& e)
        {
            throw ToManagedException(e);
        }
    }
    finally
    {
        Leave();
    }
}

void DatabaseConnection::Close()
{
    auto* connection = TryEnter();
    if (connection == nullptr)
        return;

    try
    {
        try
        {
            connection->close();
        }
        catch (const std::exception& e)
        {
            throw ToManagedException(e);
        }
    }
    finally
    {
        Leave();
    }
}

void DatabaseConnection::Drop()
{
    auto* connection = Enter();
    try
    {
        try
        {
            connection->drop();
        }
        catch (const std::exception& e)
        {
            throw ToManagedException(e);
        }
    }
    finally
    {
        Leave();
    }
}

} // namespace FireStudio::Bridge
