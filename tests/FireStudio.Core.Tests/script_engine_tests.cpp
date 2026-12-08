// What the script runner relies on Firebird doing, measured on both engines FireStudio ships:
// Engine13 (Firebird 5, on a new database) and Engine12 (Firebird 3.0, on a copy of the ODS 12
// fixture). Both behave the same in every case here (measured 2026-12-07, Firebird 5.0.4 and
// 3.0.14); each case runs on both so a future engine that differs is caught.

#include <firestudio/core/connection.h>
#include <firestudio/core/error.h>
#include <firestudio/core/query.h>

#include "test_support.h"

#include <doctest.h>

#include <cstdint>
#include <filesystem>
#include <functional>
#include <memory>
#include <string>

using namespace firestudio::core;

namespace {

ConnectionParameters embedded(const std::string& database)
{
    ConnectionParameters parameters;
    parameters.database = database;
    parameters.user = "SYSDBA";
    return parameters;
}

// Runs `check` on a Firebird 5 database and on a Firebird 3.0 one, as subcases.
void on_each_engine(const std::function<void(Connection&)>& check)
{
    test_support::initialize_core();

    SUBCASE("Engine13 (Firebird 5)")
    {
        test_support::TempDatabase database;
        auto connection = Connection::create(embedded(database.path()));
        check(*connection);
    }

    SUBCASE("Engine12 (Firebird 3.0)")
    {
        test_support::FixtureCopy database("fb3-ods12.fdb");
        auto connection = Connection::open(embedded(database.path()));
        REQUIRE(connection->info().ods_major == 12);
        check(*connection);
    }
}

// As on_each_engine, but also gives the database's path (for opening a second attachment, or
// checking the file).
void on_each_engine_at(const std::function<void(Connection&, const std::string&)>& check)
{
    test_support::initialize_core();

    SUBCASE("Engine13 (Firebird 5)")
    {
        test_support::TempDatabase database;
        auto connection = Connection::create(embedded(database.path()));
        check(*connection, database.path());
    }

    SUBCASE("Engine12 (Firebird 3.0)")
    {
        test_support::FixtureCopy database("fb3-ods12.fdb");
        auto connection = Connection::open(embedded(database.path()));
        REQUIRE(connection->info().ods_major == 12);
        check(*connection, database.path());
    }
}
// What `work` throws; fails the test if it does not.
Error error_from(const std::function<void()>& work)
{
    try
    {
        work();
    }
    catch (const Error& error)
    {
        return error;
    }
    FAIL("it did not fail");
    return Error(ErrorKind::Internal, "");
}

// isc_dsql_relation_err: "Table unknown"; isc_dsql_field_err: "Column unknown".
constexpr std::int64_t table_unknown = 335544580;
constexpr std::int64_t column_unknown = 335544578;
// isc_obj_in_use: what DROP DATABASE meets while another attachment is open.
constexpr std::int64_t object_in_use = 335544453;

} // namespace

TEST_CASE("in one transaction, a table created there cannot be used until it commits")
{
    // Firebird creates the table's format when the DDL commits, so DML on it in the same
    // transaction does not find it. This is why isql commits DDL at once by default (AUTODDL), and
    // why the script runner warns before running such a script as one transaction.
    on_each_engine([](Connection& c) {
        auto tx = c.begin_transaction();
        tx->execute("create table probe_a (id int)");

        const auto insert = error_from([&] { tx->execute("insert into probe_a values (1)"); });
        CHECK(insert.has_code(table_unknown));
        CHECK(insert.sqlcode() == -204);
        CHECK(error_from([&] { tx->execute("select * from probe_a"); }).has_code(table_unknown));

        tx->commit();
        CHECK(c.execute("select * from probe_a").rows.empty());
    });
}

TEST_CASE("in one transaction, a column added there cannot be used until it commits")
{
    on_each_engine([](Connection& c) {
        c.execute("create table probe_f (id int)");
        auto tx = c.begin_transaction();
        tx->execute("alter table probe_f add name varchar(10)");

        const auto insert = error_from([&] { tx->execute("insert into probe_f (id, name) values (1, 'x')"); });
        CHECK(insert.has_code(column_unknown));
        CHECK(insert.sqlcode() == -206);
        tx->commit();
    });
}

TEST_CASE("in one transaction, DDL may build on DDL: indices, keys and routines on new objects")
{
    on_each_engine([](Connection& c) {
        c.execute("create table probe_parent (id int not null primary key)");

        auto tx = c.begin_transaction();
        tx->execute("create table probe_b (id int not null primary key, parent int)");
        tx->execute("create index ix_probe_b on probe_b (parent)");
        tx->execute("alter table probe_b add constraint fk_probe_b foreign key (parent) references probe_parent (id)");
        tx->execute("create procedure probe_p returns (n int) as begin n = 1; end");
        CHECK(tx->execute("execute procedure probe_p").rows.size() == 1);
        tx->commit();

        CHECK(c.execute("select * from probe_b").rows.empty());
    });
}

