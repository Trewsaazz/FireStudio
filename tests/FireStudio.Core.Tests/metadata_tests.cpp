#include <firestudio/core/connection.h>
#include <firestudio/core/error.h>
#include <firestudio/core/metadata.h>

#include "test_support.h"

#include <doctest.h>

#include <algorithm>
#include <memory>

using namespace firestudio::core;

namespace {

// A database with one of each kind of object.
struct SampleDatabase
{
    test_support::TempDatabase file;
    std::unique_ptr<Connection> connection;

    SampleDatabase()
    {
        test_support::initialize_core();
        ConnectionParameters parameters;
        parameters.database = file.path();
        parameters.user = "SYSDBA";
        connection = Connection::create(parameters);

        for (const char* sql : {
                 "create domain d_money as numeric(12,2)",
                 "create table customers (id integer not null primary key, name varchar(60), balance d_money)",
                 "create global temporary table scratch (id integer) on commit delete rows",
                 "create view big_customers as select * from customers where balance > 1000",
                 "create unique index ix_customers_name on customers (name)",
                 "create sequence seq_customers",
                 "create exception e_overdrawn 'Account overdrawn'",
                 "create role clerk",
                 "create procedure get_answer returns (answer integer) as begin answer = 42; suspend; end",
                 "create function twice (x integer) returns integer as begin return x * 2; end",
                 "create package tools as begin function one returns integer; end",
                 "create package body tools as begin function one returns integer as begin return 1; end end",
                 "create trigger customers_bi for customers before insert as begin end",
                 "create trigger on_connect on connect as begin end",
                 "alter trigger on_connect inactive",
                 "comment on table customers is 'People who buy things'",
             })
        {
            connection->execute(sql);
        }
    }

    std::vector<DatabaseObject> list(ObjectType type, bool include_system = false)
    {
        return list_objects(*connection, type, include_system);
    }
};

std::vector<std::string> names(const std::vector<DatabaseObject>& objects)
{
    std::vector<std::string> result;
    for (const auto& object : objects)
        result.push_back(object.name);
    return result;
}

const DatabaseObject& find(const std::vector<DatabaseObject>& objects, const std::string& name)
{
    auto it = std::find_if(objects.begin(), objects.end(), [&](const DatabaseObject& o) { return o.name == name; });
    REQUIRE_MESSAGE(it != objects.end(), name, " not listed");
    return *it;
}

bool has_flag(const DatabaseObject& object, const std::string& flag)
{
    return std::find(object.flags.begin(), object.flags.end(), flag) != object.flags.end();
}

} // namespace

TEST_CASE("list_objects lists each kind of user object")
{
    SampleDatabase db;

    CHECK(names(db.list(ObjectType::Table)) == std::vector<std::string>{"CUSTOMERS", "SCRATCH"});
    CHECK(names(db.list(ObjectType::View)) == std::vector<std::string>{"BIG_CUSTOMERS"});
    CHECK(names(db.list(ObjectType::Procedure)) == std::vector<std::string>{"GET_ANSWER"});
    CHECK(names(db.list(ObjectType::Function)) == std::vector<std::string>{"TWICE"}); // Not the packaged ONE
    CHECK(names(db.list(ObjectType::Package)) == std::vector<std::string>{"TOOLS"});
    CHECK(names(db.list(ObjectType::Generator)) == std::vector<std::string>{"SEQ_CUSTOMERS"});
    CHECK(names(db.list(ObjectType::Domain)) == std::vector<std::string>{"D_MONEY"}); // No implicit RDB$ domains
    CHECK(names(db.list(ObjectType::Exception)) == std::vector<std::string>{"E_OVERDRAWN"});
    CHECK(names(db.list(ObjectType::Role)) == std::vector<std::string>{"CLERK"});
}

