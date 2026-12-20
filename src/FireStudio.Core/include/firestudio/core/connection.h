#pragma once

#include <firestudio/core/query.h>

#include <atomic>
#include <cstdint>
#include <memory>
#include <optional>
#include <string>
#include <string_view>

namespace firestudio::core {

enum class WireEncryption { Default, Enabled, Required, Disabled };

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

    // Client-enforced read-only mode: every transaction started on this connection uses isc_tpb_read.
    bool read_only = false;

    // Per-attachment remote client configuration. Defaults use the installed fbclient policy.
    WireEncryption wire_encryption = WireEncryption::Default;
    std::string auth_client;
    int connection_timeout_seconds = 0;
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

// How Connection::create makes a new database.
struct CreateOptions
{
    int page_size = 16384; // In bytes: 4096, 8192, 16384 or 32768.

    // The database's default character set, for columns declared without one. Empty: the
    // connection's character set (ConnectionParameters::charset).
    std::string default_charset;
};

// The Firebird connection string for the parameters: "host/port:database", or just the
// database for a local connection.
[[nodiscard]] std::string connection_string(const ConnectionParameters& parameters);

// How much of other transactions' work an explicit transaction sees.
enum class Isolation
{
    // Each statement sees what was committed when it started (Firebird 4+ read consistency).
    ReadCommitted,
    // The whole transaction sees the database as it was when the transaction started.
    Snapshot,
    // Snapshot, and the tables it reads cannot be changed by others until it ends.
    SnapshotTableStability,
};

struct TransactionOptions
{
    Isolation isolation = Isolation::ReadCommitted;
    bool read_only = false;

    // How long a statement waits for another transaction's lock, in seconds (0 waits as long as it
    // takes). Empty, the default, waits for nothing: a statement that meets another transaction's
    // uncommitted change fails at once.
    std::optional<int> lock_timeout_seconds;
};

// What Connection::check found wrong with a statement.
enum class ProblemKind
{
    Syntax,        // It does not parse (SQLCODE -104).
    UnknownObject, // It names a table, column, procedure or other object that does not exist (-204, -206).
    Other,         // Anything else Firebird reports when preparing it.
};

struct SqlProblem
{
    ProblemKind kind = ProblemKind::Other;
    std::string message; // Firebird's own text, UTF-8.
    int sqlcode = 0;

    // Where Firebird says the problem is: 1-based line and column, the column counted in UTF-8
    // bytes (as Firebird's parser counts them). 0 when it does not say.
    int line = 0;
    int column = 0;
};

// Estimated plans in Firebird's own text. Either format may be empty.
struct ExecutionPlan
{
    std::string detailed;
    std::string compact;
};

class QueryCursor;

// A multi-statement transaction, held open until commit() or rollback() - unlike
// Connection::execute, nothing run through it is visible to other connections, or persisted, until
// commit() succeeds. Destroying it without either rolls everything back. A statement that fails or
// is cancelled undoes only its own work: the transaction and what ran before it stay.
// It may outlive its Connection: closing the connection rolls it back, and later calls throw
// Error(InvalidArgument). Safe to use from any thread, one call at a time; calls on the Connection
// and its transactions serialize with each other.
class Transaction
{
public:
    ~Transaction();

    Transaction(const Transaction&) = delete;
    Transaction& operator=(const Transaction&) = delete;

    // Runs one statement within this transaction; nothing is committed. "?" placeholders take the
    // parameters in order, as text (null for NULL). Throws Error(Database) if Firebird rejects the
    // statement, Error(InvalidArgument) if the parameter count does not match or the transaction
    // has ended or its connection closed. `stop` works as for Connection::execute: set it, then call
    // the connection's cancel(); the statement throws Error(Cancelled) and the transaction stays.
    // With options.ddl_in_own_transaction, a DDL statement commits on its own (see QueryOptions);
    // if it fails or is stopped, its own transaction is rolled back and this one stays as it was.
    QueryResult execute(std::string_view sql, const Parameters& parameters = {}, const QueryOptions& options = {},
        const std::atomic<bool>* stop = nullptr);

