// Phase 0 of the stored procedure/trigger debugger (docs/plans/procedure-trigger-debugger.md, section 11):
// what the design relies on from Firebird, measured on both engines FireStudio ships, Engine13
// (Firebird 5, on a new database) and Engine12 (Firebird 3.0, on a copy of the ODS 12 fixture).
//
// The design runs the routine as an instrumented, selectable EXECUTE BLOCK that hands a trace row to the
// client before every statement, and pauses by not fetching the next row. These tests prove each
// assumption that design rests on (S1 to S14 in the plan). Each prints what it measured ("SPIKE S4 [FB3]
// ...") so the results can be copied into the plan, and asserts it so a future engine that differs is caught.

#include <firestudio/core/connection.h>
#include <firestudio/core/error.h>
#include <firestudio/core/query.h>

#include "test_support.h"

#include <doctest.h>

#include <algorithm>
#include <chrono>
#include <cstdint>
#include <functional>
#include <iomanip>
#include <iostream>
#include <memory>
#include <optional>
#include <sstream>
#include <string>
#include <thread>
#include <type_traits>
#include <variant>
#include <vector>

using namespace firestudio::core;
using namespace std::chrono_literals;

namespace {

thread_local std::string engine_tag;

ConnectionParameters embedded(const std::string& database)
{
    ConnectionParameters parameters;
    parameters.database = database;
    parameters.user = "SYSDBA";
    return parameters;
}

// Runs `check` on a Firebird 5 database and on a Firebird 3.0 one, as subcases, with the database's path.
void on_each_engine_at(const std::function<void(Connection&, const std::string&)>& check)
{
    test_support::initialize_core();

    SUBCASE("Engine13 (Firebird 5)")
    {
        engine_tag = "FB5";
        test_support::TempDatabase database;
        auto connection = Connection::create(embedded(database.path()));
        check(*connection, database.path());
    }

    SUBCASE("Engine12 (Firebird 3.0)")
    {
        engine_tag = "FB3";
        test_support::FixtureCopy database("fb3-ods12.fdb");
        auto connection = Connection::open(embedded(database.path()));
        REQUIRE(connection->info().ods_major == 12);
        check(*connection, database.path());
    }
}

void on_each_engine(const std::function<void(Connection&)>& check)
{
    on_each_engine_at([&](Connection& c, const std::string&) { check(c); });
}

bool is_fb3(Connection& c)
{
    return c.info().ods_major == 12;
}

// What the spike measured, in a form that is easy to copy into the plan.
void note(const char* item, const std::string& what)
{
    std::cout << "SPIKE " << item << " [" << engine_tag << "] " << what << std::endl;
}

std::string show(const Value& value)
{
    return std::visit(
        [](const auto& x) -> std::string {
            using T = std::decay_t<decltype(x)>;
            if constexpr (std::is_same_v<T, std::monostate>)
                return "NULL";
            else if constexpr (std::is_same_v<T, bool>)
                return x ? "true" : "false";
            else if constexpr (std::is_same_v<T, std::int64_t>)
                return std::to_string(x);
            else if constexpr (std::is_same_v<T, double>)
            {
                std::ostringstream out;
                out << std::setprecision(17) << x;
                return out.str();
            }
            else if constexpr (std::is_same_v<T, Decimal>)
                return x.text;
            else if constexpr (std::is_same_v<T, std::string>)
                return x;
            else if constexpr (std::is_same_v<T, Bytes>)
            {
                std::ostringstream out;
                out << "0x" << std::hex << std::setfill('0');
                for (const auto byte : x)
                    out << std::setw(2) << static_cast<int>(byte);
                return out.str();
            }
            else
                return "<date or time>";
        },
        value);
}

std::string first_cell(const QueryResult& result)
{
    return result.rows.empty() ? "<no row>" : show(result.rows.at(0).at(0));
}

// "ok" with what it returned, or the error with its codes: measuring never fails the test by itself.
std::string attempt(const std::function<std::string()>& work)
{
    try
    {
        return "ok: " + work();
    }
    catch (const Error& error)
    {
        std::ostringstream out;
        out << "error: " << error.what() << " [codes";
        for (const auto code : error.codes())
            out << ' ' << code;
        out << "; sqlcode " << error.sqlcode() << "]";
        return out.str();
    }
}

bool failed(const std::string& outcome)
{
    return outcome.rfind("error", 0) == 0;
}

// A selectable EXECUTE BLOCK run the way the debugger runs it: in a transaction that is never
// committed, read exactly one row at a time (QueryOptions::exact_reads), with control statements
// between the reads in the same transaction.
class Paused
{
public:
    Paused(Connection& connection, const std::string& block, TransactionOptions options = {})
        : transaction_(connection.begin_transaction(options))
    {
        QueryOptions open;
        open.exact_reads = true;
        open.max_rows = 0;
        cursor_ = transaction_->open_query(block, {}, open);
    }

