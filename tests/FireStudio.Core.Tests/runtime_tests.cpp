#include <firestudio/core/runtime.h>

#include <doctest.h>

#include <filesystem>
#include <fstream>
#include <string>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>

namespace {

std::filesystem::path program_directory()
{
    std::wstring buffer(32768, L'\0');
    buffer.resize(GetModuleFileNameW(nullptr, buffer.data(), static_cast<DWORD>(buffer.size())));
    return std::filesystem::path(buffer).parent_path();
}

} // namespace

// A bare client file name must not depend on the process's search order: a Firebird 3.0 fbclient.dll in
// System32 was picked instead of the bundled 5.0 one whenever the app did not start from its own folder.
TEST_CASE("A bare client library name that is next to the program resolves to its full path")
{
    const auto probe = program_directory() / "firestudio-resolve-probe.dll";
    std::ofstream(probe).put('x');

    const auto resolved = firestudio::core::resolve_client_library("firestudio-resolve-probe.dll");
    std::filesystem::remove(probe);

    CHECK(std::filesystem::path(resolved) == probe);
}

TEST_CASE("A client library that is not next to the program, or has a path, is left as given")
{
    CHECK(firestudio::core::resolve_client_library("firestudio-not-here.dll") == "firestudio-not-here.dll");
    CHECK(firestudio::core::resolve_client_library("C:\\kits\\fb\\fbclient.dll") == "C:\\kits\\fb\\fbclient.dll");
    CHECK(firestudio::core::resolve_client_library("") == "");
}

#endif
