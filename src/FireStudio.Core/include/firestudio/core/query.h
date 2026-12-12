#pragma once

#include <cstdint>
#include <optional>
#include <string>
#include <variant>
#include <vector>

namespace firestudio::core {

// An exact number that does not fit a 64-bit integer as is: NUMERIC/DECIMAL with a scale, INT128
// and DECFLOAT. Kept as Firebird formats it ("-1234.5600"), so no digit is ever lost.
struct Decimal
{
    std::string text;

    bool operator==(const Decimal&) const = default;
};

struct Date
{
    int year = 0;
    int month = 0;
    int day = 0;

    bool operator==(const Date&) const = default;
};

struct Time
{
    int hours = 0;
    int minutes = 0;
    int seconds = 0;
    int fractions = 0; // Ten-thousandths of a second, as Firebird stores them.

    bool operator==(const Time&) const = default;
};

struct Timestamp
{
    Date date;
    Time time;

    bool operator==(const Timestamp&) const = default;
};

using Bytes = std::vector<std::uint8_t>;

// One field of a result row. Text is UTF-8.
using Value = std::variant<std::monostate, bool, std::int64_t, double, Decimal, std::string, Date, Time, Timestamp, Bytes>;

[[nodiscard]] inline bool is_null(const Value& value) noexcept
{
    return std::holds_alternative<std::monostate>(value);
}

// How a column's values are represented, independent of the exact Firebird type.
enum class ColumnKind
{
    Boolean,   // bool
    Integer,   // std::int64_t (SMALLINT, INTEGER, BIGINT without scale)
    Decimal,   // Decimal (scaled NUMERIC/DECIMAL, INT128, DECFLOAT)
    Float,     // double
    Text,      // std::string (CHAR, VARCHAR, text BLOB, and time zone types as text)
    Date,      // Date
    Time,      // Time
    Timestamp, // Timestamp
    Binary,    // Bytes (binary BLOB, OCTETS strings)
    Unknown,   // Always null (e.g. arrays, which FireStudio does not read yet)
};

struct Column
{
    std::string name;     // Alias as it appears in the result, e.g. "CUSTOMER_NAME"
    std::string field;    // Underlying field name, if any
    std::string relation; // Table or view it comes from, if any
    std::string type;     // SQL type as shown to users, e.g. "VARCHAR(40)", "NUMERIC(18,2)"
    ColumnKind kind = ColumnKind::Unknown;
    bool nullable = true;

    // Firebird's id of the character set of a CHAR, VARCHAR or text BLOB column: 0 NONE, 1 OCTETS, 4 UTF8, ...
    // 0 for other types.
    unsigned charset_id = 0;
};

// What kind of statement ran, as Firebird reports it when preparing it. The bridge mirrors these
// values in ResultStatementType.
enum class StatementType
{
    Other,            // Anything Firebird reports otherwise.
    Select,           // SELECT, a selectable procedure, EXECUTE BLOCK that returns rows.
    SelectForUpdate,  // SELECT ... FOR UPDATE. WITH LOCK comes as Select: detect it from the text.
    Insert,           // INSERT; MERGE and UPDATE OR INSERT come as one of these three as well.
    Update,
    Delete,
    Ddl,              // CREATE, ALTER, RECREATE, DROP, COMMENT, GRANT, REVOKE, ...
    ExecuteProcedure, // EXECUTE PROCEDURE, and EXECUTE BLOCK that returns no rows.
    SetGenerator,     // SET GENERATOR.
    Savepoint,        // SAVEPOINT, RELEASE SAVEPOINT, ROLLBACK TO SAVEPOINT.
    StartTransaction,
    Commit,
    Rollback,
};

struct QueryResult
{
    std::vector<Column> columns;
    std::vector<std::vector<Value>> rows;

    // True when more rows were available than the requested maximum.
    bool truncated = false;

    // How many rows an INSERT, UPDATE, DELETE, MERGE or UPDATE OR INSERT changed; empty for
    // every other kind of statement (SELECT, DDL, EXECUTE PROCEDURE, ...).
    std::optional<std::int64_t> rows_affected;

    StatementType statement_type = StatementType::Other;
};

struct QueryOptions
{
    // Stop reading after this many rows (and set QueryResult::truncated). Empty reads everything.
    std::optional<std::size_t> max_rows;

    // BLOBs longer than this are cut off. Protects against loading huge BLOBs by accident.
    std::size_t max_blob_bytes = 16 * 1024 * 1024;

    // For statements run through a Transaction: one that Firebird prepares as DDL (or SET
    // GENERATOR) runs in a transaction of its own that commits at once, as isql does with AUTODDL
    // ON, and the explicit transaction is left as it was. Connection's own calls ignore it: every
    // statement there has its own transaction anyway.
    bool ddl_in_own_transaction = false;

    // A read returns exactly the rows asked for and never fetches one more to learn whether the
    // cursor ended, so a selectable procedure or EXECUTE BLOCK runs no further than the rows handed
    // out (the debugger pauses a block by not fetching). The end then shows only on the read that
    // finds no row, and until then the query counts as truncated.
    bool exact_reads = false;
};

// Parameters for "?" placeholders, as text; Firebird converts each to its parameter's real type.
// std::nullopt passes NULL. A BLOB parameter takes any length: for a binary BLOB the string's
// bytes are stored as they are (so it may hold arbitrary bytes), for a text BLOB it is UTF-8.
// The same goes for CHARACTER SET OCTETS strings (bytes as they are). Other parameters are
// limited to 32765 bytes.
using Parameters = std::vector<std::optional<std::string>>;

} // namespace firestudio::core
