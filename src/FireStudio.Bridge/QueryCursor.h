#pragma once

#include "QueryResultData.h"

namespace firestudio::core {
class QueryCursor;
}

namespace FireStudio::Bridge {

ref class DatabaseConnection;

// A query opened with DatabaseConnection.OpenQuery, read in batches. While IsFinished is false
// its cursor and its transaction stay open on the connection; Close (or Dispose) ends it and
// commits. Use from one thread at a time; its calls wait for the connection's other calls.
// Failures throw CoreException.
public ref class QueryCursor sealed
{
public:
    // Closes the query, ignoring errors.
    ~QueryCursor();
    !QueryCursor();

    // The columns and the first batch of rows; Truncated when more rows were left.
    property QueryResultData^ First { QueryResultData^ get(); }

    // Whether every row has been read, or the query was closed, failed or cancelled.
    property bool IsFinished { bool get(); }

    // Reads up to count more rows; fewer at the end, which finishes the query. Empty once finished.
    // Cancelling the token ends the read early with the rows read so far, the query still open; a
    // token already cancelled, or Firebird itself being interrupted (which ends the query), throws a
    // CoreException of kind Cancelled. Throws CoreException of kind InvalidArgument once the
    // connection is closed.
    System::Collections::Generic::IReadOnlyList<array<System::Object^>^>^ Fetch(
        int count, System::Threading::CancellationToken cancellationToken);

    // Ends the query: closes the cursor and commits its transaction. Does nothing once finished.
    void Close();

internal:
    // Takes ownership of the native cursor; `owner` receives Cancel when a Fetch is cancelled.
    QueryCursor(firestudio::core::QueryCursor* cursor, DatabaseConnection^ owner);

private:
    firestudio::core::QueryCursor* _cursor;
    DatabaseConnection^ _owner;
    QueryResultData^ _first;
};

} // namespace FireStudio::Bridge
