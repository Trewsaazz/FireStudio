#include <firestudio/core/connection.h>
#include <firestudio/core/error.h>
#include <firestudio/core/properties.h>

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
    return parameters;
}

Date today(Connection& connection)
{
    const auto result = connection.execute("select current_date from rdb$database");
    return std::get<Date>(result.rows.at(0).at(0));
}

} // namespace

TEST_CASE("get_database_properties: a new database")
{
    test_support::initialize_core();
    test_support::TempDatabase file;
    auto connection = Connection::create(embedded(file.path()), 8192);

    const auto p = get_database_properties(*connection);

    SUBCASE("general")
    {
        CHECK(p.engine_version.rfind("5.0.", 0) == 0);
        CHECK(p.server_version.find("Firebird 5.0") != std::string::npos);
        CHECK(p.ods_major == 13);
        CHECK(p.ods_minor == 1);
        CHECK(p.sql_dialect == 3);
        CHECK(p.character_set == "UTF8");
        CHECK(p.owner == "SYSDBA");
        REQUIRE(p.created.has_value());
        CHECK(p.created->date == today(*connection));
        CHECK(p.description.empty());
        REQUIRE(p.guid.has_value());
        CHECK(p.guid->size() == 38); // {xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx}
        CHECK(p.sql_security_definer == false);
    }

    SUBCASE("storage")
    {
        CHECK(p.page_size == 8192);
        CHECK(p.pages > 0);
        CHECK(p.size == p.pages * 8192);
        CHECK(p.page_buffers > 0);
        CHECK(p.reserve_space);
        CHECK(p.forced_writes);
        CHECK_FALSE(p.read_only);
        CHECK(p.secondary_files.empty());
        // The engine reports the path in its own spelling (case, short names): compare the file name.
        const auto name = std::filesystem::path(file.path()).stem().string();
        CHECK(test_support::contains_ignoring_case(p.file, name));
    }

    SUBCASE("state and transactions")
    {
        CHECK(p.shutdown_mode == ShutdownMode::Online);
        CHECK(p.backup_state == BackupState::Normal);
        CHECK(p.replica_mode == ReplicaMode::None);
        CHECK(p.linger == 0);
        CHECK(p.sweep_interval == 20000);
        CHECK(p.next_transaction > 0);
        CHECK(p.oldest_interesting <= p.oldest_snapshot);
        CHECK(p.oldest_active <= p.next_transaction);
    }
}

TEST_CASE("get_database_properties: what DDL changes reads back")
{
    test_support::initialize_core();
    test_support::TempDatabase file;
    test_support::TempDatabase secondary;
    auto connection = Connection::create(embedded(file.path()), 8192);

    connection->execute("comment on database is 'Stock of the warehouse'");
    connection->execute("alter database set linger to 30");
    connection->execute("alter database add file '" + secondary.path() + "' starting at page 10000");

    const auto p = get_database_properties(*connection);

    CHECK(p.description == "Stock of the warehouse");
    CHECK(p.linger == 30);
    REQUIRE(p.secondary_files.size() == 1);
    CHECK(test_support::contains_ignoring_case(p.secondary_files[0].name,
        std::filesystem::path(secondary.path()).stem().string()));
    CHECK(p.secondary_files[0].start_page == 10000);
}

TEST_CASE("get_database_properties: a Firebird 3.0 database (ODS 12.0) through Engine12")
{
    test_support::initialize_core();
    test_support::FixtureCopy file("fb3-ods12.fdb");
    auto connection = Connection::open(embedded(file.path()));

    const auto p = get_database_properties(*connection);

    CHECK(p.engine_version.rfind("3.0.", 0) == 0);
    CHECK(p.ods_major == 12);
    CHECK(p.ods_minor == 0);
    CHECK(p.character_set == "UTF8");
    CHECK(p.owner == "SYSDBA");
    CHECK(p.page_size == 8192);
    CHECK(p.size == p.pages * 8192);
    CHECK(p.created.has_value());
    CHECK(p.shutdown_mode == ShutdownMode::Online);
    // Firebird 4 and newer only.
    CHECK_FALSE(p.guid.has_value());
    CHECK_FALSE(p.sql_security_definer.has_value());
    CHECK_FALSE(p.replica_mode.has_value());
}

TEST_CASE("get_database_properties: a Firebird 4.0 database (ODS 13.0) through Engine13")
{
    test_support::initialize_core();
    test_support::FixtureCopy file("fb4-ods13.fdb");
    auto connection = Connection::open(embedded(file.path()));

    const auto p = get_database_properties(*connection);

    CHECK(p.engine_version.rfind("5.0.", 0) == 0);
    CHECK(p.ods_major == 13);
    CHECK(p.ods_minor == 0);
    CHECK(p.character_set == "UTF8");
    CHECK(p.guid.has_value());
    CHECK(p.replica_mode == ReplicaMode::None);
}

TEST_CASE("get_database_properties: a closed connection")
{
    test_support::initialize_core();
    test_support::TempDatabase file;
    auto connection = Connection::create(embedded(file.path()));
    connection->close();

    CHECK_THROWS_AS(static_cast<void>(get_database_properties(*connection)), Error);
}
