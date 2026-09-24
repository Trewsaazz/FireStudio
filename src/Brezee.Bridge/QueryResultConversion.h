#pragma once

#include "QueryResultData.h"

#include <brezee/core/query.h>

namespace Brezee::Bridge {

// Converts a native query result into the managed type returned to .NET (see DatabaseConnection.h).
QueryResultData^ ToManagedQueryResult(const brezee::core::QueryResult& result);

// Converts statement parameters from .NET: a string is sent as UTF-8 text, a byte[] as raw bytes
// (for BLOB and OCTETS parameters), null as NULL. Throws ArgumentException for anything else.
brezee::core::Parameters ToNativeParameters(System::Collections::Generic::IList<System::Object^>^ parameters);

} // namespace Brezee::Bridge
