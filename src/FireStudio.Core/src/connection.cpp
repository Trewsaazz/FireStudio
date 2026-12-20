#include <firestudio/core/connection.h>

#include <firestudio/core/error.h>
#include <firestudio/core/log.h>

#include "firebird/client.h"
#include "firebird/statement.h"

#include <algorithm>
#include <memory>
#include <mutex>
#include <optional>
#include <string>
#include <vector>

namespace firestudio::core {

namespace {

using firebird::Client;
using firebird::Status;

std::string client_config(const ConnectionParameters& parameters)
{
    if (parameters.host.empty())
        return "Providers=Engine13,Engine12";

    std::string config;
    switch (parameters.wire_encryption)
    {
    case WireEncryption::Default: break;
    case WireEncryption::Enabled: config += "WireCrypt=Enabled\n"; break;
    case WireEncryption::Required: config += "WireCrypt=Required\n"; break;
    case WireEncryption::Disabled: config += "WireCrypt=Disabled\n"; break;
    default: throw Error(ErrorKind::InvalidArgument, "Invalid wire encryption mode.");
    }
    if (!parameters.auth_client.empty())
    {
        // Only plugin names and Firebird's list separators are allowed in this configuration value.
        if (!std::all_of(parameters.auth_client.begin(), parameters.auth_client.end(), [](unsigned char ch) {
            return (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9')
                || ch == '_' || ch == '-' || ch == '.' || ch == ',' || ch == ';' || ch == ' ';
        }))
            throw Error(ErrorKind::InvalidArgument, "Invalid client authentication plugin list.");
        config += "AuthClient=" + parameters.auth_client + "\n";
    }
    if (parameters.connection_timeout_seconds < 0)
        throw Error(ErrorKind::InvalidArgument, "Connection timeout must be non-negative.");
    if (parameters.connection_timeout_seconds > 0)
        config += "ConnectionTimeout=" + std::to_string(parameters.connection_timeout_seconds) + "\n";
    return config;
}

// Builds the database parameter block shared by attach and create.
Firebird::IXpbBuilder* build_dpb(Status& status, const ConnectionParameters& parameters)
{
    const auto config = client_config(parameters);
    auto* dpb = Client::get().util()->getXpbBuilder(status.get(), Firebird::IXpbBuilder::DPB, nullptr, 0);

    // Paths and names are UTF-8 throughout FireStudio.
    dpb->insertTag(status.get(), isc_dpb_utf8_filename);
    if (!parameters.user.empty())
        dpb->insertString(status.get(), isc_dpb_user_name, parameters.user.c_str());
    if (!parameters.password.empty())
        dpb->insertString(status.get(), isc_dpb_password, parameters.password.c_str());
    if (!parameters.role.empty())
        dpb->insertString(status.get(), isc_dpb_sql_role_name, parameters.role.c_str());
    if (!parameters.charset.empty())
        dpb->insertString(status.get(), isc_dpb_lc_ctype, parameters.charset.c_str());

    // Without a host, always use the embedded engines. Otherwise fbclient would first try a Firebird
    // server running on this machine, which behaves differently (passwords, file locks).
    // Engine13 (Firebird 5) comes first: it opens ODS 13.x and creates every new database. Only when it
    // rejects a file's on-disk structure does Firebird try Engine12 (Firebird 3.0), which opens ODS 12.0
    // as it is. When neither engine can open a file, Firebird's error reaches the caller unchanged.
    if (!config.empty())
        dpb->insertString(status.get(), isc_dpb_config, config.c_str());

    return dpb;
}

// Reads a little-endian integer of `length` bytes from an info response.
int read_int(const unsigned char* data, unsigned length)
{
    unsigned value = 0;
    for (unsigned i = 0; i < length && i < sizeof(value); ++i)
        value |= static_cast<unsigned>(data[i]) << (8 * i);
    return static_cast<int>(value);
}

DatabaseInfo parse_info(const unsigned char* buffer, std::size_t size)
{
    DatabaseInfo info;
    const unsigned char* p = buffer;
    const unsigned char* end = buffer + size;

    while (p < end && *p != isc_info_end)
    {
        const unsigned char item = *p++;
        if (item == isc_info_truncated || item == isc_info_error || end - p < 2)
            break;

        const unsigned length = static_cast<unsigned>(read_int(p, 2));
        p += 2;
        if (static_cast<std::size_t>(end - p) < length)
            break;

        switch (item)
        {
        case isc_info_firebird_version:
            // A count, then that many length-prefixed strings. The first describes the server.
            if (length >= 2 && p[0] > 0 && p[1] <= length - 2)
                info.server_version.assign(reinterpret_cast<const char*>(p + 2), p[1]);
            break;
        case isc_info_ods_version:
            info.ods_major = read_int(p, length);
            break;
        case isc_info_ods_minor_version:
            info.ods_minor = read_int(p, length);
            break;
        case isc_info_page_size:
            info.page_size = read_int(p, length);
            break;
        case isc_info_db_sql_dialect:
            info.sql_dialect = read_int(p, length);
            break;
        default:
            break;
        }

        p += length;
    }

    return info;
}

} // namespace

std::string connection_string(const ConnectionParameters& parameters)
{
    if (parameters.host.empty())
        return parameters.database;

    return parameters.host + "/" + std::to_string(parameters.port) + ":" + parameters.database;
}

struct Connection::Impl
{
    ConnectionParameters parameters;
    Firebird::IAttachment* attachment = nullptr;
    std::mutex mutex;

