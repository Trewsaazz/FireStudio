#pragma once

// Internal to FireStudio.Core: the only place that talks to the Firebird OO API.
// Public core headers never include this, so Firebird types stay out of the bridge.

#include <firestudio/core/connection.h>
#include <firestudio/core/error.h>

#include <firebird/Interface.h>

#include <string>
#include <string_view>

namespace firestudio::core::firebird {

// The loaded Firebird client library (fbclient). Loaded once and kept until the process exits.
class Client
{
public:
    // fbclient's isc_sqlcode and fb_sqlstate (C API), which map a status vector to its SQLCODE and
    // SQLSTATE.
    using SqlCodeFunction = ISC_LONG(ISC_EXPORT*)(const ISC_STATUS*);
    using SqlStateFunction = void(ISC_EXPORT*)(char*, const ISC_STATUS*);

    // Loads the client library. Does nothing if a client is already loaded. Throws Error on failure.
    static void load(const std::string& library);

    // The loaded client. Throws Error(Internal) if load() has not succeeded.
    static Client& get();

    Firebird::IMaster* master() const noexcept { return master_; }
    Firebird::IUtil* util() const noexcept { return util_; }
    Firebird::IProvider* provider() const noexcept { return provider_; }

    const std::string& library() const noexcept { return library_; }
    unsigned major_version() const noexcept { return util_->getClientVersion() >> 8; }
    unsigned minor_version() const noexcept { return util_->getClientVersion() & 0xFF; }

    // The SQLCODE and SQLSTATE fbclient maps a status vector to; 0 and "" if the library lacks
    // the function.
    int sqlcode(const ISC_STATUS* status) const noexcept;
    std::string sqlstate(const ISC_STATUS* status) const;

private:
    Client(std::string library, Firebird::IMaster* master, SqlCodeFunction sqlcode, SqlStateFunction sqlstate);

    std::string library_;
    Firebird::IMaster* master_;
    Firebird::IUtil* util_;
    Firebird::IProvider* provider_;
    SqlCodeFunction sqlcode_;
    SqlStateFunction sqlstate_;
};

// Owns a Firebird status object for the duration of one or more API calls.
class Status
{
public:
    Status();
    ~Status();

    Status(const Status&) = delete;
    Status& operator=(const Status&) = delete;

    Firebird::ThrowStatusWrapper* get() noexcept { return &wrapper_; }

private:
    Firebird::ThrowStatusWrapper wrapper_;
};

// Whether Firebird's error carries the given error code (e.g. isc_cancelled) anywhere in its status.
bool has_error_code(const Firebird::FbException& error, ISC_STATUS code);

// Whether Firebird's error means the connection itself is gone (network failure, shutdown).
bool is_connection_lost(const Firebird::FbException& error);

// What a failed prepare says about the statement: its SQLCODE, kind and position.
SqlProblem describe_problem(const Firebird::FbException& error);

// Converts a Firebird error into firestudio::core::Error of the given kind, logging it with context.
// An error that says the operation was cancelled (isc_cancelled) becomes Error(Cancelled) instead.
[[noreturn]] void throw_error(const Firebird::FbException& error, ErrorKind kind, std::string_view context);

} // namespace firestudio::core::firebird
