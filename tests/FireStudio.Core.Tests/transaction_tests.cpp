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
#include <string>
#include <thread>

using namespace firestudio::core;
using namespace std::chrono_literals;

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

std::int64_t count_in(Transaction& transaction, const char* table)
{
    const auto result = transaction.execute(std::string("select count(*) from ") + table);
    return std::get<std::int64_t>(result.rows[0][0]);
}

// A second connection to the same database file.
std::unique_ptr<Connection> another(const TestDatabase& db)
{
    ConnectionParameters parameters;
    parameters.database = db.file.path();
    parameters.user = "SYSDBA";
    return Connection::open(parameters);
}

TransactionOptions with(Isolation isolation)
{
    TransactionOptions options;
    options.isolation = isolation;
    return options;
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

TEST_CASE("read committed sees what another connection commits; snapshot does not")
{
    TestDatabase db;
    db.connection->execute("create table t (i integer)");
    auto other = another(db);

    auto committed = db.connection->begin_transaction(with(Isolation::ReadCommitted));
    auto snapshot = db.connection->begin_transaction(with(Isolation::Snapshot));
    CHECK(count_in(*committed, "t") == 0);
    CHECK(count_in(*snapshot, "t") == 0);

    other->execute("insert into t values (1)");

    CHECK(count_in(*committed, "t") == 1);
    CHECK(count_in(*snapshot, "t") == 0);
}

TEST_CASE("snapshot table stability keeps others from changing the tables it read")
{
    TestDatabase db;
    db.connection->execute("create table t (i integer)");
    auto other = another(db);

    auto stable = db.connection->begin_transaction(with(Isolation::SnapshotTableStability));
    CHECK(count_in(*stable, "t") == 0);

    CHECK_THROWS_AS(other->execute("insert into t values (1)"), Error);
    stable->rollback();
    other->execute("insert into t values (1)");
}

TEST_CASE("a read-only transaction refuses writes")
{
    TestDatabase db;
    db.connection->execute("create table t (i integer)");
    TransactionOptions options;
    options.read_only = true;

    auto tx = db.connection->begin_transaction(options);

    CHECK(count_in(*tx, "t") == 0);
    CHECK_THROWS_AS(tx->execute("insert into t values (1)"), Error);
}

TEST_CASE("a failed statement undoes only itself; the transaction keeps the earlier work")
{
    TestDatabase db;
    db.connection->execute("create table t (i integer not null primary key)");
    auto tx = db.connection->begin_transaction();
    tx->execute("insert into t values (1)");

    CHECK_THROWS_AS(tx->execute("insert into t values (1)"), Error);
    tx->execute("insert into t values (2)");
    tx->commit();

    CHECK(row_count(*db.connection, "t") == 2);
}

TEST_CASE("a query in a transaction sees its uncommitted rows and reads on in batches")
{
    TestDatabase db;
    db.connection->execute("create table t (i integer)");
    auto tx = db.connection->begin_transaction();
    tx->execute("execute block as declare i integer = 1; begin while (i <= 1500) do begin insert into t values (:i); i = i + 1; end end");

    QueryOptions first;
    first.max_rows = 1000;
    auto cursor = tx->open_query("select i from t order by i", {}, first);

    CHECK(cursor->first().rows.size() == 1000);
    CHECK_FALSE(cursor->finished());
    CHECK(cursor->fetch(1000).size() == 500);
    CHECK(cursor->finished());
    CHECK(row_count(*db.connection, "t") == 0); // Reading to the end committed nothing.
}

TEST_CASE("closing a query in a transaction leaves the transaction open")
{
    TestDatabase db;
    db.connection->execute("create table t (i integer)");
    auto tx = db.connection->begin_transaction();
    tx->execute("execute block as declare i integer = 1; begin while (i <= 1500) do begin insert into t values (:i); i = i + 1; end end");
    QueryOptions first;
    first.max_rows = 1000;
    auto cursor = tx->open_query("select i from t", {}, first);

    cursor->close();

    CHECK(count_in(*tx, "t") == 1500);
    tx->rollback();
    CHECK(row_count(*db.connection, "t") == 0);
}

TEST_CASE("commit ends the transaction's open queries")
{
    TestDatabase db;
    db.connection->execute("create table t (i integer)");
    auto tx = db.connection->begin_transaction();
    tx->execute("execute block as declare i integer = 1; begin while (i <= 1500) do begin insert into t values (:i); i = i + 1; end end");
    QueryOptions first;
    first.max_rows = 1000;
    auto cursor = tx->open_query("select i from t", {}, first);

    tx->commit();

    CHECK(cursor->finished());
    CHECK(cursor->fetch(1000).empty());
    CHECK(row_count(*db.connection, "t") == 1500);
}

TEST_CASE("a statement in a transaction can be stopped, and the transaction keeps its earlier work")
{
    TestDatabase db;
    auto& connection = *db.connection;
    connection.execute("create table t (i integer)");
    auto tx = connection.begin_transaction();
    tx->execute("insert into t values (1)");

    std::atomic<bool> stop = false;
    auto running = std::async(std::launch::async, [&] {
        return tx->execute("select count(*) from rdb$fields a, rdb$fields b, rdb$fields c, rdb$fields d", {}, {}, &stop);
    });
    std::this_thread::sleep_for(300ms);
    stop = true;
    connection.cancel();

    if (running.wait_for(30s) != std::future_status::ready)
    {
        MESSAGE("The statement was still running 30 s after cancel()");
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
    CHECK(count_in(*tx, "t") == 1);
    tx->commit();
    CHECK(row_count(connection, "t") == 1);
}

TEST_CASE("closing the connection rolls back its open transactions")
{
    TestDatabase db;
    db.connection->execute("create table t (i integer)");
    auto tx = db.connection->begin_transaction();
    tx->execute("insert into t values (1)");

    db.connection->close();

    CHECK_THROWS_AS(tx->execute("select 1 from rdb$database"), Error);
    CHECK_THROWS_AS(tx->commit(), Error);
    db.connection.reset();
    tx.reset();

    auto again = another(db);
    CHECK(row_count(*again, "t") == 0);
}

namespace {

QueryOptions autoddl()
{
    QueryOptions options;
    options.ddl_in_own_transaction = true;
    return options;
}

bool table_exists(Connection& connection, const char* name)
{
    const auto result = connection.execute(
        "select count(*) from rdb$relations where rdb$relation_name = ?", {std::string(name)});
    return std::get<std::int64_t>(result.rows[0][0]) == 1;
}

} // namespace

TEST_CASE("with ddl_in_own_transaction, DDL commits at once and the transaction is left as it was")
{
    TestDatabase db;
    auto& c = *db.connection;
    c.execute("create table people (id integer not null primary key)");

    auto tx = c.begin_transaction();
    tx->execute("insert into people values (1)", {}, autoddl());
    const auto ddl = tx->execute("create table pets (id integer)", {}, autoddl());
    CHECK(ddl.statement_type == StatementType::Ddl);

    auto other = another(db);
    CHECK(table_exists(*other, "PETS"));     // Committed already.
    CHECK(row_count(*other, "people") == 0); // The insert is not.

    tx->rollback();
    CHECK(table_exists(c, "PETS"));
    CHECK(row_count(c, "people") == 0);
}

TEST_CASE("without ddl_in_own_transaction, DDL belongs to the transaction")
{
    TestDatabase db;
    auto& c = *db.connection;

    auto tx = c.begin_transaction();
    tx->execute("create table pets (id integer)");
    tx->rollback();

    CHECK_FALSE(table_exists(c, "PETS"));
}

TEST_CASE("with ddl_in_own_transaction, statements that are not DDL stay in the transaction")
{
    TestDatabase db;
    auto& c = *db.connection;
    c.execute("create table people (id integer not null primary key)");
    c.execute("create sequence seq_people");

    auto tx = c.begin_transaction();
    tx->execute("insert into people values (1)", {}, autoddl());
    tx->execute("update people set id = 2", {}, autoddl());
    CHECK(count_in(*tx, "people") == 1);
    tx->rollback();

    CHECK(row_count(c, "people") == 0);
}

TEST_CASE("a DDL statement that fails in its own transaction leaves the explicit transaction usable")
{
    TestDatabase db;
    auto& c = *db.connection;
    c.execute("create table people (id integer not null primary key)");

    auto tx = c.begin_transaction();
    tx->execute("insert into people values (1)", {}, autoddl());
    CHECK_THROWS_AS(tx->execute("create table people (id integer)", {}, autoddl()), Error);

    CHECK(count_in(*tx, "people") == 1);
    tx->commit();
    CHECK(row_count(c, "people") == 1);
}

TEST_CASE("a DDL statement stopped before it starts commits nothing")
{
    TestDatabase db;
    auto& c = *db.connection;

    auto tx = c.begin_transaction();
    std::atomic<bool> stop{true};
    try
    {
        tx->execute("create table pets (id integer)", {}, autoddl(), &stop);
        FAIL("the statement ran");
    }
    catch (const Error& error)
    {
        CHECK(error.kind() == ErrorKind::Cancelled);
    }

    CHECK(tx->execute("select 1 from rdb$database").rows.size() == 1);
    tx->rollback();
    CHECK_FALSE(table_exists(c, "PETS"));
}

TEST_CASE("a transaction with a lock timeout waits for another's lock, then fails; without one it fails at once")
{
    TestDatabase db;
    auto& c = *db.connection;
    c.execute("create table locked (id integer primary key, v integer)");
    c.execute("insert into locked values (1, 0)");

    auto other = another(db);
    auto holder = other->begin_transaction();
    holder->execute("update locked set v = 1 where id = 1");

    SUBCASE("the default waits for nothing")
    {
        auto tx = c.begin_transaction();
        const auto started = std::chrono::steady_clock::now();
        CHECK_THROWS_AS(tx->execute("update locked set v = 2 where id = 1"), Error);
        CHECK(std::chrono::steady_clock::now() - started < 1s);
    }

    SUBCASE("a lock timeout waits that long, then fails with the lock conflict")
    {
        TransactionOptions options;
        options.lock_timeout_seconds = 1;
        auto tx = c.begin_transaction(options);
        const auto started = std::chrono::steady_clock::now();
        CHECK_THROWS_AS(tx->execute("update locked set v = 2 where id = 1"), Error);
        CHECK(std::chrono::steady_clock::now() - started >= 900ms);
    }

    SUBCASE("a waiting transaction goes on once the lock is released")
    {
        TransactionOptions options;
        options.lock_timeout_seconds = 10;
        auto tx = c.begin_transaction(options);
        auto released = std::async(std::launch::async, [&] {
            std::this_thread::sleep_for(300ms);
            holder->rollback();
        });
        CHECK_NOTHROW(tx->execute("update locked set v = 2 where id = 1"));
        released.get();
    }
}
