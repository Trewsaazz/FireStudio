// Databases made by older Firebird versions, opened through the embedded engines FireStudio ships:
// Engine13 (Firebird 5) for ODS 13.x, and Engine12 (Firebird 3.0) for ODS 12.0, which Engine13 rejects.
// The fixtures come from tests/fixtures (see eng/make-test-databases.ps1 and tests/fixtures/sample.sql).

#include <firestudio/core/connection.h>
#include <firestudio/core/dependencies.h>
#include <firestudio/core/error.h>
#include <firestudio/core/metadata.h>
#include <firestudio/core/query.h>
#include <firestudio/core/schema.h>

#include "test_support.h"

#include <doctest.h>

#include <algorithm>
#include <fstream>
#include <iterator>
#include <memory>
#include <string>
#include <vector>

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

std::vector<char> read_bytes(const std::filesystem::path& path)
{
    std::ifstream in(path, std::ios::binary);
    return {std::istreambuf_iterator<char>(in), std::istreambuf_iterator<char>()};
}

bool has_object(const std::vector<DatabaseObject>& objects, const std::string& name, const std::string& parent = {})
{
    return std::any_of(objects.begin(), objects.end(),
        [&](const DatabaseObject& o) { return o.name == name && (parent.empty() || o.parent == parent); });
}

bool uses(const Dependencies& dependencies, ObjectType type, const std::string& name)
{
    return std::any_of(dependencies.uses.begin(), dependencies.uses.end(),
        [&](const Dependency& d) { return d.type == type && d.name == name; });
}

std::string text(const Value& value)
{
    REQUIRE(std::holds_alternative<std::string>(value));
    return std::get<std::string>(value);
}

std::int64_t count(Connection& connection, const std::string& sql)
{
    const auto result = connection.execute(sql);
    REQUIRE(result.rows.size() == 1);
    return std::get<std::int64_t>(result.rows[0][0]);
}

