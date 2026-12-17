#pragma once

#include <string>

namespace firestudio::core {

struct RuntimeOptions
{
    // Path or file name of the Firebird client library. Empty means the platform default
    // (fbclient.dll on Windows, libfbclient.so.2 elsewhere), found next to the application first.
    std::string client_library;
};

// The path the Firebird client is loaded from. A bare file name (the default) becomes the full path of
// that file in the folder this code runs from, when it is there; the system's own search order would
// otherwise pick any fbclient.dll that is already on the PC (a Firebird 3.0 one in System32, say) whenever
// the process does not start from the application's folder. A path, or a name that is not next to the
// application, is returned as given.
std::string resolve_client_library(const std::string& library);

// Prepares the core for use and loads the Firebird client. Call once at startup, after attaching
// a log sink. Throws firestudio::core::Error on failure.
void initialize(const RuntimeOptions& options = {});

} // namespace firestudio::core
