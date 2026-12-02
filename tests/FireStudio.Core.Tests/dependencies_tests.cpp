#include <firestudio/core/connection.h>
#include <firestudio/core/dependencies.h>

#include "test_support.h"

#include <doctest.h>

#include <algorithm>
#include <memory>
#include <string>
#include <vector>

using namespace firestudio::core;

namespace {

// One database with an object of every kind that can depend on another, shared by the tests.
struct Database
{
    test_support::TempDatabase file;
    std::unique_ptr<Connection> connection;

    Database()
    {
        test_support::initialize_core();
        ConnectionParameters parameters;
        parameters.database = file.path();
        parameters.user = "SYSDBA";
        connection = Connection::create(parameters);
        for (const char* sql : {
                 "create domain d_money as numeric(12,2) check (value >= 0)",
                 "create sequence seq_orders",
                 "create exception ex_bad 'bad'",
                 "create table country (code char(3) not null primary key, name varchar(30))",
                 "create table orders (id integer not null primary key,"
                 " country char(3) constraint fk_orders_country references country,"
                 " amount d_money, doubled computed by (amount * 2),"
                 " qty integer constraint qty_positive check (qty > 0))",
                 "create index ix_orders_expr on orders computed by (upper(country))",
                 "create view v_orders as select id, country, amount from orders",
                 "create view v_big as select id from v_orders where amount > 100",
                 "create trigger orders_bi for orders before insert as"
                 " begin if (new.id is null) then new.id = next value for seq_orders; end",
                 "create trigger country_ai for country after insert as begin end",
                 "create procedure p_total returns (t numeric(18,2)) as declare x d_money;"
                 " begin select sum(amount) from orders into t; if (t < 0) then exception ex_bad; suspend; end",
                 "create package pk_util as begin function f_count returns integer; end",
                 "create package body pk_util as begin"
                 " function f_count returns integer as begin return (select count(*) from v_orders); end end",
                 "create procedure p_uses_pkg returns (n integer) as begin n = pk_util.f_count(); suspend; end",
                 "create table audit (x integer, constraint chk_country check (exists (select 1 from country)),"
                 " country_count computed by ((select count(*) from country)))",
             })
        {
            connection->execute(sql);
        }
    }
};

const Dependency* find(const std::vector<Dependency>& list, ObjectType type, const std::string& name)
{
    auto it = std::find_if(list.begin(), list.end(), [&](const Dependency& d) { return d.type == type && d.name == name; });
    return it == list.end() ? nullptr : &*it;
}

const Dependency& require(const std::vector<Dependency>& list, ObjectType type, const std::string& name, DependencyKind kind)
{
    auto it = std::find_if(list.begin(), list.end(),
        [&](const Dependency& d) { return d.type == type && d.name == name && d.kind == kind; });
    REQUIRE_MESSAGE(it != list.end(), name, " not listed with that kind");
    return *it;
}

std::vector<std::string> names(const std::vector<Dependency>& list)
{
    std::vector<std::string> result;
    for (const auto& d : list)
        result.push_back(d.name);
    return result;
}

using Parts = std::vector<std::string>;

} // namespace

TEST_CASE("get_dependencies: a table")
{
    Database db;
    const auto orders = get_dependencies(*db.connection, ObjectType::Table, "ORDERS");

    SUBCASE("uses the tables its foreign keys reference and the domains of its columns")
    {
        // Its own CHECK constraint and computed column refer to it, but are part of it.
        CHECK(names(orders.uses) == std::vector<std::string>{"COUNTRY", "D_MONEY"});

        const auto& country = require(orders.uses, ObjectType::Table, "COUNTRY", DependencyKind::ForeignKey);
        CHECK(country.via == "FK_ORDERS_COUNTRY");
        CHECK(country.parts == Parts{"CODE"});

        const auto& money = require(orders.uses, ObjectType::Domain, "D_MONEY", DependencyKind::Column);
        CHECK(money.via == "AMOUNT");
    }

    SUBCASE("is used by views, routines, its triggers and its indices, with the columns they use")
    {
        CHECK(require(orders.used_by, ObjectType::View, "V_ORDERS", DependencyKind::Reference).parts
              == Parts{"AMOUNT", "COUNTRY", "ID"});
        CHECK(require(orders.used_by, ObjectType::Procedure, "P_TOTAL", DependencyKind::Reference).parts == Parts{"AMOUNT"});

        // The trigger's body uses ID too: one entry, as a trigger on the table.
        const auto& trigger = require(orders.used_by, ObjectType::Trigger, "ORDERS_BI", DependencyKind::Trigger);
        CHECK(trigger.parent == "ORDERS");
        CHECK(trigger.parts == Parts{"ID"});

        const auto& expression = require(orders.used_by, ObjectType::Index, "IX_ORDERS_EXPR", DependencyKind::Index);
        CHECK(expression.parent == "ORDERS");
        CHECK(expression.parts == Parts{"COUNTRY"});

        // The primary and foreign keys' own indices.
        const auto indices = std::count_if(orders.used_by.begin(), orders.used_by.end(),
            [](const Dependency& d) { return d.kind == DependencyKind::Index; });
        CHECK(indices == 3);

        CHECK(find(orders.used_by, ObjectType::Table, "ORDERS") == nullptr);
        CHECK(find(orders.used_by, ObjectType::View, "V_BIG") == nullptr); // Only through V_ORDERS.
    }

    SUBCASE("lists objects by type, then name")
    {
        for (std::size_t i = 1; i < orders.used_by.size(); ++i)
        {
            const auto& a = orders.used_by[i - 1];
            const auto& b = orders.used_by[i];
            CHECK((a.type < b.type || (a.type == b.type && a.name <= b.name)));
        }
    }
}