    // The next trace row, or nothing once the block has ended.
    std::optional<std::vector<Value>> next()
    {
        auto rows = cursor_->fetch(1);
        if (rows.empty())
            return std::nullopt;
        return std::move(rows.front());
    }

    // The first cell of a control query run in the paused block's own transaction.
    std::string control(const std::string& sql) { return first_cell(transaction_->execute(sql)); }

    Transaction& transaction() { return *transaction_; }

    // The first column of every remaining row, as text.
    std::vector<std::string> rest()
    {
        std::vector<std::string> values;
        while (auto row = next())
            values.push_back(show(row->front()));
        return values;
    }

private:
    std::unique_ptr<Transaction> transaction_; // Declared first, so the cursor is released before it.
    std::unique_ptr<QueryCursor> cursor_;
};

std::string context(Paused& paused, const char* name)
{
    return paused.control(std::string("select rdb$get_context('USER_TRANSACTION', '") + name + "') from rdb$database");
}

// The first column of every row of a selectable statement, in a transaction of its own.
std::vector<std::string> column(Connection& c, const std::string& sql)
{
    std::vector<std::string> values;
    for (const auto& row : c.execute(sql).rows)
        values.push_back(show(row.front()));
    return values;
}

using Strings = std::vector<std::string>;

} // namespace

TEST_CASE("S1: a control statement runs in the paused block's transaction and both see each other's work")
{
    on_each_engine([](Connection& c) {
        c.execute("create table s1 (i integer)");

        Paused paused(c,
            "execute block returns (k varchar(20)) as declare i integer = 1; begin "
            "while (i <= 2) do begin insert into s1 values (:i); "
            "k = coalesce(rdb$get_context('USER_TRANSACTION', 'X'), 'none'); suspend; i = i + 1; end end");

        auto first = paused.next();
        REQUIRE(first);
        CHECK(show(first->front()) == "none");

        // The control SELECT sees the row the block inserted before it paused...
        CHECK(paused.control("select count(*) from s1") == "1");
        // ...and the block sees a context variable the control statement set while it was paused.
        CHECK(paused.control("select rdb$set_context('USER_TRANSACTION', 'X', 'hello') from rdb$database") == "0"); // It returns the old value.

        auto second = paused.next();
        REQUIRE(second);
        CHECK(show(second->front()) == "hello");
        CHECK(paused.control("select count(*) from s1") == "2");
        CHECK_FALSE(paused.next());

        // Nothing was committed: the transaction is dropped, and the table is empty.
        paused.transaction().rollback();
        CHECK(column(c, "select count(*) from s1") == Strings{"0"});
        note("S1", "control query and control statement ran in the paused block's transaction, both ways");
    });
}

TEST_CASE("S2: with exact reads the engine runs exactly as far as the rows handed out; without, one row further")
{
    on_each_engine([](Connection& c) {
        const std::string block =
            "execute block returns (k integer) as declare i integer = 1; declare d integer; begin "
            "while (i <= 5) do begin d = rdb$set_context('USER_TRANSACTION', 'C', i); k = i; suspend; "
            "i = i + 1; end end";

        {
            Paused paused(c, block);
            for (int k = 1; k <= 5; ++k)
            {
                auto row = paused.next();
                REQUIRE(row);
                CHECK(show(row->front()) == std::to_string(k));
                CHECK(context(paused, "C") == std::to_string(k)); // No run-ahead: paused right at the SUSPEND.
            }
            CHECK_FALSE(paused.next());
            note("S2", "embedded: after row k the block stood exactly at its k-th SUSPEND (counter == k) for k = 1..5");
        }

        {
            // Without exact_reads, a batch of one row also reads the next row: the block runs one SUSPEND ahead.
            auto transaction = c.begin_transaction();
            QueryOptions options;
            options.max_rows = 1;
            auto cursor = transaction->open_query(block, {}, options);
            CHECK(first_cell(transaction->execute("select rdb$get_context('USER_TRANSACTION', 'C') from rdb$database"))
                == "2");
            note("S2", "default reads: after the first row the block had already run to its 2nd SUSPEND (read-ahead)");
        }
    });
}