TEST_CASE("objects carry their parent, flags and description")
{
    SampleDatabase db;

    const auto tables = db.list(ObjectType::Table);
    CHECK(find(tables, "CUSTOMERS").description == "People who buy things");
    CHECK(has_flag(find(tables, "SCRATCH"), "global temporary"));
    CHECK(find(tables, "CUSTOMERS").flags.empty());

    const auto triggers = db.list(ObjectType::Trigger);
    CHECK(find(triggers, "CUSTOMERS_BI").parent == "CUSTOMERS");
    CHECK(find(triggers, "ON_CONNECT").parent.empty()); // Database trigger
    CHECK(has_flag(find(triggers, "ON_CONNECT"), "inactive"));

    const auto indices = db.list(ObjectType::Index);
    const auto by_name = find(indices, "IX_CUSTOMERS_NAME");
    CHECK(by_name.parent == "CUSTOMERS");
    CHECK(has_flag(by_name, "unique"));
    CHECK_FALSE(has_flag(by_name, "constraint"));
    // The primary key's index is created by Firebird but belongs to the user's table.
    CHECK(std::any_of(indices.begin(), indices.end(), [](const DatabaseObject& o) {
        return o.parent == "CUSTOMERS" && o.name.rfind("RDB$PRIMARY", 0) == 0 && has_flag(o, "constraint");
    }));
}

TEST_CASE("metadata search finds committed text and preserves its object identity")
{
    const auto verify = [](Connection& db) {
        db.execute(R"(create table "MixÉd Search" ("FindColumn" integer default 7612, computed_label computed by ('computed Needle')))");
        db.execute(R"(comment on table "MixÉd Search" is 'A %_ ''search comment')");
        db.execute(R"(alter table "MixÉd Search" add constraint FIND_CHECK check ("FindColumn" > 4321))");
        db.execute("create procedure find_source (arg_needle integer = 3547) returns (v integer) as begin /* " + std::string(4096, 'z')
            + " end_needle */ v = 1; suspend; end");
        db.execute("create package find_package as begin function f returns integer; end");
        db.execute("create package body find_package as begin function f returns integer as begin /* body_needle */ return 1; end end");
        db.execute("comment on function find_package.f is 'pkg_member_comment'");

        const auto find_one = [&](std::string_view text, ObjectType type, MetadataField field, std::string_view name) {
            const auto result = search_metadata(db, text, 20);
            CHECK_FALSE(result.has_more);
            const auto match = std::find_if(result.matches.begin(), result.matches.end(), [&](const MetadataMatch& item) {
                return item.type == type && item.field == field && item.name == name;
            });
            REQUIRE_MESSAGE(match != result.matches.end(), text, " did not match ", name);
            return *match;
        };

        CHECK(find_one("mixéd", ObjectType::Table, MetadataField::Name, "MixÉd Search").excerpt == "MixÉd Search");
        CHECK(find_one("%_ '", ObjectType::Table, MetadataField::Description, "MixÉd Search").excerpt.find("%_") != std::string::npos);
        CHECK(find_one("findcolumn", ObjectType::Table, MetadataField::Column, "MixÉd Search").member == "FindColumn");
        CHECK(find_one("7612", ObjectType::Table, MetadataField::DefaultValue, "MixÉd Search").member == "FindColumn");
        CHECK(find_one("computed needle", ObjectType::Table, MetadataField::Expression, "MixÉd Search").member == "COMPUTED_LABEL");
        CHECK(find_one("4321", ObjectType::Table, MetadataField::Constraint, "MixÉd Search").member == "FIND_CHECK");
        CHECK(find_one("END_NEEDLE", ObjectType::Procedure, MetadataField::Definition, "FIND_SOURCE").excerpt.find("end_needle") != std::string::npos);
        CHECK(find_one("arg_needle", ObjectType::Procedure, MetadataField::Parameter, "FIND_SOURCE").member == "ARG_NEEDLE");
        CHECK(find_one("3547", ObjectType::Procedure, MetadataField::DefaultValue, "FIND_SOURCE").member == "ARG_NEEDLE");
        CHECK(find_one("body_needle", ObjectType::Package, MetadataField::Definition, "FIND_PACKAGE").name == "FIND_PACKAGE");
        CHECK(find_one("pkg_member_comment", ObjectType::Package, MetadataField::Description, "FIND_PACKAGE").member == "F");
        CHECK(search_metadata(db, "RDB$RELATIONS", 20).matches.empty());
        CHECK(search_metadata(db, "absent_needle", 20).matches.empty());

        const auto all = search_metadata(db, "find", 20);
        const auto first = search_metadata(db, "find", 1);
        REQUIRE(first.matches.size() == 1);
        REQUIRE(all.matches.size() > 1);
        CHECK(first.has_more);
        CHECK(first.matches[0].excerpt == all.matches[0].excerpt);
        std::atomic<bool> stop{true};
        CHECK_THROWS_WITH_AS((void)search_metadata(db, "find", 20, &stop), "operation was cancelled", Error);
    };

    SUBCASE("Firebird 5")
    {
        SampleDatabase db;
        verify(*db.connection);
    }
    SUBCASE("Firebird 3")
    {
        test_support::initialize_core();
        test_support::FixtureCopy file("fb3-ods12.fdb");
        ConnectionParameters parameters;
        parameters.user = "SYSDBA";
        parameters.database = file.path();
        auto db = Connection::open(parameters);
        verify(*db);
    }
}

