#pragma once

// Internal to FireStudio.Core: runs one SQL statement on an attachment and reads its results.

#include <firestudio/core/connection.h>
#include <firestudio/core/query.h>

#include <firebird/Interface.h>

#include <atomic>
#include <cstddef>
#include <memory>
#include <optional>
#include <string_view>
#include <vector>

namespace firestudio::core::firebird {

// A transaction that rolls back unless committed (or explicitly rolled back). Read committed with
// record versions: sees committed data, never waits on locks.
class Transaction
{
public:
    Transaction(Firebird::ThrowStatusWrapper* status, Firebird::IAttachment* attachment,
        const TransactionOptions& options = {});
    ~Transaction();

    Transaction(const Transaction&) = delete;
    Transaction& operator=(const Transaction&) = delete;

    Firebird::ITransaction* get() const noexcept { return transaction_; }

    // Callers convert a thrown Firebird::FbException to whatever error type fits their contract.
    void commit(Firebird::ThrowStatusWrapper* status);
    void rollback(Firebird::ThrowStatusWrapper* status);

private:
    Firebird::ITransaction* transaction_ = nullptr;
};

// A statement prepared in one transaction and started in one the caller owns (the same or
// another on the attachment). Once started, a SELECT keeps its cursor open and is read in batches
// with read(); any other statement has run by the time start() returns (its one row, if any, and
// rows_affected are in result()). Callers convert a thrown Firebird::FbException to whatever error
// type fits their contract.
class OpenStatement
{
public:
    // Prepares the statement in `prepare_in` and describes its result; nothing runs yet.
    OpenStatement(Firebird::ThrowStatusWrapper* status, Firebird::IAttachment* attachment,
        Firebird::ITransaction* prepare_in, std::string_view sql, const QueryOptions& options);
    ~OpenStatement();

    OpenStatement(const OpenStatement&) = delete;
    OpenStatement& operator=(const OpenStatement&) = delete;

    // What Firebird prepared it as.
    StatementType type() const noexcept;

    // Runs it in `transaction` with the parameters: opens a SELECT's cursor, or executes anything
    // else. Call once.
    void start(Firebird::ThrowStatusWrapper* status, Firebird::ITransaction* transaction, const Parameters& parameters);

    // The columns, and for a statement that is not a SELECT, its row and rows_affected.
    QueryResult& result() noexcept;

    // Reads up to `count` more rows (all of them when empty). Fewer when the cursor ends, which
    // closes it, or when `stop` is set: it is checked between rows (Firebird's cancel does not
    // interrupt a cursor that is only being read row by row), and the rows read so far are
    // returned with the cursor still open.
    std::vector<std::vector<Value>> read(Firebird::ThrowStatusWrapper* status, std::optional<std::size_t> count,
        const std::atomic<bool>* stop = nullptr);

    // Whether every row has been read (always true for a statement that is not a SELECT).
    bool exhausted() const noexcept;

    // Closes the cursor and frees the statement. The transaction is the caller's to end.
    void close(Firebird::ThrowStatusWrapper* status);

private:
    struct Impl;
    std::unique_ptr<Impl> impl_;
};

// Reads both plans from a prepared statement in a separate read-only transaction.
ExecutionPlan prepare_plan(Firebird::IAttachment* attachment, std::string_view sql);

// Prepares and runs a statement in its own transaction, committed when it succeeds.
// SELECTs (and selectable procedures) return their rows; other statements return no columns.
// Throws Error(Database) on failure.
QueryResult run_statement(Firebird::IAttachment* attachment, std::string_view sql,
    const Parameters& parameters, const QueryOptions& options);

// Prepares and runs a statement within an existing transaction. Nothing is committed or rolled
// back here - the caller owns the transaction's lifetime. Otherwise identical to the overload
// above, including throwing Error(Database) on failure.
QueryResult run_statement(Firebird::IAttachment* attachment, Firebird::ITransaction* transaction,
    std::string_view sql, const Parameters& parameters, const QueryOptions& options);

// Result metadata only carries a number's storage precision (NUMERIC(10,2) arrives as
// NUMERIC(18,2)). For columns that come straight from a table, this replaces it with the declared
// precision from the system tables.
void refine_declared_types(Firebird::IAttachment* attachment, QueryResult& result);

} // namespace firestudio::core::firebird