TEST_CASE("S3: ROW_COUNT after injected SUSPEND, assignments and context calls")
{
    on_each_engine([](Connection& c) {
        c.execute("create table s3 (id integer, v integer)");
        c.execute("insert into s3 values (1, 0)");
        c.execute("insert into s3 values (2, 0)");
        c.execute("insert into s3 values (3, 0)");

        Paused paused(c,
            "execute block returns (r integer, tag varchar(20)) as declare d integer; declare t varchar(64); begin "
            "update s3 set v = v + 1; "
            "r = row_count; tag = 'direct'; suspend; "
            "r = row_count; tag = 'after suspend'; suspend; "
            "t = cast(r as varchar(64)); r = row_count; tag = 'after cast'; suspend; "
            "d = rdb$set_context('USER_TRANSACTION', 'Z', 1); r = row_count; tag = 'after context'; suspend; "
            "end");

        std::string seen;
        while (auto row = paused.next())
            seen += show(row->at(1)) + "=" + show(row->at(0)) + " ";
        note("S3", "ROW_COUNT after an UPDATE of 3 rows: " + seen);
        CHECK(seen == "direct=3 after suspend=3 after cast=3 after context=3 ");
    });
}

TEST_CASE("S4a: SUSPEND works inside a WHEN handler")
{
    on_each_engine([](Connection& c) {
        Paused paused(c,
            "execute block returns (k integer) as declare z integer = 0; begin "
            "begin k = 1 / z; when any do begin k = 99; suspend; end end "
            "k = 100; suspend; end");
        CHECK(paused.rest() == Strings{"99", "100"});
    });
}

TEST_CASE("S4b: SUSPEND works inside FOR SELECT and FOR EXECUTE STATEMENT bodies, in lockstep")
{
    on_each_engine([](Connection& c) {
        c.execute("create table s4 (id integer)");
        c.execute("insert into s4 values (1)");
        c.execute("insert into s4 values (2)");
        c.execute("insert into s4 values (3)");

        for (const char* source : {"for select id from s4 order by id into :k do",
                 "for execute statement 'select id from s4 order by id' into :k do"})
        {
            Paused paused(c,
                std::string("execute block returns (k integer) as declare d integer; declare n integer = 0; begin ")
                    + source + " begin n = n + 1; d = rdb$set_context('USER_TRANSACTION', 'N', n); suspend; end end");
            for (int row = 1; row <= 3; ++row)
            {
                auto next = paused.next();
                REQUIRE(next);
                CHECK(show(next->front()) == std::to_string(row));
                CHECK(context(paused, "N") == std::to_string(row));
            }
            CHECK_FALSE(paused.next());
        }
    });
}

TEST_CASE("S4c: SUSPEND inside IN AUTONOMOUS TRANSACTION")
{
    on_each_engine([](Connection& c) {
        const auto outcome = attempt([&] {
            Paused paused(c,
                "execute block returns (k integer) as begin in autonomous transaction do begin k = 1; suspend; end "
                "k = 2; suspend; end");
            const auto rows = paused.rest();
            return rows.empty() ? std::string("no rows") : rows.front() + "," + (rows.size() > 1 ? rows[1] : "-");
        });
        note("S4c", outcome);
    });
}

TEST_CASE("S4d: a selectable sub-procedure relayed through FOR SELECT stays in lockstep with the client")
{
    on_each_engine([](Connection& c) {
        // The sub-procedure counts each of its own SUSPENDs; the caller relays every row.
        Paused paused(c,
            "execute block returns (k integer) as "
            "declare procedure sp (a integer) returns (o integer) as declare d integer; begin "
            "o = a; d = rdb$set_context('USER_TRANSACTION', 'S', 1); suspend; "
            "o = a + 1; d = rdb$set_context('USER_TRANSACTION', 'S', 2); suspend; "
            "o = a + 2; d = rdb$set_context('USER_TRANSACTION', 'S', 3); suspend; end "
            "begin for select o from sp(10) into :k do suspend; end");

        for (int row = 1; row <= 3; ++row)
        {
            auto next = paused.next();
            REQUIRE(next);
            CHECK(show(next->front()) == std::to_string(9 + row));
            CHECK(context(paused, "S") == std::to_string(row));
        }
        CHECK_FALSE(paused.next());
        note("S4d", "the relayed sub-procedure stood exactly at its k-th SUSPEND after the client's k-th row");
    });
}

TEST_CASE("S4e: sub-functions in expressions and in SELECT inside the block")
{
    on_each_engine([](Connection& c) {
        Paused paused(c,
            "execute block returns (k integer) as "
            "declare function f (a integer) returns integer as begin return a * 2; end "
            "begin k = f(3); suspend; select f(5) from rdb$database into :k; suspend; end");
        CHECK(paused.rest() == Strings{"6", "10"});
    });
}

