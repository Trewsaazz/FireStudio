#pragma once

#include "QueryResultData.h"

#include <firestudio/core/query.h>

namespace FireStudio::Bridge {

// Converts a native query result into the managed type returned to .NET (see DatabaseConnection.h).
QueryResultData^ ToManagedQueryResult(const firestudio::core::QueryResult& result);

// Converts rows of values the same way.
System::Collections::Generic::IReadOnlyList<array<System::Object^>^>^ ToManagedRows(
    const std::vector<std::vector<firestudio::core::Value>>& rows);

// Converts statement parameters from .NET: a string is sent as UTF-8 text, a byte[] as raw bytes
// (for BLOB and OCTETS parameters), null as NULL. Throws ArgumentException for anything else.
firestudio::core::Parameters ToNativeParameters(System::Collections::Generic::IList<System::Object^>^ parameters);

} // namespace FireStudio::Bridge
