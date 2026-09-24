#include "DatabaseTransaction.h"
#include "CoreErrors.h"
#include "Interop.h"
#include "QueryResultConversion.h"

#include <brezee/core/connection.h>

namespace Brezee::Bridge {

DatabaseTransaction::DatabaseTransaction(brezee::core::Transaction* transaction)
    : _transaction(transaction)
{
}

DatabaseTransaction::~DatabaseTransaction()
{
    this->!DatabaseTransaction();
}

DatabaseTransaction::!DatabaseTransaction()
{
    // The native destructor rolls back and swallows errors, same as DatabaseConnection's.
    delete _transaction;
    _transaction = nullptr;
}

QueryResultData^ DatabaseTransaction::Execute(
    System::String^ sql, System::Collections::Generic::IList<System::String^>^ parameters, int maxRows)
{
    if (_transaction == nullptr)
        throw gcnew System::ObjectDisposedException("DatabaseTransaction");
    if (sql == nullptr)
        throw gcnew System::ArgumentNullException("sql");
    if (maxRows < 0)
        throw gcnew System::ArgumentOutOfRangeException("maxRows");

    brezee::core::Parameters native;
    if (parameters != nullptr)
    {
        for each (System::String^ parameter in parameters)
        {
            if (parameter == nullptr)
                native.push_back(std::nullopt);
            else
                native.push_back(Interop::ToNative(parameter));
        }
    }

    brezee::core::QueryOptions options;
    if (maxRows > 0)
        options.max_rows = static_cast<std::size_t>(maxRows);

    const auto text = Interop::ToNative(sql);
    try
    {
        return ToManagedQueryResult(_transaction->execute(text, native, options));
    }
    catch (const std::exception& e)
    {
        throw ToManagedException(e);
    }
}

void DatabaseTransaction::Commit()
{
    if (_transaction == nullptr)
        throw gcnew System::ObjectDisposedException("DatabaseTransaction");

    try
    {
        _transaction->commit();
    }
    catch (const std::exception& e)
    {
        throw ToManagedException(e);
    }
}

void DatabaseTransaction::Rollback()
{
    if (_transaction == nullptr)
        throw gcnew System::ObjectDisposedException("DatabaseTransaction");

    try
    {
        _transaction->rollback();
    }
    catch (const std::exception& e)
    {
        throw ToManagedException(e);
    }
}

} // namespace Brezee::Bridge