TEST_CASE("S5: sub-routines calling sub-routines, and recursion depth")
{
    on_each_engine([](Connection& c) {
        const auto nested = attempt([&] {
            Paused paused(c,
                "execute block returns (k integer) as "
                "declare procedure a returns (o integer) as begin o = 1; suspend; end "
                "declare procedure b returns (o integer) as begin for select o from a into :o do suspend; end "
                "begin for select o from b into :k do suspend; end");
            return paused.rest().at(0);
        });
        note("S5", "sub-procedure calling another sub-procedure: " + nested);
        CHECK(failed(nested) == is_fb3(c)); // Firebird 3.0 refuses it, Firebird 5 allows it.

        const auto depth = [&](int levels) {
            return attempt([&] {
                Paused paused(c,
                    "execute block returns (k integer) as "
                    "declare procedure rec (n integer) returns (o integer) as begin "
                    "if (n > 0) then begin for select o from rec(:n - 1) into :o do suspend; end "
                    "else begin o = 0; suspend; end end "
                    "begin for select o from rec(" + std::to_string(levels) + ") into :k do suspend; end");
                return paused.rest().at(0);
            });
        };
        const auto shallow = depth(50);
        note("S5", "recursive selectable sub-procedure, depth 50: " + shallow);
        CHECK(failed(shallow) == is_fb3(c));
        if (!is_fb3(c))
            note("S5", "recursive selectable sub-procedure, depth 500: " + depth(500));
    });
}

TEST_CASE("S6: error text, position and stack trace; rows delivered before an error")
{
    on_each_engine([](Connection& c) {
        Paused paused(c,
            "execute block returns (k integer) as declare z integer = 0; begin "
            "k = 1; suspend; k = 2; suspend; k = 1 / z; suspend; end");
        auto one = paused.next();
        auto two = paused.next();
        REQUIRE((one && two));
        CHECK(show(one->front()) == "1");
        CHECK(show(two->front()) == "2");

        const auto outcome = attempt([&] { return show(paused.next()->front()); });
        note("S6", "error in the main block after two rows: " + outcome);
        CHECK(failed(outcome));
        // The transaction outlives the failed read: control statements still run in it.
        CHECK(paused.control("select 1 from rdb$database") == "1");

        const auto in_sub = attempt([&] {
            Paused sub(c,
                "execute block returns (k integer) as "
                "declare procedure sp returns (o integer) as declare z integer = 0; begin o = 1 / z; suspend; end "
                "begin for select o from sp into :k do suspend; end");
            return sub.rest().at(0);
        });
        note("S6", "error inside a sub-procedure: " + in_sub);
        CHECK(failed(in_sub));
    });
}

TEST_CASE("S7: how large an instrumented block Firebird still prepares")
{
    on_each_engine([](Connection& c) {
        std::size_t largest_ok = 0;
        std::string first_failure;
        for (const std::size_t statements : {100u, 500u, 1000u, 2000u, 5000u, 10000u, 20000u})
        {
            std::string block = "execute block returns (k smallint, s integer) as declare v integer; begin ";
            for (std::size_t i = 0; i < statements; ++i)
                block += "k = 2; s = " + std::to_string(i) + "; suspend; v = " + std::to_string(i) + "; ";
            block += "end";

            const auto started = std::chrono::steady_clock::now();
            const auto problem = c.check(block);
            const auto millis = std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::steady_clock::now() - started);
            if (!problem)
            {
                largest_ok = statements;
                note("S7", std::to_string(statements) + " traced statements (" + std::to_string(block.size() / 1024)
                    + " KB of SQL) prepared in " + std::to_string(millis.count()) + " ms");
            }
            else
            {
                first_failure = std::to_string(statements) + " traced statements failed: " + problem->message;
                break;
            }
        }
        note("S7", first_failure.empty() ? "no failure up to 20000 traced statements" : first_failure);
        CHECK(largest_ok >= 1000);
    });
}

namespace {

// `expression` assigned to a variable of `type`, captured the way the instrumented block captures it.
std::string captured(Connection& c, const std::string& type, const std::string& expression)
{
    return attempt([&] {
        const auto result = c.execute("execute block returns (t varchar(4000) character set utf8) as declare variable v "
            + type + (expression.empty() ? "" : " = " + expression) + "; begin t = cast(v as varchar(64)); suspend; end");
        return first_cell(result);
    });
}

} // namespace