// Everything FireStudio does with a database, on the sample schema: browsing, the object editors'
// descriptions, dependencies, queries (with ICU collations and non-UTF8 character sets) and transactions.
void check_sample_database(Connection& c)
{
    SUBCASE("the explorer lists every kind of object")
    {
        CHECK(has_object(list_objects(c, ObjectType::Table), "CUSTOMERS"));
        CHECK(has_object(list_objects(c, ObjectType::Table), "ORDERS"));
        CHECK(has_object(list_objects(c, ObjectType::View), "CUSTOMER_TOTALS"));
        CHECK(has_object(list_objects(c, ObjectType::Procedure), "CUSTOMER_TOTAL"));
        CHECK(has_object(list_objects(c, ObjectType::Trigger), "ORDERS_BI", "ORDERS"));
        CHECK(has_object(list_objects(c, ObjectType::Generator), "SEQ_ORDER"));
        CHECK(has_object(list_objects(c, ObjectType::Domain), "D_NAME"));
        CHECK(has_object(list_objects(c, ObjectType::Domain), "D_AMOUNT"));
        CHECK(has_object(list_objects(c, ObjectType::Exception), "E_NO_STOCK"));
        CHECK(has_object(list_objects(c, ObjectType::Index), "IX_CUSTOMERS_NAME", "CUSTOMERS"));
        CHECK(has_object(list_objects(c, ObjectType::Table, true), "RDB$RELATIONS"));
    }

    SUBCASE("tables, their columns and constraints read back as created")
    {
        const auto customers = describe_table(c, "CUSTOMERS");
        CHECK(customers.description == "Who orders");
        REQUIRE(customers.columns.size() == 3);
        CHECK(customers.columns[1].name == "NAME");
        CHECK(customers.columns[1].domain == "D_NAME");
        CHECK(customers.columns[1].collation == "UNICODE_CI_AI");
        CHECK(customers.columns[2].collation == "PXW_CSY");

        const auto orders = describe_table(c, "ORDERS");
        CHECK(orders.primary_key == std::vector<std::string>{"ID"});
        REQUIRE(orders.foreign_keys.size() == 1);
        CHECK(orders.foreign_keys[0].referenced_table == "CUSTOMERS");
        CHECK(orders.foreign_keys[0].columns == std::vector<std::string>{"CUSTOMER_ID"});
        REQUIRE(orders.unique_keys.size() == 1);
        CHECK(orders.unique_keys[0].name == "UQ_ORDERS_CUSTOMER_DAY");
        CHECK(orders.unique_keys[0].columns == std::vector<std::string>{"CUSTOMER_ID", "ORDERED_ON"});
        REQUIRE(orders.checks.size() == 1);
        CHECK(orders.checks[0].name == "CK_ORDERS_AMOUNT");
        CHECK(orders.checks[0].condition == "amount < 100000");
    }

    SUBCASE("the schema outline for SQL completion reads every relation and routine")
    {
        const auto outline = get_schema_outline(c);
        auto customers = std::find_if(outline.relations.begin(), outline.relations.end(),
            [](const OutlineRelation& r) { return r.name == "CUSTOMERS"; });
        REQUIRE(customers != outline.relations.end());
        REQUIRE(customers->columns.size() == 3);
        CHECK(customers->columns[1].name == "NAME");
        auto total = std::find_if(outline.routines.begin(), outline.routines.end(),
            [](const OutlineRoutine& r) { return r.name == "CUSTOMER_TOTAL"; });
        REQUIRE(total != outline.routines.end());
        CHECK(total->inputs.size() == 1);
        CHECK(total->outputs.size() == 1);

        CHECK(customers->primary_key == std::vector<std::string>{"ID"});
        auto key = std::find_if(outline.foreign_keys.begin(), outline.foreign_keys.end(),
            [](const OutlineForeignKey& k) { return k.table == "ORDERS"; });
        REQUIRE(key != outline.foreign_keys.end());
        CHECK(key->referenced_table == "CUSTOMERS");
        CHECK(key->columns == std::vector<std::string>{"CUSTOMER_ID"});
        CHECK(key->referenced_columns == std::vector<std::string>{"ID"});
    }

    SUBCASE("other objects read back as created")
    {
        CHECK(describe_domain(c, "D_AMOUNT").check == "value >= 0");
        CHECK(describe_exception(c, "E_NO_STOCK").message == "Not enough stock");
        CHECK(describe_generator(c, "SEQ_ORDER").current_value == 3);
        CHECK(describe_view(c, "CUSTOMER_TOTALS").source.find("coalesce(sum(o.amount), 0)") != std::string::npos);

        const auto proc = describe_procedure(c, "CUSTOMER_TOTAL");
        REQUIRE(proc.inputs.size() == 1);
        CHECK(proc.inputs[0].name == "CUSTOMER_ID");
        CHECK(proc.inputs[0].data_type == "INTEGER");
        REQUIRE(proc.outputs.size() == 1);
        CHECK(proc.outputs[0].name == "TOTAL");
        CHECK(proc.outputs[0].data_type == "NUMERIC(18,2)");
        CHECK(proc.source.find("suspend;") != std::string::npos);
        CHECK(proc.sql_security.empty());

        const auto trg = describe_trigger(c, "ORDERS_BI");
        CHECK(trg.kind == TriggerKind::Dml);
        CHECK(trg.table == "ORDERS");
        CHECK(trg.timing == TriggerTiming::Before);
        CHECK(trg.on_insert);
        CHECK_FALSE(trg.on_update);
        CHECK_FALSE(trg.on_delete);
        CHECK(trg.active);
        CHECK(trg.position == 0);
        CHECK(trg.source.rfind("begin", 0) == 0);
    }

    SUBCASE("dependencies")
    {
        const auto view = get_dependencies(c, ObjectType::View, "CUSTOMER_TOTALS");
        CHECK(uses(view, ObjectType::Table, "CUSTOMERS"));
        CHECK(uses(view, ObjectType::Table, "ORDERS"));

        const auto orders = get_dependencies(c, ObjectType::Table, "ORDERS");
        CHECK(uses(orders, ObjectType::Table, "CUSTOMERS"));
        CHECK(uses(orders, ObjectType::Domain, "D_AMOUNT"));
    }

    SUBCASE("queries: a unicode collation, a non-UTF8 character set, a text BLOB and a procedure")
    {
        // UNICODE_CI_AI ignores case and accents: this needs the engine's ICU.
        const auto found = c.execute("select name, city from customers where name = 'arvizturo tukorfurogep kft'");
        REQUIRE(found.rows.size() == 1);
        CHECK(text(found.rows[0][0]) == "Árvíztűrő Tükörfúrógép Kft");
        CHECK(text(found.rows[0][1]) == "Plzeň"); // WIN1250, from the character set module

        const auto note = c.execute("select note from orders where customer_id = 2");
        REQUIRE(note.rows.size() == 1);
        CHECK(text(note.rows[0][0]) == "Größe XL");

        const auto total = c.execute("select total from customer_total(1)");
        REQUIRE(total.rows.size() == 1);
        CHECK(std::get<Decimal>(total.rows[0][0]).text == "200.00");
    }

    SUBCASE("transactions: a rollback leaves nothing behind, a commit persists")
    {
        {
            auto tx = c.begin_transaction();
            tx->execute("insert into customers (id, name) values (10, 'Rolled Back')");
            tx->rollback();
        }
        CHECK(count(c, "select count(*) from customers where id = 10") == 0);

        {
            auto tx = c.begin_transaction();
            tx->execute("insert into orders (customer_id, amount, ordered_on) values (3, 5, date '2024-04-01')");
            tx->execute("update customers set city = 'Ústí' where id = 3");
            tx->commit();
        }
        CHECK(count(c, "select count(*) from orders where customer_id = 3") == 1);
        CHECK(text(c.execute("select city from customers where id = 3").rows.at(0).at(0)) == "Ústí");
        CHECK(describe_generator(c, "SEQ_ORDER").current_value == 4); // The trigger ran.
    }
}

} // namespace

