#pragma once

#include "QueryResultData.h"

namespace firestudio::core {
class Transaction;
}

namespace FireStudio::Bridge {

// A multi-statement transaction, from DatabaseConnection.BeginTransaction. Held open until you
// call Commit or Rollback; disposing without either rolls everything back.
// Methods may be called from any thread, one call at a time. Failures throw CoreException.
public ref class DatabaseTransaction sealed
{
public:
    // Rolls back, ignoring errors, unless Commit or Rollback already ran.
    ~DatabaseTransaction();
    !DatabaseTransaction();

    // Runs one SQL statement within this transaction; nothing is committed. "?" placeholders take
    // the parameters in order, as DatabaseConnection.Execute describes.
    QueryResultData^ Execute(System::String^ sql, System::Collections::Generic::IList<System::Object^>^ parameters, int maxRows);

    // Commits everything run so far.
    void Commit();

    // Discards everything run so far.
    void Rollback();

internal:
    // Takes ownership: deleted when this wrapper is disposed or finalized.
    explicit DatabaseTransaction(firestudio::core::Transaction* transaction);

private:
    firestudio::core::Transaction* _transaction;
};

} // namespace FireStudio::Bridge