TEST_CASE("S8a: every value type is captured as exact text, and NULL stays NULL")
{
    on_each_engine([](Connection& c) {
        struct Case
        {
            const char* type;
            const char* value;
            const char* text; // What cast(v as varchar(64)) gives.
        };
        std::vector<Case> cases = {
            {"smallint", "-32768", "-32768"},
            {"integer", "2147483647", "2147483647"},
            {"bigint", "9223372036854775807", "9223372036854775807"},
            {"numeric(18,2)", "12345.67", "12345.67"},
            {"decimal(9,3)", "-0.5", "-0.500"},
            {"numeric(4,4)", "0.0001", "0.0001"},
            {"date", "'2026-12-11'", "2026-12-11"},
            {"time", "'13:14:15.1234'", "13:14:15.1234"},
            {"timestamp", "'2026-12-11 13:14:15.1234'", "2026-12-11 13:14:15.1234"},
            {"boolean", "true", "TRUE"},
            {"char(5)", "'ab'", "ab   "},
        };
        if (!is_fb3(c))
        {
            cases.push_back({"int128", "170141183460469231731687303715884105727", "170141183460469231731687303715884105727"});
            cases.push_back({"numeric(38,10)", "1234567890123456789012345678.1234567890", "1234567890123456789012345678.1234567890"});
            cases.push_back({"decfloat(16)", "1.2345E+10", "1.2345E+10"});
            cases.push_back({"decfloat(34)", "-0.000000000000000000000000000000001", "-1E-33"});
            cases.push_back({"time with time zone", "'13:14:15.1234 UTC'", "13:14:15.1234 UTC"});
            cases.push_back({"timestamp with time zone", "'2026-12-11 13:14:15.1234 UTC'", "2026-12-11 13:14:15.1234 UTC"});
        }

        for (const auto& item : cases)
        {
            const auto text = captured(c, item.type, item.value);
            note("S8a", std::string(item.type) + " " + item.value + " -> " + text);
            CHECK_MESSAGE(text == std::string("ok: ") + item.text, item.type);
            CHECK_MESSAGE(captured(c, item.type, "") == "ok: NULL", item.type);
        }
    });
}

TEST_CASE("S8b: FLOAT and DOUBLE are captured exactly as a double")
{
    on_each_engine([](Connection& c) {
        const auto exact = [&](const char* type, const char* literal) {
            return first_cell(c.execute(std::string("execute block returns (n double precision) as declare variable v ")
                + type + " = " + literal + "; begin n = v; suspend; end"));
        };
        const auto double_value = exact("double precision", "0.1");
        const auto float_value = exact("float", "0.1");
        note("S8b", "double 0.1 -> " + double_value + "; float 0.1 -> " + float_value);
        CHECK(double_value == "0.10000000000000001");
        CHECK(float_value == "0.10000000149011612");
    });
}

TEST_CASE("S8c: strings keep their characters, bytes and length whatever the character set")
{
    on_each_engine([](Connection& c) {
        const std::string accented = "h\xC3\xA9" "llo \xE2\x82\xAC"; // "héllo €" in UTF-8.

        // Real character sets: the text and the full length in characters.
        for (const char* charset : {"utf8", "win1252"})
        {
            const auto result = c.execute(std::string("execute block returns (t varchar(4000) character set utf8, l bigint) "
                "as declare variable v varchar(20) character set ") + charset + " = '" + accented
                + "'; begin t = substring(v from 1 for 4); l = char_length(v); suspend; end");
            note("S8c", std::string(charset) + ": " + show(result.rows.at(0).at(0)) + " / " + show(result.rows.at(0).at(1)));
            CHECK(show(result.rows.at(0).at(0)) == "h\xC3\xA9" "ll");
            CHECK(show(result.rows.at(0).at(1)) == "7");
        }

        // CHARACTER SET NONE and OCTETS: captured as bytes, with the full length in bytes.
        const auto none = attempt([&] {
            const auto result = c.execute("execute block returns (b varchar(4000) character set octets, l bigint) "
                "as declare variable v varchar(10) character set none = 'abc'; "
                "begin b = cast(substring(v from 1 for 4) as varchar(4) character set octets); l = octet_length(v); suspend; end");
            return show(result.rows.at(0).at(0)) + " / " + show(result.rows.at(0).at(1));
        });
        note("S8c", "NONE cast to OCTETS: " + none);
        CHECK(none == "ok: 0x616263 / 3");

        const auto octets = attempt([&] {
            const auto result = c.execute("execute block returns (b varchar(4000) character set octets, l bigint) "
                "as declare variable v varchar(4) character set octets = x'01FF02'; "
                "begin b = substring(v from 1 for 4); l = octet_length(v); suspend; end");
            return show(result.rows.at(0).at(0)) + " / " + show(result.rows.at(0).at(1));
        });
        note("S8c", "OCTETS: " + octets);
        CHECK(octets == "ok: 0x01ff02 / 3");
    });
}

