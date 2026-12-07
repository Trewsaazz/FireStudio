#include <firestudio/core/connection.h>
#include <firestudio/core/error.h>

#include "test_support.h"

#include <doctest.h>

#include <cstdint>
#include <memory>
#include <string>

using firestudio::core::Connection;
using firestudio::core::ConnectionParameters;
using firestudio::core::Error;
using firestudio::core::ErrorKind;

namespace {

// Firebird's GDS codes (iberror.h), spelled out so the tests do not depend on Firebird's headers.
constexpr std::int64_t isc_dsql_relation_err = 335544580;
constexpr std::int64_t isc_unique_key_violation = 335544665;

std::unique_ptr<Connection> new_database(const test_support::TempDatabase& database)
{
    test_support::initialize_core();
    ConnectionParameters parameters;
    parameters.database = database.path();
    parameters.user = "SYSDBA";
    return Connection::create(parameters);
}

// What `sql` throws; fails the test if it runs.
Error error_from(Connection& connection, const std::string& sql)
{
    try
    {
        (void)connection.execute(sql);
    }
    catch (const Error& error)
    {
        return error;
    }
    FAIL("the statement did not fail: " << sql);
    return Error(ErrorKind::Internal, "");
}

} // namespace

TEST_CASE("Error carries its kind and message")
{
    const Error error(ErrorKind::Connection, "Server not reachable");

    CHECK(error.kind() == ErrorKind::Connection);
    CHECK(std::string(error.what()) == "Server not reachable");
}

TEST_CASE("Error is a std::exception")
{
    // Checked through a base reference rather than throw/catch, which MSVC flags as unreachable code.
    const Error error(ErrorKind::Database, "Table not found");
    const std::exception& base = error;

    CHECK(std::string(base.what()) == "Table not found");
}

TEST_CASE("Error made by FireStudio itself carries no Firebird codes")
{
    const Error error(ErrorKind::InvalidArgument, "The connection is closed.");

    CHECK(error.codes().empty());
    CHECK_FALSE(error.has_code(isc_dsql_relation_err));
    CHECK(error.sqlcode() == 0);
    CHECK(error.sqlstate().empty());
}

TEST_CASE("Firebird's error codes, SQLCODE and SQLSTATE reach the Error")
{
    test_support::TempDatabase database;
    auto connection = new_database(database);

    SUBCASE("an unknown table")
    {
        const auto error = error_from(*connection, "select * from no_such_table");
        CHECK(error.kind() == ErrorKind::Database);
        CHECK(error.has_code(isc_dsql_relation_err));
        CHECK(error.sqlcode() == -204);
        CHECK(error.sqlstate() == "42S02");
    }

    SUBCASE("a unique key violation")
    {
        connection->execute("create table t (id int not null primary key)");
        connection->execute("insert into t values (1)");

        const auto error = error_from(*connection, "insert into t values (1)");
        CHECK(error.has_code(isc_unique_key_violation));
        CHECK(error.sqlcode() == -803);
        CHECK(error.sqlstate() == "23000");
    }

    SUBCASE("the codes keep Firebird's order")
    {
        const auto error = error_from(*connection, "select * from no_such_table");
        REQUIRE(error.codes().size() >= 2);
        CHECK(error.codes().front() == 335544569); // isc_dsql_error: "Dynamic SQL Error" comes first.
    }
}