    // cancel() runs while execute() holds `mutex`, so it has its own. `running` is true only while
    // execute() is inside Firebird: a cancel is never raised between statements, and while it is
    // true close() cannot run, so `attachment` stays valid for cancel().
    std::mutex cancel_mutex;
    bool running = false;
    bool cancel_raised = false; // cancel() raised a cancel during the statement now running.

    // Queries with a cursor still open, and explicit transactions not yet ended (both guarded by
    // `mutex`); close() ends them before detaching.
    std::vector<QueryCursor::Impl*> cursors;
    std::vector<Transaction::Impl*> transactions;

    // Runs `work` (which talks to Firebird) as the part cancel() can stop. Call with `mutex` held.
    // A `stop` flag already set when it starts throws Error(Cancelled) without running it.
    template <typename Work>
    auto cancellable(const std::atomic<bool>* stop, Work&& work) -> decltype(work());

    // Ends every open query and explicit transaction (before a detach or a drop). Call with
    // `mutex` held.
    void end_open_work();

    // Ends a running window; see cancellable.
    struct NotRunning
    {
        Impl& impl;
        ~NotRunning();
    };
};

template <typename Work>
auto Connection::Impl::cancellable(const std::atomic<bool>* stop, Work&& work) -> decltype(work())
{
    {
        // Checked under cancel_mutex where `running` is set: a caller that sets its flag and then
        // calls cancel() either finds the statement running (and raises) or is seen here.
        std::lock_guard cancel_lock(cancel_mutex);
        if (stop && stop->load())
            throw Error(ErrorKind::Cancelled, "operation was cancelled");
        running = true;
        cancel_raised = false;
    }
    NotRunning not_running{*this};
    return work();
}

Connection::Impl::NotRunning::~NotRunning()
{
    std::lock_guard cancel_lock(impl.cancel_mutex);
    impl.running = false;

    // A cancel that reaches Firebird after the statement's last check stays on the attachment
    // and would fail the next call as it starts. Disabling and enabling cancel drops it.
    if (impl.cancel_raised)
    {
        try
        {
            Status status;
            impl.attachment->cancelOperation(status.get(), fb_cancel_disable);
            impl.attachment->cancelOperation(status.get(), fb_cancel_enable);
        }
        catch (...)
        {
            log(LogLevel::Warning, "Connection", "Could not clear a cancel after the statement ended");
        }
    }
}

// An open query: its statement, the transaction it runs in, and the connection it runs on (null
// once that connection has closed it).
struct QueryCursor::Impl
{
    Connection::Impl* connection = nullptr;
    QueryResult first;
    bool connection_closed = false;