TEST_CASE("S8d: BLOBs are captured by prefix and full length")
{
    on_each_engine([](Connection& c) {
        const auto text = attempt([&] {
            const auto result = c.execute("execute block returns (t varchar(4000) character set utf8, l bigint) "
                "as declare variable v blob sub_type text = 'abcdefgh'; "
                "begin t = substring(v from 1 for 4); l = char_length(v); suspend; end");
            return show(result.rows.at(0).at(0)) + " / " + show(result.rows.at(0).at(1));
        });
        note("S8d", "text BLOB: " + text);
        CHECK(text == "ok: abcd / 8");

        const auto binary = attempt([&] {
            const auto result = c.execute("execute block returns (b varchar(4000) character set octets, l bigint) "
                "as declare variable v blob sub_type binary = x'0102FF03'; "
                "begin b = cast(substring(v from 1 for 3) as varchar(3) character set octets); l = octet_length(v); suspend; end");
            return show(result.rows.at(0).at(0)) + " / " + show(result.rows.at(0).at(1));
        });
        note("S8d", "binary BLOB: " + binary);
        CHECK(binary == "ok: 0x0102ff / 4");
    });
}

TEST_CASE("S8e: a domain and TYPE OF COLUMN can be resolved to a base type by preparing a CAST")
{
    on_each_engine([](Connection& c) {
        c.execute("create domain s8_money as numeric(12,2)");
        c.execute("create table s8_t (c s8_money, e varchar(10) character set win1252)");

        const auto type_of = [&](const std::string& expression) {
            return attempt([&] { return c.execute("select cast(null as " + expression + ") from rdb$database").columns.at(0).type; });
        };
        const auto domain = type_of("s8_money");
        const auto column = type_of("type of column s8_t.e");
        note("S8e", "domain -> " + domain + "; type of column -> " + column);
        CHECK(domain == "ok: NUMERIC(18,2)"); // Firebird reports the storage precision; the scale is kept.
        CHECK(column == "ok: VARCHAR(10)");
    });
}

TEST_CASE("S9: ALTER TRIGGER and CREATE OR ALTER PROCEDURE inside an uncommitted transaction")
{
    on_each_engine_at([](Connection& c, const std::string& path) {
        c.execute("create table s9 (id integer, v integer)");
        c.execute("create trigger s9_bi for s9 before insert as begin new.v = 1; end");
        c.execute("create procedure s9_p returns (o integer) as begin o = 1; suspend; end");

        auto other = Connection::open(embedded(path));
        auto transaction = c.begin_transaction();

        transaction->execute("create or alter trigger s9_bi for s9 before insert as begin new.v = 2; end");
        transaction->execute("create or alter procedure s9_p returns (o integer) as begin o = 2; suspend; end");

        transaction->execute("insert into s9 (id) values (1)");
        const auto own_trigger = first_cell(transaction->execute("select v from s9 where id = 1"));
        const auto own_procedure = first_cell(transaction->execute("select o from s9_p"));
        note("S9", "in the same transaction: the new trigger fired -> v = " + own_trigger + "; the new procedure -> o = " + own_procedure);

        const auto other_insert = attempt([&] {
            other->execute("insert into s9 (id) values (2)");
            return "v = " + first_cell(other->execute("select v from s9 where id = 2"));
        });
        const auto other_procedure = attempt([&] { return "o = " + first_cell(other->execute("select o from s9_p")); });
        const auto other_alter = attempt([&] {
            other->execute("create or alter trigger s9_bi for s9 before insert as begin new.v = 3; end");
            return std::string("altered");
        });
        note("S9", "another attachment meanwhile: insert -> " + other_insert + "; procedure -> " + other_procedure
            + "; alter trigger -> " + other_alter);

        transaction->rollback();
        c.execute("insert into s9 (id) values (3)");
        const auto after = first_cell(c.execute("select v from s9 where id = 3"));
        note("S9", "after the rollback the trigger is the original again -> v = " + after);
        // Measured on both embedded engines, and why altering routines inside the debug transaction is out:
        // the transaction itself keeps running the old bodies, while another attachment already runs the new
        // uncommitted ones, and cannot alter the same trigger meanwhile. The design never alters or creates
        // anything in the user's database (plan, section 7.7: real trigger firing is dropped).
        CHECK(own_trigger == "1");
        CHECK(own_procedure == "1");
        CHECK(other_insert == "ok: v = 2");
        CHECK(other_procedure == "ok: o = 2");
        CHECK(failed(other_alter));
        CHECK(after == "1");
    });
}

