#include <firestudio/core/runtime.h>

#include <firestudio/core/log.h>
#include <firestudio/core/version.h>

#include "firebird/client.h"

#include <filesystem>
#include <string>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#endif

namespace firestudio::core {

namespace {

#ifdef _WIN32
constexpr const char* default_client_library = "fbclient.dll";
#else
constexpr const char* default_client_library = "libfbclient.so.2";
#endif

#ifdef _WIN32
std::wstring to_wide(const std::string& utf8)
{
    if (utf8.empty())
        return {};
    const int length = MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), nullptr, 0);
    std::wstring wide(static_cast<std::size_t>(length), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), wide.data(), length);
    return wide;
}

std::string to_utf8(const std::wstring& wide)
{
    if (wide.empty())
        return {};
    const int length = WideCharToMultiByte(CP_UTF8, 0, wide.data(), static_cast<int>(wide.size()), nullptr, 0, nullptr, nullptr);
    std::string utf8(static_cast<std::size_t>(length), '\0');
    WideCharToMultiByte(CP_UTF8, 0, wide.data(), static_cast<int>(wide.size()), utf8.data(), length, nullptr, nullptr);
    return utf8;
}

// The folder of the module this code is part of: FireStudio.Bridge.dll (next to fbclient.dll) or a test program.
std::filesystem::path own_directory()
{
    HMODULE self = nullptr;
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCWSTR>(&own_directory), &self))
        return {};

    std::wstring buffer(32768, L'\0');
    const DWORD length = GetModuleFileNameW(self, buffer.data(), static_cast<DWORD>(buffer.size()));
    if (length == 0 || length >= buffer.size())
        return {};
    buffer.resize(length);
    return std::filesystem::path(buffer).parent_path();
}
#endif

} // namespace

std::string resolve_client_library(const std::string& library)
{
#ifdef _WIN32
    const std::filesystem::path name(to_wide(library));
    if (library.empty() || name.has_parent_path())
        return library;

    const auto directory = own_directory();
    if (directory.empty())
        return library;

    std::error_code ignored;
    const auto beside = directory / name;
    return std::filesystem::is_regular_file(beside, ignored) ? to_utf8(beside.wstring()) : library;
#else
    return library;
#endif
}

void initialize(const RuntimeOptions& options)
{
    const std::string library =
        resolve_client_library(options.client_library.empty() ? default_client_library : options.client_library);
    firebird::Client::load(library);

    const auto& client = firebird::Client::get();
    log(LogLevel::Info, "Runtime",
        "Firebird client " + std::to_string(client.major_version()) + "." + std::to_string(client.minor_version())
            + " loaded from " + client.library());

    log(LogLevel::Info, "Runtime", "FireStudio core " + std::string(version()) + " initialized");
}

} // namespace firestudio::core
