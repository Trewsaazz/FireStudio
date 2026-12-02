#pragma once

// Internal to FireStudio.Core: runs one SQL statement on an attachment and reads its results.

#include <firestudio/core/query.h>

#include <firebird/Interface.h>

#include <string_view>

namespace firestudio::core::firebird {

// A transaction that rolls back unless committed (or explicitly rolled back). Read committed with
// record versions: sees committed data, never waits on locks.
class Transaction
{
public:
    Transaction(Firebird::ThrowStatusWrapper* status, Firebird::IAttachment* attachment);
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