TEST_CASE("S10: read-only transactions, sequences, autonomous transactions and context variables")
{
    on_each_engine([](Connection& c) {
        c.execute("create sequence s10_g");
        c.execute("create table s10_t (i integer)");

        auto transaction = c.begin_transaction(TransactionOptions{.read_only = true});
        note("S10", "read-only: GEN_ID -> " + attempt([&] { return first_cell(transaction->execute("select gen_id(s10_g, 1) from rdb$database")); }));
        note("S10", "read-only: autonomous insert -> "
            + attempt([&] {
                  transaction->execute("execute block as begin in autonomous transaction do insert into s10_t values (1); end");
                  return std::string("done");
              }));
        note("S10", "read-only: plain insert -> "
            + attempt([&] { transaction->execute("insert into s10_t values (2)"); return std::string("done"); }));
        const auto context_set = attempt([&] {
            return first_cell(transaction->execute("select rdb$set_context('USER_TRANSACTION', 'A', '1') from rdb$database"));
        });
        note("S10", "read-only: USER_TRANSACTION context -> " + context_set);
        CHECK(context_set == "ok: 0");
        transaction->rollback();

        note("S10", "after rollback: s10_t has " + first_cell(c.execute("select count(*) from s10_t")) + " rows; "
            "generator is " + first_cell(c.execute("select gen_id(s10_g, 0) from rdb$database")));
    });
}

TEST_CASE("S11: how fast rows can be read one at a time")
{
    on_each_engine([](Connection& c) {
        constexpr int rows = 100000;
        const std::string block = "execute block returns (k integer) as declare i integer = 1; begin while (i <= "
            + std::to_string(rows) + ") do begin k = i; suspend; i = i + 1; end end";

        const auto measure = [&](std::size_t batch) {
            const auto started = std::chrono::steady_clock::now();
            auto transaction = c.begin_transaction();
            QueryOptions options;
            options.exact_reads = true;
            options.max_rows = 0;
            auto cursor = transaction->open_query(block, {}, options);
            int read = 0;
            while (true)
            {
                const auto got = cursor->fetch(batch);
                if (got.empty())
                    break;
                read += static_cast<int>(got.size());
            }
            const auto seconds = std::chrono::duration<double>(std::chrono::steady_clock::now() - started).count();
            CHECK(read == rows);
            return static_cast<long long>(rows / seconds);
        };

        const auto one_by_one = measure(1);
        const auto in_batches = measure(4096);
        note("S11", std::to_string(one_by_one) + " rows/s read one at a time; " + std::to_string(in_batches)
            + " rows/s in batches of 4096");
        CHECK(one_by_one > 5000);
    });
}

TEST_CASE("S12: statement and idle timeouts while a block is paused (Firebird 4+)")
{
    on_each_engine([](Connection& c) {
        if (is_fb3(c))
        {
            note("S12", "not applicable: Firebird 3.0 has no statement or session idle timeout");
            return;
        }

        const std::string block = "execute block returns (k integer) as begin k = 1; suspend; k = 2; suspend; end";

        c.execute("set statement timeout 1");
        const auto with_timeout = attempt([&] {
            Paused paused(c, block);
            paused.next();
            std::this_thread::sleep_for(3s);
            return show(paused.next()->front());
        });
        note("S12", "statement timeout 1 s, paused 3 s between rows: " + with_timeout);

        c.execute("set statement timeout 0");
        const auto guarded = attempt([&] {
            Paused paused(c, block);
            paused.next();
            std::this_thread::sleep_for(3s);
            return show(paused.next()->front());
        });
        note("S12", "after SET STATEMENT TIMEOUT 0: " + guarded);
        CHECK(guarded == "ok: 2");
        CHECK(failed(with_timeout));

        c.execute("set session idle timeout 1 second");
        const auto idle = attempt([&] {
            Paused paused(c, block);
            paused.next();
            std::this_thread::sleep_for(3s);
            return show(paused.next()->front());
        });
        note("S12", "session idle timeout 1 s, block paused 3 s: " + idle);
    });
}

TEST_CASE("S13: context variables set by a statement that then fails")
{
    on_each_engine([](Connection& c) {
        auto transaction = c.begin_transaction();
        const auto outcome = attempt([&] {
            transaction->execute("execute block as declare z integer = 0; declare d integer; begin "
                "d = rdb$set_context('USER_TRANSACTION', 'Q', 'set before the error'); d = 1 / z; end");
            return std::string("no error");
        });
        CHECK(failed(outcome));
        const auto kept = first_cell(transaction->execute("select rdb$get_context('USER_TRANSACTION', 'Q') from rdb$database"));
        note("S13", "after the block failed, USER_TRANSACTION context Q = " + kept);
    });
}

