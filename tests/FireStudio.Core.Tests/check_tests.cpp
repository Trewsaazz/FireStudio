// Connection::check: prepares a statement without running it, and says what Firebird finds wrong
// with it, and where.

#include <firestudio/core/connection.h>
#include <firestudio/core/error.h>
#include <firestudio/core/query.h>

#include "test_support.h"

#include <doctest.h>

#include <memory>
#include <string>

using namespace firestudio::core;

namespace {

ConnectionParameters embedded(const std::string& database)
{
    ConnectionParameters parameters;
    parameters.database = database;
    parameters.user = "SYSDBA";
    parameters.charset = "UTF8";
    return parameters;
}

struct TestDatabase
{
    test_support::TempDatabase file;
    std::unique_ptr<Connection> connection;

    TestDatabase()
    {
        test_support::initialize_core();
        connection = Connection::create(embedded(file.path()));
    }

    std::int64_t count(const char* table)
    {
        return std::get<std::int64_t>(connection->execute(std::string("select count(*) from ") + table).rows[0][0]);
    }
};

} // namespace

TEST_CASE("check finds nothing wrong with a valid statement, and runs nothing")
{
    TestDatabase db;
    db.connection->execute("create table t (i integer check (i > 0))");
    db.connection->execute("insert into t values (1)");

    // Run, the first would fail its CHECK constraint and the second would empty the table.
    CHECK_FALSE(db.connection->check("insert into t values (-1)").has_value());
    CHECK_FALSE(db.connection->check("delete from t").has_value());
    CHECK_FALSE(db.connection->check("select * from rdb$database where 1 = ?").has_value());

    CHECK(db.count("t") == 1);
}

TEST_CASE("check reports a syntax error with its line and column")
{
    TestDatabase db;

    const auto first = db.connection->check("selec 1 from rdb$database");
    REQUIRE(first.has_value());
    CHECK(first->kind == ProblemKind::Syntax);
    CHECK(first->sqlcode == -104);
    CHECK(first->line == 1);
    CHECK(first->column == 1);
    CHECK(first->message.find("Token unknown") != std::string::npos);

    const auto later = db.connection->check("select 1\nfrom rdb$database\nwhere )");
    REQUIRE(later.has_value());
    CHECK(later->kind == ProblemKind::Syntax);
    CHECK(later->line == 3);
    CHECK(later->column == 7);
}

TEST_CASE("check reports an unknown table or column, with where it is used")
{
    TestDatabase db;

    const auto table = db.connection->check("select * from nowhere");
    REQUIRE(table.has_value());
    CHECK(table->kind == ProblemKind::UnknownObject);
    CHECK(table->line == 1);
    CHECK(table->column == 15);

    const auto column = db.connection->check("select nope from rdb$database");
    REQUIRE(column.has_value());
    CHECK(column->kind == ProblemKind::UnknownObject);
    CHECK(column->line == 1);
    CHECK(column->column == 8);
}

TEST_CASE("check counts columns in UTF-8 bytes, as Firebird does")
{
    TestDatabase db;

    // 'é😀' takes 8 bytes (quote, 2, 4, quote) but 4 UTF-16 units: NOPE starts at byte 23.
    const auto problem = db.connection->check("select '\xC3\xA9\xF0\x9F\x98\x80' as a, nope from rdb$database");

    REQUIRE(problem.has_value());
    CHECK(problem->kind == ProblemKind::UnknownObject);
    CHECK(problem->column == 23);
}

TEST_CASE("check leaves the connection usable, and a closed connection says so")
{
    TestDatabase db;
    REQUIRE(db.connection->check("selec").has_value());

    CHECK(db.connection->execute("select 1 from rdb$database").rows.size() == 1);

    db.connection->close();
    CHECK_THROWS_AS((void)db.connection->check("select 1 from rdb$database"), Error);
}

TEST_CASE("check works the same on Firebird 3.0 (Engine12)")
{
    test_support::initialize_core();
    test_support::FixtureCopy file("fb3-ods12.fdb");
    auto connection = Connection::open(embedded(file.path()));

    CHECK_FALSE(connection->check("select * from customers").has_value());

    const auto syntax = connection->check("select 1\nfrom rdb$database\nwhere )");
    REQUIRE(syntax.has_value());
    CHECK(syntax->kind == ProblemKind::Syntax);
    CHECK(syntax->line == 3);
    CHECK(syntax->column == 7);

    const auto table = connection->check("select * from nowhere");
    REQUIRE(table.has_value());
    CHECK(table->kind == ProblemKind::UnknownObject);
    CHECK(table->column == 15);
}

TEST_CASE("estimated plans use Firebird's optimizer without executing SQL")
{
    const auto verify = [](Connection& db) {
        db.execute("create table plan_test (id integer primary key, amount integer)");
        db.execute("insert into plan_test values (1, 10)");

        const auto scan = db.get_execution_plan("select * from plan_test plan (plan_test natural)");
        CHECK(scan.detailed.find("Table \"PLAN_TEST\" Full Scan") != std::string::npos);
        CHECK(scan.compact.find("PLAN_TEST NATURAL") != std::string::npos);

        const auto lookup = db.get_execution_plan("select * from plan_test where id = ?");
        CHECK(lookup.detailed.find("Index \"") != std::string::npos);
        CHECK(lookup.compact.find("PLAN_TEST INDEX (") != std::string::npos);

        const auto order = db.get_execution_plan("select * from plan_test order by id");
        CHECK(order.detailed.find("Full Scan") != std::string::npos);
        CHECK(order.compact.find("PLAN_TEST ORDER ") != std::string::npos);

        CHECK_THROWS_WITH_AS((void)db.get_execution_plan("selec * from plan_test"),
            doctest::Contains("Token unknown"), Error);

        const auto update = db.get_execution_plan("update plan_test set amount = 99 where id = 1");
        CHECK(update.detailed.find("Index \"") != std::string::npos);
        const auto amount = db.execute("select amount from plan_test");
        REQUIRE(amount.rows.size() == 1);
        CHECK(std::get<std::int64_t>(amount.rows[0][0]) == 10);

        const auto ddl = db.get_execution_plan("create table still_missing (id integer)");
        CHECK(ddl.detailed.empty());
        CHECK(ddl.compact.empty());
        CHECK_THROWS_AS((void)db.execute("select * from still_missing"), Error);
    };

    SUBCASE("Firebird 5")
    {
        TestDatabase db;
        REQUIRE(db.connection->info().ods_major == 13);
        verify(*db.connection);
    }

    SUBCASE("Firebird 3")
    {
        test_support::initialize_core();
        test_support::FixtureCopy file("fb3-ods12.fdb");
        auto db = Connection::open(embedded(file.path()));
        REQUIRE(db->info().ods_major == 12);
        verify(*db);
    }
}

TEST_CASE("check and execute give a statement's failure the same SQLCODE")
{
    TestDatabase db;
    db.connection->execute("create table t (i integer)");

    for (const auto* sql : {"select * from nowhere", "select nope from t", "selec 1 from rdb$database", "insert into t (nope) values (1)"})
    {
        CAPTURE(sql);
        const auto problem = db.connection->check(sql);
        REQUIRE(problem.has_value());
        try
        {
            (void)db.connection->execute(sql);
            FAIL("the statement ran");
        }
        catch (const Error& error)
        {
            CHECK(problem->sqlcode != 0);
            CHECK(problem->sqlcode == error.sqlcode());
        }
    }
}
