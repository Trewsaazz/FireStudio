#pragma once

#include "CoreException.h"
#include "Interop.h"

#include <firestudio/core/error.h>

#include <exception>

namespace FireStudio::Bridge {

// Converts a native core exception into the managed CoreException thrown to .NET.
// Every bridge method that calls the core catches std::exception and throws this, so native
// exceptions never reach .NET raw:
//
//     try { ... } catch (const std::exception& e) { throw ToManagedException(e); }
inline CoreException^ ToManagedException(const std::exception& error)
{
    const auto* core = dynamic_cast<const firestudio::core::Error*>(&error);
    if (!core)
        return gcnew CoreException(Interop::ToManaged(error.what()), CoreErrorKind::Internal);

    const auto& codes = core->codes();
    auto managed = gcnew array<long long>(static_cast<int>(codes.size()));
    for (int i = 0; i < managed->Length; ++i)
        managed[i] = codes[static_cast<std::size_t>(i)];

    return gcnew CoreException(Interop::ToManaged(error.what()), static_cast<CoreErrorKind>(static_cast<int>(core->kind())),
        managed, core->sqlcode(), Interop::ToManaged(core->sqlstate()));
}

} // namespace FireStudio::Bridge