TEST_CASE("S14: WHILE (TRUE) with IF ... ELSE LEAVE behaves like WHILE, with labels, LEAVE and CONTINUE")
{
    on_each_engine([](Connection& c) {
        // OUTER and INNER are reserved words, so the labels are named differently.
        const std::string original =
            "execute block returns (k integer) as declare i integer = 0; declare j integer; begin "
            "lp_o: while (i < 4) do begin i = i + 1; j = 0; "
            "lp_i: while (j < 4) do begin j = j + 1; "
            "if (j = 2) then continue lp_i; "
            "if (i = 3 and j = 3) then leave lp_o; "
            "if (j = 4) then leave lp_i; "
            "k = i * 10 + j; suspend; end end end";

        const std::string rewritten =
            "execute block returns (k integer) as declare i integer = 0; declare j integer; begin "
            "lp_o: while (true) do begin if (i < 4) then begin i = i + 1; j = 0; "
            "lp_i: while (true) do begin if (j < 4) then begin j = j + 1; "
            "if (j = 2) then continue lp_i; "
            "if (i = 3 and j = 3) then leave lp_o; "
            "if (j = 4) then leave lp_i; "
            "k = i * 10 + j; suspend; end else leave; end end else leave; end end";

        const auto run = [&](const std::string& block) {
            return attempt([&] {
                Paused paused(c, block);
                std::string all;
                for (const auto& value : paused.rest())
                    all += value + ",";
                return all;
            });
        };
        const auto first = run(original);
        const auto second = run(rewritten);
        note("S14", "original: " + first + " rewritten: " + second);
        CHECK(first == second);
        CHECK(first == "ok: 11,13,21,23,31,");
    });
}


TEST_CASE("S2 and S6 through a server: how far the engine runs ahead of the client, and rows before an error")
{
    // Needs a running server (eng/start-test-server.ps1). Locally it is skipped unless FIRESTUDIO_TEST_SERVER is
    // set; on CI a missing server is an error, never a silent skip.
    const auto server = test_support::environment("FIRESTUDIO_TEST_SERVER");
    if (server.empty())
    {
        REQUIRE_MESSAGE(test_support::environment("CI") != "true", "CI must set FIRESTUDIO_TEST_SERVER");
        MESSAGE("Skipped: set FIRESTUDIO_TEST_SERVER (and FIRESTUDIO_TEST_PASSWORD) to run against a server.");
        return;
    }

    test_support::initialize_core();
    engine_tag = "server";
    test_support::TempDatabase database; // The server runs on this machine, so the path is shared.
    ConnectionParameters parameters;
    parameters.host = server;
    parameters.port = test_support::server_port();
    parameters.database = database.path();
    parameters.user = "SYSDBA";
    parameters.password = test_support::environment("FIRESTUDIO_TEST_PASSWORD");
    auto connection = Connection::create(parameters);
    note("S2", connection->info().server_version);

    for (const int rows : {1, 10, 1000})
    {
        Paused paused(*connection,
            "execute block returns (k integer) as declare i integer = 1; declare d integer; begin "
            "while (i <= " + std::to_string(rows) + ") do begin d = rdb$set_context('USER_TRANSACTION', 'C', i); "
            "k = i; suspend; i = i + 1; end end");

        long long worst_ahead = 0;
        for (int k = 1; k <= rows; ++k)
        {
            const auto row = paused.next();
            REQUIRE(row);
            CHECK(show(row->front()) == std::to_string(k));
            const auto counter = std::stoll(context(paused, "C"));
            CHECK(counter >= k);
            CHECK(counter <= rows);
            worst_ahead = std::max<long long>(worst_ahead, counter - k);
        }
        note("S2", std::to_string(rows) + " rows: the server ran at most " + std::to_string(worst_ahead)
            + " SUSPENDs ahead of the client");
        // The server can prefetch wire batches. The trace must still deliver every pause in order.
        CHECK_FALSE(paused.next());
    }

    Paused errored(*connection,
        "execute block returns (k integer) as declare z integer = 0; begin k = 1; suspend; k = 2; suspend; k = 1 / z; suspend; end");
    REQUIRE(errored.next());
    REQUIRE(errored.next());
    const auto outcome = attempt([&] { return show(errored.next()->front()); });
    note("S6", "through a server, the error after two rows: " + outcome);
    CHECK(failed(outcome));
    CHECK(errored.control("select 1 from rdb$database") == "1");
}