    // Runs one statement like execute(), keeping a SELECT's cursor open past options.max_rows rows
    // (see QueryCursor). The query sees this transaction's own uncommitted work; reading it to the
    // end or closing it never commits anything. commit() and rollback() end it.
    [[nodiscard]] std::unique_ptr<QueryCursor> open_query(std::string_view sql, const Parameters& parameters = {},
        const QueryOptions& options = {}, const std::atomic<bool>* stop = nullptr);

    // Ends this transaction's open queries and commits everything run so far. Throws
    // Error(Database) on failure (the transaction stays open), Error(InvalidArgument) if it has
    // already ended or its connection closed.
    void commit();

    // Ends this transaction's open queries and discards everything run so far. Throws as commit().
    void rollback();

    struct Impl;

private:
    friend class Connection;

    explicit Transaction(std::unique_ptr<Impl> impl);

    std::unique_ptr<Impl> impl_;
};

// A query opened with Connection::open_query, read in batches. A SELECT with more rows than the
// first batch keeps its cursor and its own transaction open until every row is read or close() is
// called; anything else is already finished when open_query returns. A query opened with
// Transaction::open_query runs in that transaction instead: finishing it commits nothing, and the
// transaction's commit() or rollback() ends it. While open, its transaction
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
    friend class Transaction;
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

    // Creates a new database (dialect 3) and attaches to it. Throws Error(Connection) on failure,
    // e.g. when the file already exists.
    [[nodiscard]] static std::unique_ptr<Connection> create(const ConnectionParameters& parameters, const CreateOptions& options = {});

    // As above with only the page size given.
    [[nodiscard]] static std::unique_ptr<Connection> create(const ConnectionParameters& parameters, int page_size);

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
    // commit() or roll it back explicitly (destroying it without either rolls back). Its statements
    // wait for no locks: one that meets another transaction's uncommitted change fails at once.
    // Throws Error(Database) on failure to start, Error(InvalidArgument) if the connection is closed.
    [[nodiscard]] std::unique_ptr<Transaction> begin_transaction(const TransactionOptions& options = {});

    // Prepares a statement without running it (in a read-only transaction that is rolled back), to
    // find what is wrong with it: returns the problem Firebird reports, or nothing when it prepares.
    // Throws Error(Connection) when the check itself could not be done (the connection was lost),
    // Error(InvalidArgument) if the connection is closed.
    [[nodiscard]] std::optional<SqlProblem> check(std::string_view sql);

    // Prepares one statement in a read-only transaction and returns its plans without running it.
    // Throws Error(Database) on preparation failure, or Error(InvalidArgument) if closed or empty.
    [[nodiscard]] ExecutionPlan get_execution_plan(std::string_view sql);

    // Asks Firebird to stop the statement execute() is running on this connection, from any thread
    // (it does not wait for the running call). That execute() then throws Error(Cancelled), and its
    // transaction is rolled back. Does nothing when no statement runs or the connection is closed.
    // Never throws: a failure to deliver the cancel is logged.
    void cancel() noexcept;

    // Detaches from the database. Throws Error(Database) if Firebird reports a problem.
    // Does nothing if already closed.
    void close();

    // Drops the database this connection is attached to, and detaches: afterwards is_open() is
    // false and the file is gone. Open queries and transactions of this connection end first (as
    // for close()). Throws Error(Database) when Firebird refuses, e.g. while another attachment to
    // the database is open: the connection then stays open and usable. Throws
    // Error(InvalidArgument) if the connection is closed.
    void drop();

private:
    friend class QueryCursor;
    friend class Transaction;

    struct Impl;
    explicit Connection(std::unique_ptr<Impl> impl);


    std::unique_ptr<Impl> impl_;
};

} // namespace firestudio::core
