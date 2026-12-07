#include "client.h"

#include <firestudio/core/log.h>

#include <algorithm>
#include <cstdint>
#include <mutex>
#include <optional>
#include <string>
#include <vector>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#else
#include <dlfcn.h>
#endif

namespace firestudio::core::firebird {

namespace {

using GetMasterInterface = Firebird::IMaster* (*)();

// What load_library found: the OO API's entry point, and the two C API functions FireStudio uses
// for error codes (null if the library lacks them).
struct Library
{
    GetMasterInterface entry = nullptr;
    Client::SqlCodeFunction sqlcode = nullptr;
    Client::SqlStateFunction sqlstate = nullptr;
};

std::mutex client_mutex;

// Deliberately never deleted: fbclient stays loaded until the process exits, and releasing its
// interfaces from a static destructor could run after fbclient has shut itself down.
Client* loaded_client = nullptr;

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

template <typename Function>
Function find_function(HMODULE module, const char* name)
{
    return reinterpret_cast<Function>(reinterpret_cast<void*>(GetProcAddress(module, name)));
}

Library load_library(const std::string& library)
{
    const auto path = to_wide(library);
    const bool has_directory = path.find_first_of(L"\\/") != std::wstring::npos;

    // With a full path, resolve fbclient's own dependencies from its folder too.
    HMODULE module = LoadLibraryExW(path.c_str(), nullptr, has_directory ? LOAD_WITH_ALTERED_SEARCH_PATH : 0);
    if (!module)
        throw Error(ErrorKind::Internal,
            "The Firebird client library could not be loaded (" + library + ", error " + std::to_string(GetLastError()) + ").");

    Library found;
    found.entry = find_function<GetMasterInterface>(module, "fb_get_master_interface");
    if (!found.entry)
        throw Error(ErrorKind::Internal, library + " is not a Firebird 3.0 or newer client library.");

    found.sqlcode = find_function<Client::SqlCodeFunction>(module, "isc_sqlcode");
    found.sqlstate = find_function<Client::SqlStateFunction>(module, "fb_sqlstate");
    return found;
}

#else

template <typename Function>
Function find_function(void* module, const char* name)
{
    return reinterpret_cast<Function>(dlsym(module, name));
}

Library load_library(const std::string& library)
{
    void* module = dlopen(library.c_str(), RTLD_NOW);
    if (!module)
        throw Error(ErrorKind::Internal,
            "The Firebird client library could not be loaded (" + library + ": " + dlerror() + ").");

    Library found;
    found.entry = find_function<GetMasterInterface>(module, "fb_get_master_interface");
    if (!found.entry)
        throw Error(ErrorKind::Internal, library + " is not a Firebird 3.0 or newer client library.");

    found.sqlcode = find_function<Client::SqlCodeFunction>(module, "isc_sqlcode");
    found.sqlstate = find_function<Client::SqlStateFunction>(module, "fb_sqlstate");
    return found;
}

#endif

// Walks a status vector: pairs of (argument type, value), ending with isc_arg_end; isc_arg_cstring
// takes three.
template <typename Visit>
void for_each_argument(const ISC_STATUS* status, Visit&& visit)
{
    for (const auto* p = status; p[0] != isc_arg_end; p += p[0] == isc_arg_cstring ? 3 : 2)
        visit(p);
}

} // namespace

Client::Client(std::string library, Firebird::IMaster* master, SqlCodeFunction sqlcode, SqlStateFunction sqlstate)
    : library_(std::move(library))
    , master_(master)
    , util_(master->getUtilInterface())
    , provider_(master->getDispatcher())
    , sqlcode_(sqlcode)
    , sqlstate_(sqlstate)
{
}

void Client::load(const std::string& library)
{
    std::lock_guard lock(client_mutex);
    if (loaded_client)
        return;

    const auto found = load_library(library);
    loaded_client = new Client(library, found.entry(), found.sqlcode, found.sqlstate);
}

int Client::sqlcode(const ISC_STATUS* status) const noexcept
{
    return sqlcode_ ? static_cast<int>(sqlcode_(status)) : 0;
}

std::string Client::sqlstate(const ISC_STATUS* status) const
{
    if (!sqlstate_)
        return {};
    char buffer[FB_SQLSTATE_SIZE] = {};
    sqlstate_(buffer, status);
    return buffer;
}

Client& Client::get()
{
    std::lock_guard lock(client_mutex);
    if (!loaded_client)
        throw Error(ErrorKind::Internal, "The Firebird client is not loaded. Call firestudio::core::initialize() first.");

    return *loaded_client;
}

Status::Status()
    : wrapper_(Client::get().master()->getStatus())
{
}

Status::~Status()
{
    wrapper_.dispose();
}

bool has_error_code(const Firebird::FbException& error, ISC_STATUS code)
{
    auto found = false;
    for_each_argument(error.getStatus()->getErrors(), [&](const ISC_STATUS* p) {
        found = found || (p[0] == isc_arg_gds && p[1] == code);
    });
    return found;
}

bool is_connection_lost(const Firebird::FbException& error)
{
    for (const ISC_STATUS code : {isc_network_error, isc_net_read_err, isc_net_write_err, isc_conn_lost, isc_lost_db_connection,
             isc_shutdown, isc_att_shutdown})
    {
        if (has_error_code(error, code))
            return true;
    }
    return false;
}

SqlProblem describe_problem(const Firebird::FbException& error)
{
    SqlProblem problem;
    char buffer[2048] = {};
    Client::get().util()->formatStatus(buffer, sizeof(buffer), error.getStatus());
    problem.message = buffer;

    // The status vector: (argument type, value) pairs, isc_arg_cstring taking three. A code's own
    // arguments follow it: isc_sqlerr its SQLCODE; the codes that carry a position, line and column.
    auto syntax = false;
    auto unknown = false;
    for (const auto* p = error.getStatus()->getErrors(); p[0] != isc_arg_end;)
    {
        if (p[0] == isc_arg_gds)
        {
            const auto code = p[1];
            if (code == isc_sqlerr && p[2] == isc_arg_number)
                problem.sqlcode = static_cast<int>(p[3]);
            if (code == isc_dsql_token_unk_err || code == isc_command_end_err || code == isc_command_end_err2)
                syntax = true;
            if (code == isc_dsql_relation_err || code == isc_dsql_field_err || code == isc_dsql_procedure_err
                || code == isc_dsql_function_err)
                unknown = true;
            if ((code == isc_dsql_token_unk_err || code == isc_dsql_line_col_error || code == isc_command_end_err2)
                && problem.line == 0 && p[2] == isc_arg_number && p[4] == isc_arg_number)
            {
                problem.line = static_cast<int>(p[3]);
                problem.column = static_cast<int>(p[5]);
            }
        }
        p += p[0] == isc_arg_cstring ? 3 : 2;
    }

    problem.kind = syntax || problem.sqlcode == -104 ? ProblemKind::Syntax
        : unknown || problem.sqlcode == -204 || problem.sqlcode == -206 ? ProblemKind::UnknownObject
        : ProblemKind::Other;
    return problem;
}

void throw_error(const Firebird::FbException& error, ErrorKind kind, std::string_view context)
{
    char buffer[2048] = {};
    Client::get().util()->formatStatus(buffer, sizeof(buffer), error.getStatus());

    std::string message(buffer);
    log(LogLevel::Error, "Firebird", std::string(context) + ": " + message);

    // The GDS codes in order; the SQLCODE from isc_sqlerr's argument (DSQL errors carry it) or else
    // fbclient's mapping; the SQLSTATE from the status when it has one, or else fbclient's.
    const auto* errors = error.getStatus()->getErrors();
    std::vector<std::int64_t> codes;
    std::optional<int> sqlcode;
    std::string sqlstate;
    for_each_argument(errors, [&](const ISC_STATUS* p) {
        if (p[0] == isc_arg_gds)
        {
            codes.push_back(static_cast<std::int64_t>(p[1]));
            if (p[1] == isc_sqlerr && p[2] == isc_arg_number && !sqlcode)
                sqlcode = static_cast<int>(p[3]);
        }
        else if (p[0] == isc_arg_sql_state && sqlstate.empty() && p[1] != 0)
        {
            sqlstate = reinterpret_cast<const char*>(p[1]);
        }
    });
    auto& client = Client::get();
    if (!sqlcode)
        sqlcode = client.sqlcode(errors);
    if (sqlstate.empty())
        sqlstate = client.sqlstate(errors);

    // A statement stopped by Connection::cancel() fails with isc_cancelled, whatever the caller expected.
    const auto cancelled = std::find(codes.begin(), codes.end(), static_cast<std::int64_t>(isc_cancelled)) != codes.end();
    throw Error(cancelled ? ErrorKind::Cancelled : kind, message, std::move(codes), *sqlcode, std::move(sqlstate));
}

} // namespace firestudio::core::firebird