    // The explicit transaction the query runs in, which it never commits or rolls back; null when
    // the query has its own `transaction` instead.
    Transaction::Impl* owner = nullptr;

    // Declared in this order so the statement is released before its transaction ends.
    std::unique_ptr<firebird::Transaction> transaction;
    std::unique_ptr<firebird::OpenStatement> statement;

    bool open() const noexcept { return statement != nullptr; }

    // Prepares and starts the statement in `in` and reads the first batch. In an owner's
    // transaction with options.ddl_in_own_transaction, a statement that prepares as DDL runs in a
    // transaction of the query's own instead, which finish() commits. Call inside the connection's
    // cancellable window, with its mutex held.
    void start(Firebird::ThrowStatusWrapper* status, Firebird::IAttachment* attachment, Firebird::ITransaction* in,
        std::string_view sql, const Parameters& parameters, const QueryOptions& options, const std::atomic<bool>* stop)
    {
        statement = std::make_unique<firebird::OpenStatement>(status, attachment, in, sql, options);

        auto* run_in = in;
        const auto type = statement->type();
        if (owner && options.ddl_in_own_transaction && (type == StatementType::Ddl || type == StatementType::SetGenerator))
        {
            transaction = std::make_unique<firebird::Transaction>(
                status, attachment, TransactionOptions{Isolation::ReadCommitted, connection && connection->parameters.read_only});
            owner = nullptr;
            run_in = transaction->get();
        }
        statement->start(status, run_in, parameters);

        auto rows = statement->read(status, options.max_rows, stop);
        first = std::move(statement->result());
        first.rows.insert(first.rows.end(), std::make_move_iterator(rows.begin()), std::make_move_iterator(rows.end()));
        // Run's Stop ends the statement (unlike a later fetch's, which keeps what it read).
        if (stop && stop->load())
            throw Error(ErrorKind::Cancelled, "operation was cancelled");
        first.truncated = !statement->exhausted();
        finish_if_exhausted(status);
    }

    // Ends the query after a failure: releasing its own transaction without commit rolls it back.
    // An owner's transaction is left as it is.
    void abandon() noexcept
    {
        statement.reset();
        transaction.reset();
    }

    // Closes the cursor and commits its own transaction. Call with the connection's mutex held.
    void finish(Firebird::ThrowStatusWrapper* status)
    {
        statement->close(status);
        statement.reset();
        if (transaction)
        {
            transaction->commit(status);
            transaction.reset();
        }
    }

    // Commits once every row has been read. Call with the connection's mutex held.
    void finish_if_exhausted(Firebird::ThrowStatusWrapper* status)
    {
        if (statement->exhausted())
            finish(status);
    }

