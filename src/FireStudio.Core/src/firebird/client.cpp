#include "client.h"

#include <firestudio/core/log.h>

#include <mutex>
#include <string>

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

GetMasterInterface load_entry_point(const std::string& library)
{
    const auto path = to_wide(library);
    const bool has_directory = path.find_first_of(L"\\/") != std::wstring::npos;

    // With a full path, resolve fbclient's own dependencies from its folder too.
    HMODULE module = LoadLibraryExW(path.c_str(), nullptr, has_directory ? LOAD_WITH_ALTERED_SEARCH_PATH : 0);
    if (!module)
        throw Error(ErrorKind::Internal,
            "The Firebird client library could not be loaded (" + library + ", error " + std::to_string(GetLastError()) + ").");

    auto entry = reinterpret_cast<GetMasterInterface>(
        reinterpret_cast<void*>(GetProcAddress(module, "fb_get_master_interface")));
    if (!entry)
        throw Error(ErrorKind::Internal, library + " is not a Firebird 3.0 or newer client library.");

    return entry;
}

#else

GetMasterInterface load_entry_point(const std::string& library)
{
    void* module = dlopen(library.c_str(), RTLD_NOW);
    if (!module)
        throw Error(ErrorKind::Internal,
            "The Firebird client library could not be loaded (" + library + ": " + dlerror() + ").");

    auto entry = reinterpret_cast<GetMasterInterface>(dlsym(module, "fb_get_master_interface"));
    if (!entry)
        throw Error(ErrorKind::Internal, library + " is not a Firebird 3.0 or newer client library.");

    return entry;
}

#endif

} // namespace

Client::Client(std::string library, Firebird::IMaster* master)
    : library_(std::move(library))
    , master_(master)
    , util_(master->getUtilInterface())
    , provider_(master->getDispatcher())
{
}

void Client::load(const std::string& library)
{
    std::lock_guard lock(client_mutex);
    if (loaded_client)
        return;

    auto entry = load_entry_point(library);
    loaded_client = new Client(library, entry());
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
    // The status vector: pairs of (argument type, value), ending with isc_arg_end; isc_arg_cstring takes three.
    for (const auto* p = error.getStatus()->getErrors(); p[0] != isc_arg_end;)
    {
        if (p[0] == isc_arg_gds && p[1] == code)
            return true;
        p += p[0] == isc_arg_cstring ? 3 : 2;
    }
    return false;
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

    // A statement stopped by Connection::cancel() fails with isc_cancelled, whatever the caller expected.
    if (has_error_code(error, isc_cancelled))
        throw Error(ErrorKind::Cancelled, message);

    throw Error(kind, message);
}

} // namespace firestudio::core::firebird