TEST_CASE("system objects are hidden unless requested")
{
    SampleDatabase db;

    const auto user_tables = db.list(ObjectType::Table);
    CHECK(std::none_of(user_tables.begin(), user_tables.end(), [](const DatabaseObject& o) { return o.is_system; }));

    const auto all_tables = db.list(ObjectType::Table, true);
    const auto relations = find(all_tables, "RDB$RELATIONS");
    CHECK(relations.is_system);
}

TEST_CASE("an empty database lists no user objects")
{
    test_support::initialize_core();
    test_support::TempDatabase file;
    ConnectionParameters parameters;
    parameters.database = file.path();
    parameters.user = "SYSDBA";
    auto connection = Connection::create(parameters);

    for (auto type : {ObjectType::Table, ObjectType::View, ObjectType::Procedure, ObjectType::Function,
             ObjectType::Package, ObjectType::Trigger, ObjectType::Generator, ObjectType::Domain,
             ObjectType::Exception, ObjectType::Role, ObjectType::Index})
    {
        CAPTURE(static_cast<int>(type));
        CHECK(list_objects(*connection, type).empty());
    }
}

TEST_CASE("get_primary_key_columns reports a single-column key in order")
{
    test_support::initialize_core();
    test_support::TempDatabase file;
    ConnectionParameters parameters;
    parameters.database = file.path();
    parameters.user = "SYSDBA";
    auto connection = Connection::create(parameters);
    connection->execute("create table customers (id integer not null primary key, name varchar(40))");

    CHECK(get_primary_key_columns(*connection, "CUSTOMERS") == std::vector<std::string>{"ID"});
}

TEST_CASE("get_primary_key_columns reports a composite key in field position order")
{
    test_support::initialize_core();
    test_support::TempDatabase file;
    ConnectionParameters parameters;
    parameters.database = file.path();
    parameters.user = "SYSDBA";
    auto connection = Connection::create(parameters);
    connection->execute(
        "create table line_items (order_id integer not null, line_no integer not null, qty integer, "
        "primary key (order_id, line_no))");

    CHECK(get_primary_key_columns(*connection, "LINE_ITEMS") == std::vector<std::string>{"ORDER_ID", "LINE_NO"});
}

TEST_CASE("get_primary_key_columns is empty for a table with no primary key")
{
    test_support::initialize_core();
    test_support::TempDatabase file;
    ConnectionParameters parameters;
    parameters.database = file.path();
    parameters.user = "SYSDBA";
    auto connection = Connection::create(parameters);
    connection->execute("create table logs (message varchar(100))");

    CHECK(get_primary_key_columns(*connection, "LOGS").empty());
}

TEST_CASE("get_foreign_key_columns lists each column in a foreign key once")
{
    test_support::initialize_core();
    test_support::TempDatabase file;
    ConnectionParameters parameters;
    parameters.database = file.path();
    parameters.user = "SYSDBA";
    auto connection = Connection::create(parameters);
    connection->execute("create table customers (id integer not null primary key)");
    connection->execute(
        "create table products (code integer not null, version integer not null, primary key (code, version))");
    connection->execute(
        "create table orders (id integer not null primary key, customer_id integer, product_code integer, "
        "product_version integer, notes varchar(40), "
        "constraint fk_customer foreign key (customer_id) references customers (id), "
        "constraint fk_product foreign key (product_code, product_version) references products (code, version))");

    CHECK(get_foreign_key_columns(*connection, "ORDERS")
          == std::vector<std::string>{"CUSTOMER_ID", "PRODUCT_CODE", "PRODUCT_VERSION"});
    CHECK(get_foreign_key_columns(*connection, "CUSTOMERS").empty());
}
