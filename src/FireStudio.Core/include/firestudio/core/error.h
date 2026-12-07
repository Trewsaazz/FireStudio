#pragma once

#include <algorithm>
#include <cstdint>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

namespace firestudio::core {

// Broad category of a core failure. The bridge mirrors these values in CoreErrorKind.
enum class ErrorKind
{
    Internal,        // A bug or unexpected state inside FireStudio.
    InvalidArgument, // The caller passed something invalid.
    Connection,      // Could not reach or talk to the Firebird server.
    Database,        // Firebird reported an error for a statement or operation.
    Cancelled,       // The statement was stopped by Connection::cancel().
};

// The exception type thrown by the core. Messages are UTF-8 and meant to be shown to users.
// An error that came from Firebird also carries what Firebird said in codes: its GDS codes
// (iberror.h, e.g. 335544580 for an unknown table), SQLCODE and SQLSTATE.
class Error : public std::runtime_error
{
public:
    Error(ErrorKind kind, const std::string& message)
        : std::runtime_error(message)
        , kind_(kind)
    {
    }

    Error(ErrorKind kind, const std::string& message, std::vector<std::int64_t> codes, int sqlcode, std::string sqlstate)
        : std::runtime_error(message)
        , kind_(kind)
        , codes_(std::move(codes))
        , sqlcode_(sqlcode)
        , sqlstate_(std::move(sqlstate))
    {
    }

    [[nodiscard]] ErrorKind kind() const noexcept { return kind_; }

    // Firebird's GDS codes, in the order its status gave them (the general one first, e.g.
    // isc_dsql_error, then the specific ones). Empty for errors that did not come from Firebird.
    [[nodiscard]] const std::vector<std::int64_t>& codes() const noexcept { return codes_; }

    [[nodiscard]] bool has_code(std::int64_t code) const noexcept
    {
        return std::find(codes_.begin(), codes_.end(), code) != codes_.end();
    }

    // The SQLCODE Firebird gives the error (e.g. -204); 0 when unknown.
    [[nodiscard]] int sqlcode() const noexcept { return sqlcode_; }

    // The five-character SQLSTATE (e.g. "42S02"); empty when unknown.
    [[nodiscard]] const std::string& sqlstate() const noexcept { return sqlstate_; }

private:
    ErrorKind kind_;
    std::vector<std::int64_t> codes_;
    int sqlcode_ = 0;
    std::string sqlstate_;
};

} // namespace firestudio::core