    // Forgets this query in its connection's list. Call with the connection's mutex held.
    void unregister() noexcept
    {
        if (!connection)
            return;
        auto& list = connection->cursors;
        list.erase(std::remove(list.begin(), list.end(), this), list.end());
    }
};

Connection::Connection(std::unique_ptr<Impl> impl)
    : impl_(std::move(impl))
{
}

Connection::~Connection()
{
    try
    {
        close();
    }
    catch (const Error&)
    {
        // Already logged by throw_error; a destructor must not throw.
    }
}

std::unique_ptr<Connection> Connection::open(const ConnectionParameters& parameters)
{
    const auto target = connection_string(parameters);
    log(LogLevel::Info, "Connection", "Connecting to " + target + " as " + parameters.user);

    Status status;
    Firebird::IXpbBuilder* dpb = nullptr;
    try
    {
        dpb = build_dpb(status, parameters);
        auto impl = std::make_unique<Impl>();
        impl->parameters = parameters;
        impl->attachment = Client::get().provider()->attachDatabase(status.get(), target.c_str(),
            dpb->getBufferLength(status.get()), dpb->getBuffer(status.get()));
        dpb->dispose();

        log(LogLevel::Info, "Connection", "Connected to " + target);
        return std::unique_ptr<Connection>(new Connection(std::move(impl)));
    }
    catch (const Firebird::FbException& e)
    {
        if (dpb)
            dpb->dispose();
        firebird::throw_error(e, ErrorKind::Connection, "Could not connect to " + target);
    }
}

std::unique_ptr<Connection> Connection::create(const ConnectionParameters& parameters, int page_size)
{
    CreateOptions options;
    options.page_size = page_size;
    return create(parameters, options);
}

std::unique_ptr<Connection> Connection::create(const ConnectionParameters& parameters, const CreateOptions& options)
{
    const auto target = connection_string(parameters);
    log(LogLevel::Info, "Connection", "Creating database " + target);

    Status status;
    Firebird::IXpbBuilder* dpb = nullptr;
    try
    {
        dpb = build_dpb(status, parameters);
        dpb->insertInt(status.get(), isc_dpb_page_size, options.page_size);
        dpb->insertInt(status.get(), isc_dpb_sql_dialect, 3);
        const auto& charset = options.default_charset.empty() ? parameters.charset : options.default_charset;
        if (!charset.empty())
            dpb->insertString(status.get(), isc_dpb_set_db_charset, charset.c_str());

        auto impl = std::make_unique<Impl>();
        impl->parameters = parameters;
        impl->attachment = Client::get().provider()->createDatabase(status.get(), target.c_str(),
            dpb->getBufferLength(status.get()), dpb->getBuffer(status.get()));
        dpb->dispose();

        log(LogLevel::Info, "Connection", "Created database " + target);
        return std::unique_ptr<Connection>(new Connection(std::move(impl)));
    }
    catch (const Firebird::FbException& e)
    {
        if (dpb)
            dpb->dispose();
        firebird::throw_error(e, ErrorKind::Connection, "Could not create database " + target);
    }
}

const ConnectionParameters& Connection::parameters() const noexcept
{
    return impl_->parameters;
}

bool Connection::is_open() const noexcept
{
    std::lock_guard lock(impl_->mutex);
    return impl_->attachment != nullptr;
}

DatabaseInfo Connection::info()
{
    std::lock_guard lock(impl_->mutex);
    if (!impl_->attachment)
        throw Error(ErrorKind::InvalidArgument, "The connection is closed.");

    static constexpr unsigned char items[] = {
        isc_info_firebird_version,
        isc_info_ods_version,
        isc_info_ods_minor_version,
        isc_info_page_size,
        isc_info_db_sql_dialect,
        isc_info_end,
    };
    unsigned char buffer[1024] = {};

    Status status;
    try
    {
        impl_->attachment->getInfo(status.get(), sizeof(items), items, sizeof(buffer), buffer);
    }
    catch (const Firebird::FbException& e)
    {
        firebird::throw_error(e, ErrorKind::Database, "Could not read database information");
    }

    return parse_info(buffer, sizeof(buffer));
}

std::optional<SqlProblem> Connection::check(std::string_view sql)
{
    std::lock_guard lock(impl_->mutex);
    if (!impl_->attachment)
        throw Error(ErrorKind::InvalidArgument, "The connection is closed.");

    Status status;
    std::unique_ptr<firebird::Transaction> transaction;
    try
    {
        transaction = std::make_unique<firebird::Transaction>(
            status.get(), impl_->attachment, TransactionOptions{Isolation::ReadCommitted, true});
    }
    catch (const Firebird::FbException& e)
    {
        firebird::throw_error(e, ErrorKind::Connection, "Could not start a transaction to check a statement");
    }

    try
    {
        // Prepared only: nothing runs, and the read-only transaction is rolled back.
        auto* statement = impl_->attachment->prepare(status.get(), transaction->get(), static_cast<unsigned>(sql.size()),
            sql.data(), SQL_DIALECT_V6, 0);
        statement->free(status.get());
        transaction->rollback(status.get());
        return std::nullopt;
    }
    catch (const Firebird::FbException& e)
    {
        if (firebird::is_connection_lost(e))
            firebird::throw_error(e, ErrorKind::Connection, "Could not check a statement");
        return firebird::describe_problem(e);
    }
}

ExecutionPlan Connection::get_execution_plan(std::string_view sql)
{
    std::lock_guard lock(impl_->mutex);
    if (!impl_->attachment)
        throw Error(ErrorKind::InvalidArgument, "The connection is closed.");
    if (sql.empty())
        throw Error(ErrorKind::InvalidArgument, "A SQL statement is required.");

    return firebird::prepare_plan(impl_->attachment, sql);
}

QueryResult Connection::execute(std::string_view sql, const Parameters& parameters, const QueryOptions& options,
    const std::atomic<bool>* stop)
{
    auto cursor = open_query(sql, parameters, options, stop);
    cursor->close();
    return cursor->first();
}

std::unique_ptr<QueryCursor> Connection::open_query(std::string_view sql, const Parameters& parameters,
    const QueryOptions& options, const std::atomic<bool>* stop)
{
    std::lock_guard lock(impl_->mutex);
    if (!impl_->attachment)
        throw Error(ErrorKind::InvalidArgument, "The connection is closed.");

    auto query = std::make_unique<QueryCursor::Impl>();
    query->connection = impl_.get();

    // Only the statement and its own transaction can be cancelled. Once that has committed, a
    // cancel must not make it look as if it had not run.
    impl_->cancellable(stop, [&] {
        Status status;
        try
        {
            query->transaction = std::make_unique<firebird::Transaction>(
                status.get(), impl_->attachment, TransactionOptions{Isolation::ReadCommitted, impl_->parameters.read_only});
            query->start(status.get(), impl_->attachment, query->transaction->get(), sql, parameters, options, stop);
        }
        catch (const Firebird::FbException& e)
        {
            query->abandon();
            firebird::throw_error(e, ErrorKind::Database, "Statement failed");
        }
        catch (...)
        {
            query->abandon();
            throw;
        }
    });

    firebird::refine_declared_types(impl_->attachment, query->first);

    if (query->open())
        impl_->cursors.push_back(query.get());
    return std::unique_ptr<QueryCursor>(new QueryCursor(std::move(query)));
}

QueryCursor::QueryCursor(std::unique_ptr<Impl> impl)
    : impl_(std::move(impl))
{
}

QueryCursor::~QueryCursor()
{
    try
    {
        close();
    }
    catch (const Error&)
    {
        // Already logged; a destructor must not throw. The transaction has been rolled back.
    }
}

const QueryResult& QueryCursor::first() const noexcept
{
    return impl_->first;
}

bool QueryCursor::finished() const noexcept
{
    return !impl_->open();
}

std::vector<std::vector<Value>> QueryCursor::fetch(std::size_t count, const std::atomic<bool>* stop)
{
    auto& query = *impl_;
    if (query.connection_closed)
        throw Error(ErrorKind::InvalidArgument, "The connection is closed.");
    if (!query.open())
        return {};

    auto& connection = *query.connection;
    std::lock_guard lock(connection.mutex);
    if (query.connection_closed)
        throw Error(ErrorKind::InvalidArgument, "The connection is closed.");
    if (!query.open())
        return {};
    // A stop flag already set throws before Firebird is touched: the query is still usable then.
    auto touched = false;
    try
    {
        return connection.cancellable(stop, [&] {
            touched = true;
            Status status;
            try
            {
                auto rows = query.statement->read(status.get(), count, stop);
                query.finish_if_exhausted(status.get());
                if (!query.open())
                    query.unregister();
                return rows;
            }
            catch (const Firebird::FbException& e)
            {
                firebird::throw_error(e, ErrorKind::Database, "Could not read rows");
            }
        });
    }
    catch (...)
    {
        // A failed or interrupted read leaves the cursor unusable: end the query (rolled back).
        if (touched)
        {
            query.abandon();
            query.unregister();
        }
        throw;
    }
}

void QueryCursor::close()
{
    auto& query = *impl_;
    if (!query.open() || !query.connection)
        return;

    std::lock_guard lock(query.connection->mutex);
    if (!query.open())
        return;
    query.unregister();
    Status status;
    try
    {
        query.finish(status.get());
    }
    catch (const Firebird::FbException& e)
    {
        query.abandon();
        firebird::throw_error(e, ErrorKind::Database, "Could not close the query");
    }
}

void Connection::cancel() noexcept
{
    std::lock_guard cancel_lock(impl_->cancel_mutex);
    if (!impl_->running)
        return;

    impl_->cancel_raised = true;
    try
    {
        Status status;
        impl_->attachment->cancelOperation(status.get(), fb_cancel_raise);
        log(LogLevel::Info, "Connection", "Cancel requested");
    }
    catch (const Firebird::FbException& e)
    {
        try
        {
            char buffer[1024] = {};
            Client::get().util()->formatStatus(buffer, sizeof(buffer), e.getStatus());
            log(LogLevel::Warning, "Connection", std::string("Could not cancel the statement: ") + buffer);
        }
        catch (...)
        {
        }
    }
    catch (...)
    {
    }
}

struct Transaction::Impl
{
    // Null once the transaction has ended or its connection has closed (see `finished`).
    Connection::Impl* connection = nullptr;
    bool finished = false; // Set once commit() or rollback() has run.
    std::unique_ptr<firebird::Transaction> native;

