#pragma once

#include "QueryResultData.h"

namespace brezee::core {
struct QueryResult;
}

namespace Brezee::Bridge {

// Converts a native query result into the managed type returned to .NET (see DatabaseConnection.h).
QueryResultData^ ToManagedQueryResult(const brezee::core::QueryResult& result);

} // namespace Brezee::Bridge
