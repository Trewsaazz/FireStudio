#include "DatabaseTransaction.h"
#include "CoreErrors.h"
#include "DatabaseConnection.h"
#include "Interop.h"
#include "QueryCursor.h"
#include "QueryResultConversion.h"
#include "StopRelay.h"

#include <firestudio/core/connection.h>

namespace FireStudio::Bridge {

DatabaseTransaction::DatabaseTransaction(firestudio::core::Transaction* transaction, DatabaseConnection^ owner)
    : _transaction(transaction)
    , _owner(owner)
{
}

namespace {

firestudio::core::QueryOptions ToOptions(int maxRows, bool ddlInOwnTransaction)
{
    if (maxRows < 0)
        throw gcnew System::ArgumentOutOfRangeException("maxRows");
    firestudio::core::QueryOptions options;
    if (maxRows > 0)
        options.max_rows = static_cast<std::size_t>(maxRows);
    options.ddl_in_own_transaction = ddlInOwnTransaction;
    return options;
}

} // namespace

DatabaseTransaction::~DatabaseTransaction()
{
    this->!DatabaseTransaction();
}

DatabaseTransaction::!DatabaseTransaction()
{
    if (_transaction == nullptr)
        return;

    // Pin the owning connection while rolling back so Dispose cannot free Connection::Impl underneath.
    bool pinned = _owner != nullptr && _owner->TryPinForCleanup();
    try
    {
        // The native destructor rolls back and swallows errors, same as DatabaseConnection's.
        delete _transaction;
        _transaction = nullptr;
    }
    finally
    {
        if (pinned)
            _owner->Leave();
    }
}

QueryResultData^ DatabaseTransaction::Execute(
    System::String^ sql, System::Collections::Generic::IList<System::Object^>^ parameters, int maxRows)
{
    return Execute(sql, parameters, maxRows, System::Threading::CancellationToken::None);
}

QueryResultData^ DatabaseTransaction::Execute(System::String^ sql,
    System::Collections::Generic::IList<System::Object^>^ parameters, int maxRows,
    System::Threading::CancellationToken cancellationToken)
{
    return Execute(sql, parameters, maxRows, false, cancellationToken);
}

QueryResultData^ DatabaseTransaction::Execute(System::String^ sql,
    System::Collections::Generic::IList<System::Object^>^ parameters, int maxRows, bool ddlInOwnTransaction,
    System::Threading::CancellationToken cancellationToken)
{
    if (_transaction == nullptr)
        throw gcnew System::ObjectDisposedException("DatabaseTransaction");
    _owner->Enter();
    try
    {
        if (sql == nullptr)
            throw gcnew System::ArgumentNullException("sql");

        const auto options = ToOptions(maxRows, ddlInOwnTransaction);
        const auto native = ToNativeParameters(parameters);
        const auto text = Interop::ToNative(sql);

        // As in DatabaseConnection.Execute: the registration is disposed (waiting for a running
        // callback) before the flag it sets is freed.
        auto relay = gcnew StopRelay(gcnew System::Action(_owner, &DatabaseConnection::Cancel));
        System::Threading::CancellationTokenRegistration registration;
        if (cancellationToken.CanBeCanceled)
            registration = cancellationToken.Register(gcnew System::Action(relay, &StopRelay::Fire));
        try
        {
            try
            {
                return ToManagedQueryResult(_transaction->execute(text, native, options, relay->Flag()));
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
        _owner->Leave();
    }
}

QueryCursor^ DatabaseTransaction::OpenQuery(System::String^ sql,
    System::Collections::Generic::IList<System::Object^>^ parameters, int maxRows,
    System::Threading::CancellationToken cancellationToken)
{
    return OpenQuery(sql, parameters, maxRows, false, cancellationToken);
}

QueryCursor^ DatabaseTransaction::OpenQuery(System::String^ sql,
    System::Collections::Generic::IList<System::Object^>^ parameters, int maxRows, bool ddlInOwnTransaction,
    System::Threading::CancellationToken cancellationToken)
{
    return OpenWith(sql, parameters, maxRows, ddlInOwnTransaction, false, cancellationToken);
}

QueryCursor^ DatabaseTransaction::OpenPausedQuery(System::String^ sql,
    System::Collections::Generic::IList<System::Object^>^ parameters, System::Threading::CancellationToken cancellationToken)
{
    return OpenWith(sql, parameters, 0, false, true, cancellationToken);
}

QueryCursor^ DatabaseTransaction::OpenWith(System::String^ sql,
    System::Collections::Generic::IList<System::Object^>^ parameters, int maxRows, bool ddlInOwnTransaction,
    bool exactReads, System::Threading::CancellationToken cancellationToken)
{
    if (_transaction == nullptr)
        throw gcnew System::ObjectDisposedException("DatabaseTransaction");
    _owner->Enter();
    try
    {
        if (sql == nullptr)
            throw gcnew System::ArgumentNullException("sql");

        auto options = ToOptions(maxRows, ddlInOwnTransaction);
        if (exactReads)
        {
            options.exact_reads = true;
            options.max_rows = 0; // No first batch: the caller reads, one row at a time.
        }
        const auto native = ToNativeParameters(parameters);
        const auto text = Interop::ToNative(sql);

        auto relay = gcnew StopRelay(gcnew System::Action(_owner, &DatabaseConnection::Cancel));
        System::Threading::CancellationTokenRegistration registration;
        if (cancellationToken.CanBeCanceled)
            registration = cancellationToken.Register(gcnew System::Action(relay, &StopRelay::Fire));
        try
        {
            firestudio::core::QueryCursor* cursor = nullptr;
            try
            {
                cursor = _transaction->open_query(text, native, options, relay->Flag()).release();
            }
            catch (const std::exception& e)
            {
                throw ToManagedException(e);
            }
            return gcnew QueryCursor(cursor, _owner);
        }
        finally
        {
            delete static_cast<System::IDisposable^>(registration);
            delete relay;
        }
    }
    finally
    {
        _owner->Leave();
    }
}

void DatabaseTransaction::Commit()
{
    if (_transaction == nullptr)
        throw gcnew System::ObjectDisposedException("DatabaseTransaction");

    _owner->Enter();
    try
    {
        try
        {
            _transaction->commit();
        }
        catch (const std::exception& e)
        {
            throw ToManagedException(e);
        }
    }
    finally
    {
        _owner->Leave();
    }
}

void DatabaseTransaction::Rollback()
{
    if (_transaction == nullptr)
        throw gcnew System::ObjectDisposedException("DatabaseTransaction");

    _owner->Enter();
    try
    {
        try
        {
            _transaction->rollback();
        }
        catch (const std::exception& e)
        {
            throw ToManagedException(e);
        }
    }
    finally
    {
        _owner->Leave();
    }
}

} // namespace FireStudio::Bridge
