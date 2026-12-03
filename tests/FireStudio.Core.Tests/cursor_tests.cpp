#include <firestudio/core/connection.h>
#include <firestudio/core/error.h>
#include <firestudio/core/query.h>

#include "test_support.h"

#include <doctest.h>

#include <atomic>
#include <chrono>
#include <cstdlib>
#include <future>
#include <memory>
#include <thread>

using namespace firestudio::core;
using namespace std::chrono_literals;

namespace {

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

    // A table N with the numbers 1 to count.
    void numbers(int count)
    {
        connection->execute("create table n (i integer not null)");
        connection->execute("execute block as declare i integer = 1; begin while (i <= " + std::to_string(count)
            + ") do begin insert into n values (:i); i = i + 1; end end");
    }

    std::int64_t count(const char* table)
    {
        return std::get<std::int64_t>(connection->execute(std::string("select count(*) from ") + table).rows[0][0]);
    }
};

QueryOptions first_rows(std::size_t count)
{
    QueryOptions options;
    options.max_rows = count;
    return options;
}

std::int64_t number(const std::vector<Value>& row)
{
    return std::get<std::int64_t>(row[0]);
}

// Endless: a cross join far too large to read to the end.
constexpr auto endless = "select a.rdb$field_name from rdb$fields a, rdb$fields b, rdb$fields c, rdb$fields d";

constexpr auto quick = "select 1 from rdb$database";

} // namespace

TEST_CASE("a cursor reads a large result in batches, nothing lost or repeated")
{
    TestDatabase db;
    db.numbers(2500);

    auto cursor = db.connection->open_query("select i from n order by i", {}, first_rows(1000));

    REQUIRE(cursor->first().rows.size() == 1000);
    CHECK(cursor->first().truncated);
    CHECK_FALSE(cursor->finished());
    CHECK(number(cursor->first().rows.front()) == 1);
    CHECK(number(cursor->first().rows.back()) == 1000);

    const auto second = cursor->fetch(1000);
    REQUIRE(second.size() == 1000);
    CHECK(number(second.front()) == 1001);
    CHECK(number(second.back()) == 2000);
    CHECK_FALSE(cursor->finished());

    const auto third = cursor->fetch(1000);
    REQUIRE(third.size() == 500);
    CHECK(number(third.front()) == 2001);
    CHECK(number(third.back()) == 2500);
    CHECK(cursor->finished());

    CHECK(cursor->fetch(1000).empty());
}

TEST_CASE("a result that fits is finished at once")
{
    TestDatabase db;
    db.numbers(10);

    auto cursor = db.connection->open_query("select i from n", {}, first_rows(1000));

    CHECK(cursor->first().rows.size() == 10);
    CHECK_FALSE(cursor->first().truncated);
    CHECK(cursor->finished());
}

TEST_CASE("a statement that is not a SELECT runs and commits at once")
{
    TestDatabase db;
    db.numbers(0);

    auto cursor = db.connection->open_query("insert into n values (?)", {"7"}, first_rows(1000));

    CHECK(cursor->finished());
    CHECK(cursor->first().rows_affected == 1);
    CHECK(db.count("n") == 1); // Committed: visible to another transaction.
}

TEST_CASE("closing a cursor ends the query")
{
    TestDatabase db;
    db.numbers(1500);
    auto cursor = db.connection->open_query("select i from n", {}, first_rows(1000));
    REQUIRE_FALSE(cursor->finished());

    cursor->close();

    CHECK(cursor->finished());
    CHECK(cursor->fetch(1000).empty());
    CHECK_NOTHROW(cursor->close());
}

TEST_CASE("other statements run while a cursor is open")
{
    TestDatabase db;
    db.numbers(1500);
    auto cursor = db.connection->open_query("select i from n order by i", {}, first_rows(1000));

    CHECK(db.connection->execute(quick).rows.size() == 1);
    db.connection->execute("insert into n values (9999)");

    const auto rest = cursor->fetch(1000);
    REQUIRE_FALSE(rest.empty());
    CHECK(number(rest.front()) == 1001);
}

TEST_CASE("a cursor outlives its connection safely")
{
    TestDatabase db;
    db.numbers(1500);
    auto cursor = db.connection->open_query("select i from n", {}, first_rows(1000));

    db.connection->close();

    CHECK(cursor->finished());
    CHECK_THROWS_AS(cursor->fetch(1000), Error);

    db.connection.reset();
    CHECK_NOTHROW(cursor->close());
    cursor.reset();
}

TEST_CASE("a stop flag set during a fetch returns the rows read so far and keeps the query open")
{
    TestDatabase db;
    auto cursor = db.connection->open_query(endless, {}, first_rows(1000));
    REQUIRE_FALSE(cursor->finished());

    std::atomic<bool> stop = false;
    auto fetching = std::async(std::launch::async, [&] { return cursor->fetch(1'000'000'000, &stop); });
    std::this_thread::sleep_for(300ms);
    stop = true;

    if (fetching.wait_for(30s) != std::future_status::ready)
    {
        MESSAGE("The fetch was still running 30 s after its stop flag was set");
        std::abort();
    }
    CHECK_FALSE(fetching.get().empty());
    CHECK_FALSE(cursor->finished());
    CHECK(cursor->fetch(5).size() == 5);
}

TEST_CASE("cancel during a fetch stops it, and the connection still works")
{
    TestDatabase db;
    auto& connection = *db.connection;
    auto cursor = connection.open_query(endless, {}, first_rows(1000));
    REQUIRE_FALSE(cursor->finished());

    std::atomic<bool> stop = false;
    auto fetching = std::async(std::launch::async, [&] { return cursor->fetch(1'000'000'000, &stop); });
    std::this_thread::sleep_for(300ms);
    stop = true;
    connection.cancel();

    if (fetching.wait_for(30s) != std::future_status::ready)
    {
        MESSAGE("The fetch was still running 30 s after cancel()");
        std::abort();
    }
    // Either the stop flag ended the read between rows (the query stays open), or Firebird's
    // cancel interrupted it (which ends the query).
    try
    {
        fetching.get();
        CHECK_FALSE(cursor->finished());
    }
    catch (const Error& e)
    {
        CHECK(e.kind() == ErrorKind::Cancelled);
        CHECK(cursor->finished());
    }
    CHECK(connection.execute(quick).rows.size() == 1);
}

TEST_CASE("a stop flag set before a fetch cancels it, and the query stays open")
{
    TestDatabase db;
    db.numbers(1500);
    auto cursor = db.connection->open_query("select i from n order by i", {}, first_rows(1000));

    std::atomic<bool> stop = true;
    try
    {
        cursor->fetch(1000, &stop);
        FAIL("The fetch ignored the stop flag");
    }
    catch (const Error& e)
    {
        CHECK(e.kind() == ErrorKind::Cancelled);
    }
    REQUIRE_FALSE(cursor->finished());
    const auto rest = cursor->fetch(1000);
    REQUIRE(rest.size() == 500);
    CHECK(number(rest.front()) == 1001);
}