TEST_CASE("get_dependencies: a table referenced by foreign keys, CHECK constraints and computed columns")
{
    Database db;
    const auto country = get_dependencies(*db.connection, ObjectType::Table, "COUNTRY");

    const auto& orders = require(country.used_by, ObjectType::Table, "ORDERS", DependencyKind::ForeignKey);
    CHECK(orders.via == "FK_ORDERS_COUNTRY");
    CHECK(orders.parts == Parts{"CODE"}); // This table's columns it references.

    // A CHECK constraint is enforced by two triggers; it is listed once, as the constraint.
    CHECK(require(country.used_by, ObjectType::Table, "AUDIT", DependencyKind::CheckConstraint).via == "CHK_COUNTRY");
    CHECK(require(country.used_by, ObjectType::Table, "AUDIT", DependencyKind::ComputedColumn).via == "COUNTRY_COUNT");

    // A trigger whose body uses none of the table's columns is still the table's.
    CHECK(require(country.used_by, ObjectType::Trigger, "COUNTRY_AI", DependencyKind::Trigger).parts.empty());

    const auto audit = get_dependencies(*db.connection, ObjectType::Table, "AUDIT");
    CHECK(require(audit.uses, ObjectType::Table, "COUNTRY", DependencyKind::CheckConstraint).via == "CHK_COUNTRY");
    CHECK(require(audit.uses, ObjectType::Table, "COUNTRY", DependencyKind::ComputedColumn).via == "COUNTRY_COUNT");
}

TEST_CASE("get_dependencies: views")
{
    Database db;

    const auto big = get_dependencies(*db.connection, ObjectType::View, "V_BIG");
    CHECK(require(big.uses, ObjectType::View, "V_ORDERS", DependencyKind::Reference).parts == Parts{"AMOUNT", "ID"});
    CHECK(big.used_by.empty());

    const auto orders = get_dependencies(*db.connection, ObjectType::View, "V_ORDERS");
    CHECK(require(orders.uses, ObjectType::Table, "ORDERS", DependencyKind::Reference).parts == Parts{"AMOUNT", "COUNTRY", "ID"});
    CHECK(find(orders.used_by, ObjectType::View, "V_BIG") != nullptr);
    CHECK(find(orders.used_by, ObjectType::Package, "PK_UTIL") != nullptr); // Its body's function reads it.
}

TEST_CASE("get_dependencies: routines, packages and what they use")
{
    Database db;

    const auto total = get_dependencies(*db.connection, ObjectType::Procedure, "P_TOTAL");
    CHECK(names(total.uses) == std::vector<std::string>{"ORDERS", "D_MONEY", "EX_BAD"});
    CHECK(require(total.uses, ObjectType::Domain, "D_MONEY", DependencyKind::Reference).parts.empty()); // A variable.

    // A call to a packaged function is a use of its package, naming the function.
    const auto caller = get_dependencies(*db.connection, ObjectType::Procedure, "P_USES_PKG");
    CHECK(require(caller.uses, ObjectType::Package, "PK_UTIL", DependencyKind::Reference).parts == Parts{"F_COUNT"});

    const auto package = get_dependencies(*db.connection, ObjectType::Package, "PK_UTIL");
    CHECK(require(package.uses, ObjectType::View, "V_ORDERS", DependencyKind::Reference).parts.empty());
    CHECK(require(package.used_by, ObjectType::Procedure, "P_USES_PKG", DependencyKind::Reference).parts == Parts{"F_COUNT"});
    CHECK(find(package.uses, ObjectType::Package, "PK_UTIL") == nullptr); // Its body and header are one.
}

TEST_CASE("get_dependencies: triggers, indices, domains, sequences and exceptions")
{
    Database db;

    const auto trigger = get_dependencies(*db.connection, ObjectType::Trigger, "ORDERS_BI");
    const auto& table = require(trigger.uses, ObjectType::Table, "ORDERS", DependencyKind::Trigger);
    CHECK(table.parts == Parts{"ID"});
    CHECK(find(trigger.uses, ObjectType::Generator, "SEQ_ORDERS") != nullptr);

    const auto index = get_dependencies(*db.connection, ObjectType::Index, "IX_ORDERS_EXPR");
    CHECK(require(index.uses, ObjectType::Table, "ORDERS", DependencyKind::Index).parts == Parts{"COUNTRY"});

    const auto money = get_dependencies(*db.connection, ObjectType::Domain, "D_MONEY");
    CHECK(require(money.used_by, ObjectType::Table, "ORDERS", DependencyKind::Column).via == "AMOUNT");
    CHECK(find(money.used_by, ObjectType::Procedure, "P_TOTAL") != nullptr);
    CHECK(find(money.used_by, ObjectType::View, "V_ORDERS") == nullptr); // A view's column only inherits the domain.

    const auto sequence = get_dependencies(*db.connection, ObjectType::Generator, "SEQ_ORDERS");
    CHECK(require(sequence.used_by, ObjectType::Trigger, "ORDERS_BI", DependencyKind::Reference).parent == "ORDERS");
    CHECK(sequence.uses.empty());

    const auto exception = get_dependencies(*db.connection, ObjectType::Exception, "EX_BAD");
    CHECK(names(exception.used_by) == std::vector<std::string>{"P_TOTAL"});
}

TEST_CASE("get_dependencies: an object nothing uses, or that does not exist, has none")
{
    Database db;

    const auto unused = get_dependencies(*db.connection, ObjectType::Procedure, "P_USES_PKG");
    CHECK(unused.used_by.empty());

    const auto missing = get_dependencies(*db.connection, ObjectType::Table, "NOPE");
    CHECK(missing.uses.empty());
    CHECK(missing.used_by.empty());
}