    // The connection, if the transaction can still be used; throws why not otherwise.
    Connection::Impl& usable() const
    {
        if (finished)
            throw Error(ErrorKind::InvalidArgument, "The transaction has already been committed or rolled back.");
        if (!connection)
            throw Error(ErrorKind::InvalidArgument, "The connection is closed.");
        return *connection;
    }

    // Closes the queries still open in this transaction. Call with the connection's mutex held.
    void end_queries() noexcept
    {
        auto& list = connection->cursors;
        for (auto* query : list)
        {
            if (query->owner != this)
                continue;
            try
            {
                Status status;
                query->statement->close(status.get());
            }
            catch (const Firebird::FbException&)
            {
                // Releasing the statement below frees it all the same.
            }
            query->statement.reset();
            query->owner = nullptr;
        }
        list.erase(std::remove_if(list.begin(), list.end(), [](auto* query) { return !query->open(); }), list.end());
    }

    // Forgets this transaction in its connection once it has ended. Call with the mutex held.
    void forget() noexcept
    {
        auto& list = connection->transactions;
        list.erase(std::remove(list.begin(), list.end(), this), list.end());
        connection = nullptr;
    }

    // Commits (or rolls back) after ending this transaction's queries.
    template <typename End>
    void end(End&& how, const char* failure)
    {
        auto& owner = usable();
        std::lock_guard lock(owner.mutex);
        usable();

        end_queries();
        Status status;
        try
        {
            how(status.get());
        }
        catch (const Firebird::FbException& e)
        {
            firebird::throw_error(e, ErrorKind::Database, failure);
        }
        finished = true;
        native.reset();
        forget();
    }
};

Transaction::Transaction(std::unique_ptr<Impl> impl)
    : impl_(std::move(impl))
{
}

Transaction::~Transaction()
{
    auto& impl = *impl_;
    if (impl.finished || !impl.connection)
        return; // Already ended, or rolled back when its connection closed.

    std::lock_guard lock(impl.connection->mutex);
    if (!impl.connection)
        return;
    impl.end_queries();
    impl.native.reset(); // Releasing it without commit rolls it back.
    impl.forget();
}

QueryResult Transaction::execute(std::string_view sql, const Parameters& parameters, const QueryOptions& options,
    const std::atomic<bool>* stop)
{
    auto cursor = open_query(sql, parameters, options, stop);
    cursor->close();
    return cursor->first();
}

std::unique_ptr<QueryCursor> Transaction::open_query(std::string_view sql, const Parameters& parameters,
    const QueryOptions& options, const std::atomic<bool>* stop)
{
    auto& connection = impl_->usable();
    std::lock_guard lock(connection.mutex);
    impl_->usable();

    auto query = std::make_unique<QueryCursor::Impl>();
    query->connection = &connection;
    query->owner = impl_.get();

    // A statement that fails or is cancelled undoes only itself: Firebird runs each statement under
    // its own savepoint, so the transaction keeps what ran before it.
    connection.cancellable(stop, [&] {
        Status status;
        try
        {
            query->start(status.get(), connection.attachment, impl_->native->get(), sql, parameters, options, stop);
        }
        catch (const Firebird::FbException& e)
        {
            query->abandon();
            firebird::throw_error(e, ErrorKind::Database, "Statement failed");
        }
        catch (...)
        {
            query->abandon();
            throw;
        }
    });

    firebird::refine_declared_types(connection.attachment, query->first);

    if (query->open())
        connection.cursors.push_back(query.get());
    return std::unique_ptr<QueryCursor>(new QueryCursor(std::move(query)));
}

void Transaction::commit()
{
    impl_->end([this](auto* status) { impl_->native->commit(status); }, "Could not commit transaction");
}

void Transaction::rollback()
{
    impl_->end([this](auto* status) { impl_->native->rollback(status); }, "Could not roll back transaction");
}

std::unique_ptr<Transaction> Connection::begin_transaction(const TransactionOptions& options)
{
    std::lock_guard lock(impl_->mutex);
    if (!impl_->attachment)
        throw Error(ErrorKind::InvalidArgument, "The connection is closed.");

    Status status;
    try
    {
        auto effective = options;
        if (impl_->parameters.read_only)
            effective.read_only = true;
        auto impl = std::make_unique<Transaction::Impl>();
        impl->connection = impl_.get();
        impl->native = std::make_unique<firebird::Transaction>(status.get(), impl_->attachment, effective);
        impl_->transactions.push_back(impl.get());
        return std::unique_ptr<Transaction>(new Transaction(std::move(impl)));
    }
    catch (const Firebird::FbException& e)
    {
        firebird::throw_error(e, ErrorKind::Database, "Could not start transaction");
    }
}

// Ends open queries and transactions first: Firebird will not detach (or drop) while transactions
// are active. A query's own transaction commits (it only read); an explicit one rolls back.
// Call with `mutex` held.
void Connection::Impl::end_open_work()
{
    for (auto* query : cursors)
    {
        Status status;
        try
        {
            query->finish(status.get());
        }
        catch (const Firebird::FbException&)
        {
            query->abandon();
        }
        query->owner = nullptr;
        query->connection = nullptr;
        query->connection_closed = true;
    }
    cursors.clear();

    for (auto* transaction : transactions)
    {
        try
        {
            Status status;
            transaction->native->rollback(status.get());
        }
        catch (const Firebird::FbException&)
        {
            // Releasing it below tries once more, then lets the detach end it.
        }
        transaction->native.reset();
        transaction->connection = nullptr;
    }
    if (!transactions.empty())
        log(LogLevel::Info, "Connection", "Rolled back open transactions before disconnecting");
    transactions.clear();
}

void Connection::close()
{
    std::lock_guard lock(impl_->mutex);
    if (!impl_->attachment)
        return;

    impl_->end_open_work();

    auto* attachment = impl_->attachment;
    impl_->attachment = nullptr;

    Status status;
    try
    {
        attachment->detach(status.get()); // Releases the interface on success.
        log(LogLevel::Info, "Connection", "Disconnected from " + connection_string(impl_->parameters));
    }
    catch (const Firebird::FbException& e)
    {
        attachment->release();
        firebird::throw_error(e, ErrorKind::Database, "Error while disconnecting");
    }
}

void Connection::drop()
{
    std::lock_guard lock(impl_->mutex);
    if (!impl_->attachment)
        throw Error(ErrorKind::InvalidArgument, "The connection is closed");

    // Open queries and transactions end first, as for close(). If Firebird then refuses (another
    // attachment is open), the connection stays attached and usable, only without them.
    impl_->end_open_work();

    Status status;
    try
    {
        impl_->attachment->dropDatabase(status.get()); // Releases the interface on success.
    }
    catch (const Firebird::FbException& e)
    {
        firebird::throw_error(e, ErrorKind::Database, "Could not drop the database");
    }

    impl_->attachment = nullptr;
    log(LogLevel::Info, "Connection", "Dropped " + connection_string(impl_->parameters));
}

} // namespace firestudio::core