TEST_CASE("dropping what does not exist fails with a not-found code per kind of object")
{
    // The script runner's "ignore harmless errors" treats a DROP (or ALTER TABLE ... DROP) failing
    // with one of these codes as harmless: the object is already gone. They name the missing object
    // as the last GDS code, after isc_no_meta_update (335544351) and the statement's own failure code.
    on_each_engine([](Connection& c) {
        c.execute("create table probe_t (id int)");

        struct Case
        {
            const char* sql;
            std::int64_t not_found;
        };
        const Case cases[] = {
            {"drop table no_such", 336397206},              // isc_dsql_table_not_found
            {"drop view no_such", 336397207},               // isc_dsql_view_not_found
            {"drop procedure no_such", 336068748},          // isc_dyn_proc_not_found
            {"drop function no_such", 336068649},           // isc_dyn_func_not_found
            {"drop trigger no_such", 336068755},            // isc_dyn_trig_not_found
            {"drop index no_such", 336068656},              // isc_dyn_index_not_found
            {"drop sequence no_such", 335544463},           // isc_gennotdef
            {"drop generator no_such", 335544463},          // isc_gennotdef
            {"drop exception no_such", 336068752},          // isc_dyn_exception_not_found
            {"drop domain no_such", 336068697},             // isc_dyn_domain_not_found
            {"drop package no_such", 336068864},            // isc_dyn_package_not_found
            {"drop role no_such", 336068763},               // isc_dyn_role_not_found
            {"alter table probe_t drop no_such", 336068784},            // isc_dyn_column_does_not_exist
            {"alter table probe_t drop constraint no_such", 336068738}, // "constraint not found" (no name in iberror.h)
        };

        for (const auto& test : cases)
        {
            CAPTURE(test.sql);
            const auto error = error_from([&] { c.execute(test.sql); });
            CHECK(error.codes().front() == 335544351); // isc_no_meta_update: "unsuccessful metadata update"
            CHECK(error.codes().back() == test.not_found);
            CHECK(error.sqlcode() == -607);
        }

        // The same not-found code comes with statements that are not drops: those are real errors.
        CHECK(error_from([&] { c.execute("alter table no_such add x int"); }).codes().back() == 336397206);
    });
}

TEST_CASE("statement types are the same on both engines")
{
    on_each_engine([](Connection& c) {
        c.execute("create table probe_s (id int)");
        c.execute("create sequence probe_seq");

        CHECK(c.execute("select * from probe_s with lock").statement_type == StatementType::Select);
        CHECK(c.execute("select * from probe_s for update").statement_type == StatementType::SelectForUpdate);
        CHECK(c.execute("set generator probe_seq to 5").statement_type == StatementType::SetGenerator);
        CHECK(c.execute("alter sequence probe_seq restart with 1").statement_type == StatementType::Ddl);
        CHECK(c.execute("grant select on probe_s to public").statement_type == StatementType::Ddl);
        CHECK(c.execute("recreate table probe_r (id int)").statement_type == StatementType::Ddl);
        CHECK(c.execute("create or alter procedure probe_q as begin end").statement_type == StatementType::Ddl);
        CHECK(c.execute("execute block as begin end").statement_type == StatementType::ExecuteProcedure);
    });
}

TEST_CASE("a new database can have a default character set other than the connection's")
{
    test_support::initialize_core();
    test_support::TempDatabase database;

    CreateOptions options;
    options.page_size = 8192;
    options.default_charset = "WIN1252";
    auto c = Connection::create(embedded(database.path()), options); // Connects as UTF8.

    CHECK(c->info().page_size == 8192);
    const auto charset = c->execute("select trim(rdb$character_set_name) from rdb$database");
    CHECK(std::get<std::string>(charset.rows[0][0]) == "WIN1252");

    c->execute("create table words (word varchar(20))");
    c->execute("insert into words values (?)", {std::string("Crème brûlée")});
    CHECK(std::get<std::string>(c->execute("select word from words").rows[0][0]) == "Crème brûlée");
}

TEST_CASE("drop removes the database file and detaches")
{
    on_each_engine_at([](Connection& c, const std::string& path) {
        REQUIRE(std::filesystem::exists(path));

        c.drop();

        CHECK_FALSE(c.is_open());
        CHECK_FALSE(std::filesystem::exists(path));
        // Closed now: dropping again, or using it, is a programming error.
        CHECK(error_from([&] { c.drop(); }).kind() == ErrorKind::InvalidArgument);
    });
}

TEST_CASE("drop is refused while another attachment is open, and leaves the connection usable")
{
    on_each_engine_at([](Connection& c, const std::string& path) {
        auto other = Connection::open(embedded(path));

        const auto refused = error_from([&] { c.drop(); });
        // Measured (2026-12-08, identical on both engines): the status is 335544510 then
        // isc_obj_in_use (335544453), "object ... is in use".
        CHECK(refused.kind() == ErrorKind::Database);
        CHECK(refused.has_code(object_in_use));
        CHECK(c.is_open());
        CHECK(std::filesystem::exists(path));
        CHECK(c.execute("select 1 from rdb$database").rows.size() == 1);

        // Once the other attachment is gone, the drop works.
        other->close();
        c.drop();
        CHECK_FALSE(std::filesystem::exists(path));
    });
}

TEST_CASE("drop ends this connection's open transaction first")
{
    on_each_engine_at([](Connection& c, const std::string& path) {
        c.execute("create table drop_probe (id int)");
        auto tx = c.begin_transaction();
        tx->execute("insert into drop_probe values (1)");

        c.drop();

        CHECK_FALSE(c.is_open());
        CHECK_FALSE(std::filesystem::exists(path));
    });
}