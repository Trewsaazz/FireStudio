#pragma once

#include "QueryResultData.h"

namespace firestudio::core {
class Transaction;
}

namespace FireStudio::Bridge {

ref class DatabaseConnection;
ref class QueryCursor;

// A multi-statement transaction, from DatabaseConnection.BeginTransaction. Held open until you
// call Commit or Rollback; disposing without either rolls everything back. A statement that fails
// or is cancelled undoes only itself: the transaction and its earlier work stay.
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

    // As above; cancelling the token stops this statement (a CoreException of kind Cancelled),
    // even when it is cancelled just before the statement starts.
    QueryResultData^ Execute(System::String^ sql, System::Collections::Generic::IList<System::Object^>^ parameters, int maxRows,
        System::Threading::CancellationToken cancellationToken);

    // Runs one SQL statement like Execute, but a SELECT with more than maxRows rows keeps its
    // cursor open to read the rest in batches. The query sees this transaction's uncommitted work;
    // reading or closing it commits nothing, and Commit or Rollback ends it.
    QueryCursor^ OpenQuery(System::String^ sql, System::Collections::Generic::IList<System::Object^>^ parameters,
        int maxRows, System::Threading::CancellationToken cancellationToken);

    // As the two above. With ddlInOwnTransaction, a statement Firebird prepares as DDL (or SET
    // GENERATOR) runs in a transaction of its own that commits at once, as isql does with AUTODDL
    // ON; this transaction is left as it was, also when that statement fails or is cancelled.
    QueryResultData^ Execute(System::String^ sql, System::Collections::Generic::IList<System::Object^>^ parameters, int maxRows,
        bool ddlInOwnTransaction, System::Threading::CancellationToken cancellationToken);

    QueryCursor^ OpenQuery(System::String^ sql, System::Collections::Generic::IList<System::Object^>^ parameters,
        int maxRows, bool ddlInOwnTransaction, System::Threading::CancellationToken cancellationToken);

    // Opens a selectable statement (an EXECUTE BLOCK) the way the debugger runs it: no first batch,
    // and every Fetch returns exactly the rows asked for, never one more, so the statement runs no
    // further than the rows handed out and stands paused between fetches. Statements run on this
    // transaction in between see everything the paused statement has done. Reading it to the end
    // commits nothing; Commit or Rollback ends it, and the debugger only ever calls Rollback.
    QueryCursor^ OpenPausedQuery(System::String^ sql, System::Collections::Generic::IList<System::Object^>^ parameters,
        System::Threading::CancellationToken cancellationToken);

    // Ends the open queries and commits everything run so far.
    void Commit();

    // Ends the open queries and discards everything run so far.
    void Rollback();

internal:
    // Takes ownership: deleted when this wrapper is disposed or finalized. `owner` receives Cancel
    // when a statement is cancelled.
    DatabaseTransaction(firestudio::core::Transaction* transaction, DatabaseConnection^ owner);

private:
    QueryCursor^ OpenWith(System::String^ sql, System::Collections::Generic::IList<System::Object^>^ parameters,
        int maxRows, bool ddlInOwnTransaction, bool exactReads, System::Threading::CancellationToken cancellationToken);

    firestudio::core::Transaction* _transaction;
    DatabaseConnection^ _owner;
};

} // namespace FireStudio::Bridge
