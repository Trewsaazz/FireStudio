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

// Builds the database parameter block shared by attach and create.
Firebird::IXpbBuilder* build_dpb(Status& status, const ConnectionParameters& parameters)
{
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
    if (parameters.host.empty())
        dpb->insertString(status.get(), isc_dpb_config, "Providers=Engine13,Engine12");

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

    // Queries with a cursor still open (guarded by `mutex`); close() ends them before detaching.
    std::vector<QueryCursor::Impl*> cursors;

    // Runs `work` (which talks to Firebird) as the part cancel() can stop. Call with `mutex` held.
    // A `stop` flag already set when it starts throws Error(Cancelled) without running it.
    template <typename Work>
    auto cancellable(const std::atomic<bool>* stop, Work&& work) -> decltype(work());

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

// An open query: its transaction and statement, and the connection it runs on (null once that
// connection has closed it).
struct QueryCursor::Impl
{
    Connection::Impl* connection = nullptr;
    QueryResult first;
    bool connection_closed = false;

    // Declared in this order so the statement is released before its transaction ends.
    std::unique_ptr<firebird::Transaction> transaction;
    std::unique_ptr<firebird::OpenStatement> statement;

    bool open() const noexcept { return statement != nullptr; }

    // Ends the query after a failure: releasing the transaction without commit rolls it back.
    void abandon() noexcept
    {
        statement.reset();
        transaction.reset();
    }

    // Closes the cursor and commits. Call with the connection's mutex held.
    void finish(Firebird::ThrowStatusWrapper* status)
    {
        statement->close(status);
        statement.reset();
        transaction->commit(status);
        transaction.reset();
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
    const auto target = connection_string(parameters);
    log(LogLevel::Info, "Connection", "Creating database " + target);

    Status status;
    Firebird::IXpbBuilder* dpb = nullptr;
    try
    {
        dpb = build_dpb(status, parameters);
        dpb->insertInt(status.get(), isc_dpb_page_size, page_size);
        dpb->insertInt(status.get(), isc_dpb_sql_dialect, 3);
        if (!parameters.charset.empty())
            dpb->insertString(status.get(), isc_dpb_set_db_charset, parameters.charset.c_str());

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
            query->transaction = std::make_unique<firebird::Transaction>(status.get(), impl_->attachment);
            query->statement = std::make_unique<firebird::OpenStatement>(status.get(), impl_->attachment,
                query->transaction->get(), sql, parameters, options);

            auto rows = query->statement->read(status.get(), options.max_rows, stop);
            query->first = std::move(query->statement->result());
            query->first.rows.insert(query->first.rows.end(),
                std::make_move_iterator(rows.begin()), std::make_move_iterator(rows.end()));
            // Run's Stop ends the statement (unlike a later fetch's, which keeps what it read).
            if (stop && stop->load())
                throw Error(ErrorKind::Cancelled, "operation was cancelled");
            query->first.truncated = !query->statement->exhausted();
            query->finish_if_exhausted(status.get());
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
    query.unregister();
    Status status;
    try
    {
        query.statement->close(status.get());
        query.statement.reset();
        query.transaction->commit(status.get());
        query.transaction.reset();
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
    Firebird::IAttachment* attachment;
    std::mutex& mutex; // Shared with the owning Connection: calls on either serialize together.
    firebird::Transaction native;
    bool finished = false; // Set once commit() or rollback() has run.

    Impl(Firebird::IAttachment* attachment_, std::mutex& mutex_, Firebird::ThrowStatusWrapper* status)
        : attachment(attachment_)
        , mutex(mutex_)
        , native(status, attachment_)
    {
    }
};

Transaction::Transaction(std::unique_ptr<Impl> impl)
    : impl_(std::move(impl))
{
}

Transaction::~Transaction() = default;

QueryResult Transaction::execute(std::string_view sql, const Parameters& parameters, const QueryOptions& options)
{
    std::lock_guard lock(impl_->mutex);
    if (impl_->finished)
        throw Error(ErrorKind::InvalidArgument, "The transaction has already been committed or rolled back.");

    return firebird::run_statement(impl_->attachment, impl_->native.get(), sql, parameters, options);
}

void Transaction::commit()
{
    std::lock_guard lock(impl_->mutex);
    if (impl_->finished)
        throw Error(ErrorKind::InvalidArgument, "The transaction has already been committed or rolled back.");

    Status status;
    try
    {
        impl_->native.commit(status.get());
    }
    catch (const Firebird::FbException& e)
    {
        firebird::throw_error(e, ErrorKind::Database, "Could not commit transaction");
    }
    impl_->finished = true;
}

void Transaction::rollback()
{
    std::lock_guard lock(impl_->mutex);
    if (impl_->finished)
        throw Error(ErrorKind::InvalidArgument, "The transaction has already been committed or rolled back.");

    Status status;
    try
    {
        impl_->native.rollback(status.get());
    }
    catch (const Firebird::FbException& e)
    {
        firebird::throw_error(e, ErrorKind::Database, "Could not roll back transaction");
    }
    impl_->finished = true;
}

std::unique_ptr<Transaction> Connection::begin_transaction()
{
    std::lock_guard lock(impl_->mutex);
    if (!impl_->attachment)
        throw Error(ErrorKind::InvalidArgument, "The connection is closed.");

    Status status;
    try
    {
        auto impl = std::make_unique<Transaction::Impl>(impl_->attachment, impl_->mutex, status.get());
        return std::unique_ptr<Transaction>(new Transaction(std::move(impl)));
    }
    catch (const Firebird::FbException& e)
    {
        firebird::throw_error(e, ErrorKind::Database, "Could not start transaction");
    }
}

void Connection::close()
{
    std::lock_guard lock(impl_->mutex);
    if (!impl_->attachment)
        return;

    // End open queries first: Firebird will not detach while their transactions are active.
    for (auto* query : impl_->cursors)
    {
        Status status;
        try
        {
            query->statement->close(status.get());
            query->statement.reset();
            query->transaction->commit(status.get());
            query->transaction.reset();
        }
        catch (const Firebird::FbException&)
        {
            query->abandon();
        }
        query->connection = nullptr;
        query->connection_closed = true;
    }
    impl_->cursors.clear();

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

} // namespace firestudio::core
