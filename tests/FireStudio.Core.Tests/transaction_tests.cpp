#include <firestudio/core/connection.h>
#include <firestudio/core/error.h>
#include <firestudio/core/query.h>

#include "test_support.h"

#include <doctest.h>

#include <memory>
#include <string>

using namespace firestudio::core;

namespace {

// A fresh embedded database for one test.
struct TestDatabase
{
    test_support::TempDatabase file;
    std::unique_ptr<Connection> connection;

    TestDatabase()
    {
        test_support::initialize_core();
        ConnectionParameters parameters;
        parameters.database = file.path();
        parameters.user = "SYSDBA";
        connection = Connection::create(parameters);
    }
};

std::int64_t row_count(Connection& connection, const char* table)
{
    const auto result = connection.execute(std::string("select count(*) from ") + table);
    return std::get<std::int64_t>(result.rows[0][0]);
}

} // namespace

TEST_CASE("a rolled-back transaction leaves nothing behind")
{
    TestDatabase db;
    auto& c = *db.connection;
    c.execute("create table people (id integer not null primary key, name varchar(40))");

    auto tx = c.begin_transaction();
    tx->execute("insert into people values (1, 'Ada')");
    tx->execute("insert into people values (2, 'Grace')");
    CHECK(row_count(c, "people") == 0); // Not visible outside the transaction yet.

    tx->rollback();
    CHECK(row_count(c, "people") == 0);
}

TEST_CASE("a committed transaction persists everything run through it")
{
    TestDatabase db;
    auto& c = *db.connection;
    c.execute("create table people (id integer not null primary key, name varchar(40))");

    auto tx = c.begin_transaction();
    tx->execute("insert into people values (1, 'Ada')");
    tx->execute("insert into people values (2, 'Grace')");
    tx->commit();

    const auto result = c.execute("select name from people order by id");
    REQUIRE(result.rows.size() == 2);
    CHECK(std::get<std::string>(result.rows[0][0]) == "Ada");
    CHECK(std::get<std::string>(result.rows[1][0]) == "Grace");
}

TEST_CASE("destroying a transaction without committing rolls it back")
{
    TestDatabase db;
    auto& c = *db.connection;
    c.execute("create table people (id integer not null primary key)");

    {
        auto tx = c.begin_transaction();
        tx->execute("insert into people values (1)");
        // tx goes out of scope here, uncommitted.
    }

    CHECK(row_count(c, "people") == 0);
}

TEST_CASE("a statement that fails leaves the transaction usable for an explicit rollback")
{
    TestDatabase db;
    auto& c = *db.connection;
    c.execute("create table people (id integer not null primary key)");

    auto tx = c.begin_transaction();
    tx->execute("insert into people values (1)");

    try
    {
        tx->execute("insert into people values (1)"); // Duplicate primary key.
        FAIL("expected firestudio::core::Error");
    }
    catch (const Error& e)
    {
        CHECK(e.kind() == ErrorKind::Database);
    }

    tx->rollback();
    CHECK(row_count(c, "people") == 0);
}

TEST_CASE("commit or rollback cannot run twice")
{
    TestDatabase db;
    auto& c = *db.connection;

    auto tx = c.begin_transaction();
    tx->commit();

    try
    {
        tx->commit();
        FAIL("expected firestudio::core::Error");
    }
    catch (const Error& e)
    {
        CHECK(e.kind() == ErrorKind::InvalidArgument);
    }

    try
    {
        tx->rollback();
        FAIL("expected firestudio::core::Error");
    }
    catch (const Error& e)
    {
        CHECK(e.kind() == ErrorKind::InvalidArgument);
    }
}

TEST_CASE("a connection stays usable for its own execute() while a transaction is open")
{
    TestDatabase db;
    auto& c = *db.connection;
    c.execute("create table people (id integer not null primary key)");

    auto tx = c.begin_transaction();
    tx->execute("insert into people values (1)");

    // execute() runs in its own, separate, auto-committed transaction.
    c.execute("insert into people values (2)");
    CHECK(row_count(c, "people") == 1); // Only the auto-committed row is visible so far.

    tx->commit();
    CHECK(row_count(c, "people") == 2);
}
