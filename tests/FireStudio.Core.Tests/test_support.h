#pragma once

// Helpers for tests that need a real Firebird client. They run against the embedded engine, so no
// server is needed: FIRESTUDIO_FIREBIRD_ROOT must point at a Firebird kit folder (eng/run-tests.ps1 and
// the Visual Studio debugger settings set it to the kit downloaded by the build).

#include <firestudio/core/runtime.h>

#include <doctest.h>

#include <atomic>
#include <cctype>
#include <chrono>
#include <cstdlib>
#include <cstdint>
#include <filesystem>
#include <string>
#include <stdexcept>
#include <system_error>

namespace test_support {

inline std::string environment(const char* name)
{
#ifdef _WIN32
    char* value = nullptr;
    std::size_t length = 0;
    if (_dupenv_s(&value, &length, name) != 0 || value == nullptr)
        return {};
    std::string result(value);
    std::free(value);
    return result;
#else
    const char* value = std::getenv(name);
    return value ? value : "";
#endif
}

inline std::uint16_t server_port()
{
    const auto text = environment("FIRESTUDIO_TEST_PORT");
    if (text.empty())
        return 3050;
    std::size_t end = 0;
    const auto port = std::stoi(text, &end);
    if (end != text.size() || port < 1 || port > 65535)
        throw std::invalid_argument("FIRESTUDIO_TEST_PORT must be a valid TCP port");
    return static_cast<std::uint16_t>(port);
}

inline std::string firebird_client_library()
{
    const auto root = environment("FIRESTUDIO_FIREBIRD_ROOT");
    REQUIRE_MESSAGE(!root.empty(),
        "FIRESTUDIO_FIREBIRD_ROOT is not set. Point it at the Firebird kit (third_party/firebird/<version>), "
        "or run the tests with eng/run-tests.ps1.");

#ifdef _WIN32
    return (std::filesystem::path(root) / "fbclient.dll").string();
#else
    return (std::filesystem::path(root) / "lib" / "libfbclient.so.2").string();
#endif
}

// Loads the Firebird client from the kit. Safe to call from every test.
inline void initialize_core()
{
    firestudio::core::initialize({firebird_client_library()});
}

// A unique database file path in the temp folder, deleted again when the test ends.
class TempDatabase
{
public:
    TempDatabase()
    {
        static std::atomic<int> counter{0};
        const auto stamp = std::chrono::steady_clock::now().time_since_epoch().count();
        path_ = std::filesystem::temp_directory_path()
            / ("firestudio-test-" + std::to_string(stamp) + "-" + std::to_string(counter++) + ".fdb");
    }

    ~TempDatabase()
    {
        std::error_code ignored;
        std::filesystem::remove(path_, ignored);
    }

    TempDatabase(const TempDatabase&) = delete;
    TempDatabase& operator=(const TempDatabase&) = delete;

    std::string path() const { return path_.string(); }
    bool exists() const { return std::filesystem::exists(path_); }

private:
    std::filesystem::path path_;
};

// Whether `text` contains `part`, ignoring ASCII letter case (Firebird reports Windows paths upper-cased).
inline bool contains_ignoring_case(std::string text, std::string part)
{
    const auto lower = [](std::string& s) {
        for (auto& c : s)
            c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    };
    lower(text);
    lower(part);
    return text.find(part) != std::string::npos;
}

// A checked-in test database from tests/fixtures (made by eng/make-test-databases.ps1), which the build
// copies next to the tests. FIRESTUDIO_TEST_FIXTURES names that folder (eng/run-tests.ps1 and the
// Visual Studio debugger settings set it).
inline std::filesystem::path fixture_path(const std::string& name)
{
    const auto folder = environment("FIRESTUDIO_TEST_FIXTURES");
    REQUIRE_MESSAGE(!folder.empty(),
        "FIRESTUDIO_TEST_FIXTURES is not set. Point it at the fixtures folder next to the tests, "
        "or run the tests with eng/run-tests.ps1.");

    auto path = std::filesystem::path(folder) / name;
    REQUIRE_MESSAGE(std::filesystem::exists(path), "Test database not found: " << path.string());
    return path;
}

// A temporary copy of a fixture, so tests never change the checked-in file.
class FixtureCopy : public TempDatabase
{
public:
    explicit FixtureCopy(const std::string& name)
    {
        std::filesystem::copy_file(fixture_path(name), path(), std::filesystem::copy_options::overwrite_existing);
    }
};

} // namespace test_support