TEST_CASE("a Firebird 3.0 database (ODS 12.0) opens with Engine12")
{
    test_support::initialize_core();
    test_support::FixtureCopy file("fb3-ods12.fdb");
    auto connection = Connection::open(embedded(file.path()));

    const auto info = connection->info();
    CHECK(info.ods_major == 12);
    CHECK(info.ods_minor == 0);
    CHECK(info.server_version.find("Firebird 3.0") != std::string::npos);

    check_sample_database(*connection);
}

TEST_CASE("a Firebird 4.0 database (ODS 13.0) opens with Engine13, as before")
{
    test_support::initialize_core();
    test_support::FixtureCopy file("fb4-ods13.fdb");
    auto connection = Connection::open(embedded(file.path()));

    const auto info = connection->info();
    CHECK(info.ods_major == 13);
    CHECK(info.ods_minor == 0);
    CHECK(info.server_version.find("Firebird 5.0") != std::string::npos);

    check_sample_database(*connection);
}

TEST_CASE("new databases are created by Engine13 as ODS 13.1, and reopen with it")
{
    test_support::initialize_core();
    test_support::TempDatabase file;

    {
        auto created = Connection::create(embedded(file.path()), 8192);
        const auto info = created->info();
        CHECK(info.ods_major == 13);
        CHECK(info.ods_minor == 1);
        CHECK(info.server_version.find("Firebird 5.0") != std::string::npos);
    }

    auto reopened = Connection::open(embedded(file.path()));
    CHECK(reopened->info().ods_minor == 1);
    CHECK(reopened->info().server_version.find("Firebird 5.0") != std::string::npos);
}

TEST_CASE("databases of both engines can be open at the same time")
{
    test_support::initialize_core();
    test_support::FixtureCopy old_file("fb3-ods12.fdb");
    test_support::TempDatabase new_file;

    auto old_db = Connection::open(embedded(old_file.path()));
    auto new_db = Connection::create(embedded(new_file.path()));

    CHECK(old_db->info().ods_major == 12);
    CHECK(new_db->info().ods_major == 13);
    CHECK(count(*old_db, "select count(*) from customers") == 3);
    CHECK(count(*new_db, "select count(*) from rdb$database") == 1);
}

TEST_CASE("local connections run with both engines, Engine13 first")
{
    test_support::initialize_core();
    test_support::TempDatabase file;
    auto connection = Connection::create(embedded(file.path()));

    // RDB$CONFIG (Firebird 4+) reports each setting's value and where it came from. For FireStudio's local
    // connections the engine list comes from the attach parameters (<DPB>), which take precedence over
    // firebird.conf, so a Firebird server on this machine is never tried.
    const auto result = connection->execute(
        "select trim(rdb$config_value), trim(rdb$config_source) from rdb$config where rdb$config_name = 'Providers'");
    REQUIRE(result.rows.size() == 1);
    CHECK(text(result.rows[0][0]) == "Engine13,Engine12");
    CHECK(text(result.rows[0][1]) == "<DPB>");
}

TEST_CASE("a file no engine can open still reports Firebird's error")
{
    test_support::initialize_core();
    test_support::TempDatabase file;
    {
        std::ofstream out(file.path(), std::ios::binary);
        out << std::string(16384, 'x');
    }

    try
    {
        auto connection = Connection::open(embedded(file.path()));
        FAIL("Opening a file that is not a database succeeded.");
    }
    catch (const Error& error)
    {
        CHECK(error.kind() == ErrorKind::Connection);
        CHECK_FALSE(std::string(error.what()).empty());
    }
}

TEST_CASE("opening a fixture copy leaves the checked-in file unchanged")
{
    test_support::initialize_core();
    for (const char* name : {"fb3-ods12.fdb", "fb4-ods13.fdb"})
    {
        const auto original = read_bytes(test_support::fixture_path(name));
        {
            test_support::FixtureCopy file(name);
            auto connection = Connection::open(embedded(file.path()));
            connection->execute("update customers set city = 'Changed'");
        }
        CHECK(read_bytes(test_support::fixture_path(name)) == original);
    }
}
