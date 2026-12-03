#include <firestudio/core/connection.h>
#include <firestudio/core/error.h>
#include <firestudio/core/query.h>

#include "test_support.h"

#include <doctest.h>

#include <atomic>
#include <chrono>
#include <future>
#include <memory>
#include <thread>

using namespace firestudio::core;
using namespace std::chrono_literals;

namespace {

// Long enough never to finish on its own.
constexpr auto endless = "select count(*) from rdb$fields a, rdb$fields b, rdb$fields c, rdb$fields d";

constexpr auto quick = "select 1 from rdb$database";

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

// Starts the endless statement on another thread, cancels it after a moment, and returns the
// kind of error it ended with.
ErrorKind run_and_cancel(Connection& connection)
{
    auto running = std::async(std::launch::async, [&connection] { connection.execute(endless); });
    std::this_thread::sleep_for(300ms);
    connection.cancel();

    // If cancel does not work the statement never ends: fail instead of hanging (the thread is left
    // behind, and the process exits when the tests end).
    if (running.wait_for(30s) != std::future_status::ready)
    {
        FAIL("The statement was still running 30 s after cancel()");
        std::abort();
    }

    try
    {
        running.get();
    }
    catch (const Error& e)
    {
        return e.kind();
    }
    FAIL("The endless statement returned");
    return ErrorKind::Internal;
}

} // namespace

TEST_CASE("cancel stops a running statement with Error(Cancelled)")
{
    TestDatabase db;
    CHECK(run_and_cancel(*db.connection) == ErrorKind::Cancelled);
}

TEST_CASE("a stop flag set before the statement starts cancels it")
{
    // The caller set its stop flag and called cancel() just before execute() began: cancel() had
    // nothing to raise then, so execute() must see the flag itself, or the statement runs forever.
    TestDatabase db;
    std::atomic<bool> stop = true;
    db.connection->cancel();

    auto running = std::async(std::launch::async, [&] { db.connection->execute(endless, {}, {}, &stop); });
    if (running.wait_for(30s) != std::future_status::ready)
    {
        MESSAGE("The statement ignored a stop flag set before it started");
        std::abort();
    }

    try
    {
        running.get();
        FAIL("The endless statement returned");
    }
    catch (const Error& e)
    {
        CHECK(e.kind() == ErrorKind::Cancelled);
    }
    CHECK(db.connection->execute(quick).rows.size() == 1);
}

TEST_CASE("the connection runs statements normally after a cancel")
{
    TestDatabase db;
    REQUIRE(run_and_cancel(*db.connection) == ErrorKind::Cancelled);

    CHECK(db.connection->execute(quick).rows.size() == 1);
}

TEST_CASE("cancel without a running statement does nothing")
{
    TestDatabase db;
    db.connection->cancel();
    CHECK(db.connection->execute(quick).rows.size() == 1);

    db.connection->close();
    CHECK_NOTHROW(db.connection->cancel());
}

TEST_CASE("a cancel raised as a statement finishes never fails the next statement")
{
    TestDatabase db;
    auto& connection = *db.connection;

    // Each round raises one cancel at a later moment (0 to 3 ms) into a short statement, then checks
    // that a statement nobody cancels still runs: Firebird must not keep a cancel that arrived late.
    for (int round = 0; round < 3000; ++round)
    {
        std::thread canceller([&connection, round] {
            // Spin rather than sleep: Windows sleeps are far coarser than a short statement.
            const auto at = std::chrono::steady_clock::now() + std::chrono::microseconds(round % 300 * 10);
            while (std::chrono::steady_clock::now() < at)
            {
            }
            connection.cancel();
        });
        try
        {
            connection.execute(quick);
        }
        catch (const Error& e)
        {
            CHECK(e.kind() == ErrorKind::Cancelled);
        }
        canceller.join();

        INFO("round " << round);
        REQUIRE(connection.execute(quick).rows.size() == 1);
    }
}

TEST_CASE("a statement reported as cancelled changed nothing, one that succeeded is committed")
{
    // INSERT ... RETURNING a NUMERIC column: after the insert commits, FireStudio looks up the
    // column's declared precision. A cancel landing there must not turn a committed insert into
    // "cancelled" (re-running it would insert the row twice).
    TestDatabase db;
    auto& connection = *db.connection;
    connection.execute("create table t (id integer, amount numeric(10, 2))");

    const auto count = [&] { return std::get<std::int64_t>(connection.execute("select count(*) from t").rows[0][0]); };

    for (int round = 0; round < 1500; ++round)
    {
        const auto before = count();
        std::thread canceller([&connection, round] {
            const auto at = std::chrono::steady_clock::now() + std::chrono::microseconds(round % 300 * 10);
            while (std::chrono::steady_clock::now() < at)
            {
            }
            connection.cancel();
        });
        bool cancelled = false;
        try
        {
            connection.execute("insert into t (id, amount) values (1, 2.5) returning amount");
        }
        catch (const Error& e)
        {
            REQUIRE(e.kind() == ErrorKind::Cancelled);
            cancelled = true;
        }
        canceller.join();

        INFO("round " << round << (cancelled ? ": cancelled" : ": succeeded"));
        REQUIRE(count() == before + (cancelled ? 0 : 1));
    }
}
