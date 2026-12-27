#include "QueryCursor.h"
#include "CoreErrors.h"
#include "DatabaseConnection.h"
#include "QueryResultConversion.h"
#include "StopRelay.h"

#include <firestudio/core/connection.h>

namespace FireStudio::Bridge {

QueryCursor::QueryCursor(firestudio::core::QueryCursor* cursor, DatabaseConnection^ owner)
    : _cursor(cursor)
    , _owner(owner)
{
    _first = ToManagedQueryResult(cursor->first());
}

QueryCursor::~QueryCursor()
{
    this->!QueryCursor();
}

QueryCursor::!QueryCursor()
{
    if (_cursor == nullptr)
        return;

    // Pin the owning connection while closing so Dispose cannot free Connection::Impl underneath.
    bool pinned = _owner != nullptr && _owner->TryPinForCleanup();
    try
    {
        // The native destructor closes the query and swallows errors.
        delete _cursor;
        _cursor = nullptr;
    }
    finally
    {
        if (pinned)
            _owner->Leave();
    }
}

QueryResultData^ QueryCursor::First::get()
{
    return _first;
}

bool QueryCursor::IsFinished::get()
{
    return _cursor == nullptr || _cursor->finished();
}

System::Collections::Generic::IReadOnlyList<array<System::Object^>^>^ QueryCursor::Fetch(
    int count, System::Threading::CancellationToken cancellationToken)
{
    if (_cursor == nullptr)
        throw gcnew System::ObjectDisposedException("QueryCursor");
    _owner->Enter();
    try
    {
        if (count < 1)
            throw gcnew System::ArgumentOutOfRangeException("count");

        auto relay = gcnew StopRelay(gcnew System::Action(_owner, &DatabaseConnection::Cancel));
        System::Threading::CancellationTokenRegistration registration;
        if (cancellationToken.CanBeCanceled)
            registration = cancellationToken.Register(gcnew System::Action(relay, &StopRelay::Fire));
        try
        {
            try
            {
                return ToManagedRows(_cursor->fetch(static_cast<std::size_t>(count), relay->Flag()));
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
        _owner->Leave();
    }
}

void QueryCursor::Close()
{
    if (_cursor == nullptr)
        return;

    bool pinned = _owner != nullptr && _owner->TryPinForCleanup();
    try
    {
        try
        {
            _cursor->close();
        }
        catch (const std::exception& e)
        {
            throw ToManagedException(e);
        }
    }
    finally
    {
        if (pinned)
            _owner->Leave();
    }
}

} // namespace FireStudio::Bridge
