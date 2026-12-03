#pragma once

#include <firestudio/core/query.h>

#include <atomic>
#include <cstdint>
#include <memory>
#include <string>
#include <string_view>

namespace firestudio::core {

// Everything needed to attach to a Firebird database. Strings are UTF-8.
struct ConnectionParameters
{
    // Server host name or IP. Empty opens the database file directly with the embedded engine,
    // even if a Firebird server runs on this machine (use "localhost" to go through that server).
    std::string host;
    std::uint16_t port = 3050;

    // Database file path on the server, or an alias from the server's databases.conf.
    std::string database;

    std::string user;
    std::string password;
    std::string role;

    // Connection character set. UTF8 keeps every string lossless end to end.
    std::string charset = "UTF8";
};

// Facts about an open database.
struct DatabaseInfo
{
    std::string server_version; // e.g. "WI-V5.0.4.1812 Firebird 5.0"
    int ods_major = 0;          // On-disk structure version, e.g. 13.1 for Firebird 5
    int ods_minor = 0;
    int page_size = 0;          // In bytes
    int sql_dialect = 0;
};

// The Firebird connection string for the parameters: "host/port:database", or just the
// database for a local connection.
[[nodiscard]] std::string connection_string(const ConnectionParameters& parameters);

// A multi-statement transaction, held open until commit() or rollback() - unlike
// Connection::execute, nothing run through it is visible to other connections, or persisted, until
// commit() succeeds. Destroying it without either rolls everything back.
// The Connection it came from must stay open for as long as the transaction is. Safe to use from
// any thread, one call at a time; calls on the Connection and its transactions serialize with
// each other.
class Transaction
{
public:
    ~Transaction();

    Transaction(const Transaction&) = delete;
    Transaction& operator=(const Transaction&) = delete;

    // Runs one statement within this transaction; nothing is committed. "?" placeholders take the
    // parameters in order, as text (null for NULL). Throws Error(Database) if Firebird rejects the
    // statement, Error(InvalidArgument) if the parameter count does not match or the transaction
    // has already been committed or rolled back.
    QueryResult execute(std::string_view sql, const Parameters& parameters = {}, const QueryOptions& options = {});

    // Commits everything run so far. Throws Error(Database) on failure, Error(InvalidArgument) if
    // already committed or rolled back.
    void commit();

    // Discards everything run so far. Throws Error(Database) on failure, Error(InvalidArgument) if
    // already committed or rolled back.
    void rollback();

private:
    friend class Connection;

    struct Impl;
    explicit Transaction(std::unique_ptr<Impl> impl);

    std::unique_ptr<Impl> impl_;
};

// A query opened with Connection::open_query, read in batches. A SELECT with more rows than the
// first batch keeps its cursor and its own transaction open until every row is read or close() is
// called; anything else is already finished when open_query returns. While open, its transaction
// keeps any row locks it took (SELECT ... WITH LOCK) and the tables it reads stay in use. Use it from one thread at a
// time; its calls serialize with the Connection's. It may outlive the Connection: closing the
// connection ends it.
class QueryCursor
{
public:
    ~QueryCursor();

    QueryCursor(const QueryCursor&) = delete;
    QueryCursor& operator=(const QueryCursor&) = delete;

    // The columns and the first batch of rows; `truncated` when more rows were left.
    [[nodiscard]] const QueryResult& first() const noexcept;

    // Whether every row has been read, or the query was closed or failed.
    [[nodiscard]] bool finished() const noexcept;

    // Reads up to `count` more rows (fewer at the end, which finishes the query and commits its
    // transaction). Empty once finished. Setting `stop` ends the read early: it returns the rows
    // read so far and the query stays open (a flag already set when the call starts throws
    // Error(Cancelled), the query still open). Calling Connection::cancel() as well may interrupt
    // Firebird itself, which throws Error(Cancelled) and ends the query. Throws
    // Error(InvalidArgument) if the connection was closed, Error(Database) if Firebird fails (which
    // also ends the query).
    std::vector<std::vector<Value>> fetch(std::size_t count, const std::atomic<bool>* stop = nullptr);

    // Ends the query: closes the cursor and commits its transaction. Does nothing once finished.
    // Throws Error(Database) if the commit fails (the transaction is then rolled back).
    void close();

    struct Impl;

private:
    friend class Connection;
    explicit QueryCursor(std::unique_ptr<Impl> impl);

    std::unique_ptr<Impl> impl_;
};

// An attachment to a Firebird database. Not copyable; closes itself when destroyed.
// Safe to use from any thread, one call at a time.
class Connection
{
public:
    // Attaches to an existing database. Throws Error(Connection) on failure.
    [[nodiscard]] static std::unique_ptr<Connection> open(const ConnectionParameters& parameters);

    // Creates a new database and attaches to it. Throws Error(Connection) on failure.
    [[nodiscard]] static std::unique_ptr<Connection> create(const ConnectionParameters& parameters, int page_size = 16384);

    ~Connection();

    Connection(const Connection&) = delete;
    Connection& operator=(const Connection&) = delete;

    [[nodiscard]] const ConnectionParameters& parameters() const noexcept;
    [[nodiscard]] bool is_open() const noexcept;

    // Reads server and database details. Throws Error(Database) on failure.
    [[nodiscard]] DatabaseInfo info();

    // Runs one SQL statement in its own transaction, committed if it succeeds. SELECTs return their
    // rows; other statements return no columns. "?" placeholders take the parameters in order.
    // Throws Error(Database) if Firebird rejects the statement, Error(InvalidArgument) if the
    // parameter count does not match.
    // `stop`, when given, is this call's own stop flag: to stop the statement from another thread,
    // set it and then call cancel(). If it is already set when the statement starts, execute() throws
    // Error(Cancelled) without running it, so a stop that comes just before the start is not lost.
    QueryResult execute(std::string_view sql, const Parameters& parameters = {}, const QueryOptions& options = {},
        const std::atomic<bool>* stop = nullptr);

    // Runs one SQL statement like execute(), but a SELECT with more than options.max_rows rows keeps
    // its cursor open (see QueryCursor) instead of stopping there. The cursor's first() holds what
    // execute() would return. Throws as execute() does.
    [[nodiscard]] std::unique_ptr<QueryCursor> open_query(std::string_view sql, const Parameters& parameters = {},
        const QueryOptions& options = {}, const std::atomic<bool>* stop = nullptr);

    // Begins a multi-statement transaction: run statements with Transaction::execute, then
    // commit() or roll it back explicitly (destroying it without either rolls back).
    // Throws Error(Database) on failure to start.
    [[nodiscard]] std::unique_ptr<Transaction> begin_transaction();

    // Asks Firebird to stop the statement execute() is running on this connection, from any thread
    // (it does not wait for the running call). That execute() then throws Error(Cancelled), and its
    // transaction is rolled back. Does nothing when no statement runs or the connection is closed.
    // Never throws: a failure to deliver the cancel is logged.
    void cancel() noexcept;

    // Detaches from the database. Throws Error(Database) if Firebird reports a problem.
    // Does nothing if already closed.
    void close();

private:
    friend class QueryCursor;

    struct Impl;
    explicit Connection(std::unique_ptr<Impl> impl);


    std::unique_ptr<Impl> impl_;
};

} // namespace firestudio::core
