#include "statement.h"

#include "client.h"

#include <firestudio/core/error.h>

#include <algorithm>
#include <cstring>
#include <memory>
#include <string>
#include <utility>

namespace firestudio::core::firebird {

namespace {

using Firebird::FbException;
using Firebird::IMessageMetadata;
using Firebird::ThrowStatusWrapper;

constexpr unsigned charset_octets = 1;
constexpr unsigned charset_unicode_fss = 3;
constexpr unsigned charset_utf8 = 4;

// The most a VARCHAR message field can hold.
constexpr std::size_t max_text_parameter_bytes = 32765;

// Releases a reference-counted Firebird interface when it goes out of scope.
template <typename T>
class Ref
{
public:
    explicit Ref(T* pointer = nullptr) noexcept : pointer_(pointer) {}
    ~Ref() { reset(); }

    Ref(const Ref&) = delete;
    Ref& operator=(const Ref&) = delete;

    Ref(Ref&& other) noexcept : pointer_(other.release()) {}
    Ref& operator=(Ref&& other) noexcept
    {
        reset(other.release());
        return *this;
    }

    T* get() const noexcept { return pointer_; }
    T* operator->() const noexcept { return pointer_; }

    T* release() noexcept { return std::exchange(pointer_, nullptr); }

    void reset(T* pointer = nullptr) noexcept
    {
        if (pointer_)
            pointer_->release();
        pointer_ = pointer;
    }

private:
    T* pointer_;
};

// Bytes per character, used to show VARCHAR(n) in characters rather than bytes.
unsigned bytes_per_char(unsigned charset)
{
    switch (charset)
    {
    case charset_utf8: return 4;
    case charset_unicode_fss: return 3;
    default: return 1;
    }
}

std::string numeric_type(const char* storage_precision, int sub_type, int scale)
{
    if (scale == 0 && sub_type == 0)
        return {};
    return std::string(sub_type == 2 ? "DECIMAL(" : "NUMERIC(") + storage_precision + "," + std::to_string(-scale) + ")";
}

// The SQL type name shown to users, from the statement's original (uncoerced) metadata.
std::string type_name(ThrowStatusWrapper* status, IMessageMetadata* metadata, unsigned index)
{
    const unsigned type = metadata->getType(status, index);
    const int sub_type = metadata->getSubType(status, index);
    const int scale = metadata->getScale(status, index);
    const unsigned length = metadata->getLength(status, index);
    const unsigned chars = length / bytes_per_char(metadata->getCharSet(status, index));

    switch (type)
    {
    case SQL_TEXT: return "CHAR(" + std::to_string(chars) + ")";
    case SQL_VARYING: return "VARCHAR(" + std::to_string(chars) + ")";
    case SQL_SHORT: { auto n = numeric_type("4", sub_type, scale); return n.empty() ? "SMALLINT" : n; }
    case SQL_LONG: { auto n = numeric_type("9", sub_type, scale); return n.empty() ? "INTEGER" : n; }
    case SQL_INT64: { auto n = numeric_type("18", sub_type, scale); return n.empty() ? "BIGINT" : n; }
    case SQL_INT128: { auto n = numeric_type("38", sub_type, scale); return n.empty() ? "INT128" : n; }
    case SQL_FLOAT: return "FLOAT";
    case SQL_DOUBLE:
    case SQL_D_FLOAT: return "DOUBLE PRECISION";
    case SQL_DEC16: return "DECFLOAT(16)";
    case SQL_DEC34: return "DECFLOAT(34)";
    case SQL_BOOLEAN: return "BOOLEAN";
    case SQL_TYPE_DATE: return "DATE";
    case SQL_TYPE_TIME: return "TIME";
    case SQL_TIME_TZ:
    case SQL_TIME_TZ_EX: return "TIME WITH TIME ZONE";
    case SQL_TIMESTAMP: return "TIMESTAMP";
    case SQL_TIMESTAMP_TZ:
    case SQL_TIMESTAMP_TZ_EX: return "TIMESTAMP WITH TIME ZONE";
    case SQL_BLOB: return sub_type == 1 ? "BLOB SUB_TYPE TEXT" : "BLOB SUB_TYPE " + std::to_string(sub_type);
    case SQL_ARRAY: return "ARRAY";
    case SQL_NULL: return "NULL";
    default: return "TYPE " + std::to_string(type);
    }
}

// Types FireStudio asks Firebird to send as text, because Firebird formats them exactly (INT128,
// DECFLOAT) or because decoding them needs time zone data on the client (the TZ types).
bool read_as_text(unsigned type)
{
    switch (type)
    {
    case SQL_INT128:
    case SQL_DEC16:
    case SQL_DEC34:
    case SQL_TIME_TZ:
    case SQL_TIME_TZ_EX:
    case SQL_TIMESTAMP_TZ:
    case SQL_TIMESTAMP_TZ_EX:
        return true;
    default:
        return false;
    }
}

ColumnKind column_kind(unsigned original_type, int sub_type, int scale, unsigned charset)
{
    switch (original_type)
    {
    case SQL_BOOLEAN: return ColumnKind::Boolean;
    case SQL_SHORT:
    case SQL_LONG:
    case SQL_INT64: return scale == 0 ? ColumnKind::Integer : ColumnKind::Decimal;
    case SQL_INT128:
    case SQL_DEC16:
    case SQL_DEC34: return ColumnKind::Decimal;
    case SQL_FLOAT:
    case SQL_DOUBLE:
    case SQL_D_FLOAT: return ColumnKind::Float;
    case SQL_TEXT:
    case SQL_VARYING: return charset == charset_octets ? ColumnKind::Binary : ColumnKind::Text;
    case SQL_TIME_TZ:
    case SQL_TIME_TZ_EX:
    case SQL_TIMESTAMP_TZ:
    case SQL_TIMESTAMP_TZ_EX: return ColumnKind::Text;
    case SQL_TYPE_DATE: return ColumnKind::Date;
    case SQL_TYPE_TIME: return ColumnKind::Time;
    case SQL_TIMESTAMP: return ColumnKind::Timestamp;
    case SQL_BLOB: return sub_type == 1 ? ColumnKind::Text : ColumnKind::Binary;
    default: return ColumnKind::Unknown;
    }
}

// The output metadata FireStudio reads with: the statement's own, with read_as_text types switched to
// UTF-8 text so the server converts them.
IMessageMetadata* reading_metadata(ThrowStatusWrapper* status, IMessageMetadata* original)
{
    const unsigned count = original->getCount(status);
    bool needs_coercion = false;
    for (unsigned i = 0; i < count; ++i)
        needs_coercion = needs_coercion || read_as_text(original->getType(status, i));

    if (!needs_coercion)
    {
        original->addRef();
        return original;
    }

    Ref builder(original->getBuilder(status));
    for (unsigned i = 0; i < count; ++i)
    {
        if (!read_as_text(original->getType(status, i)))
            continue;
        builder->setType(status, i, SQL_VARYING);
        builder->setCharSet(status, i, charset_utf8);
        builder->setLength(status, i, 64 * 4);
        builder->setScale(status, i, 0);
    }
    return builder->getMetadata(status);
}

// Formats a scaled integer exactly: 123456 with scale -2 is "1234.56".
std::string format_scaled(std::int64_t value, int scale)
{
    const bool negative = value < 0;
    // Work on the magnitude as unsigned so the most negative value does not overflow.
    const auto magnitude = negative ? static_cast<std::uint64_t>(-(value + 1)) + 1 : static_cast<std::uint64_t>(value);
    std::string digits = std::to_string(magnitude);

    const auto decimals = static_cast<std::size_t>(-scale);
    if (digits.size() <= decimals)
        digits.insert(0, decimals - digits.size() + 1, '0');
    digits.insert(digits.size() - decimals, 1, '.');

    return negative ? "-" + digits : digits;
}

std::string read_blob_bytes(ThrowStatusWrapper* status, Firebird::IAttachment* attachment,
    Firebird::ITransaction* transaction, ISC_QUAD* id, std::size_t limit)
{
    Ref blob(attachment->openBlob(status, transaction, id, 0, nullptr));
    std::string data;
    char segment[32 * 1024];
    unsigned length = 0;

    while (data.size() < limit)
    {
        const int result = blob->getSegment(status, sizeof(segment), segment, &length);
        if (result == Firebird::IStatus::RESULT_NO_DATA)
            break;
        data.append(segment, std::min<std::size_t>(length, limit - data.size()));
    }

    blob->close(status); // Releases the interface on success.
    blob.release();
    return data;
}

struct Reader
{
    ThrowStatusWrapper* status;
    Firebird::IAttachment* attachment;
    Firebird::ITransaction* transaction;
    IMessageMetadata* metadata;
    const QueryOptions& options;

    // exact_as_text: the column was switched to text by reading_metadata but holds an exact number.
    Value read(const unsigned char* message, unsigned index, bool exact_as_text) const
    {
        if (*reinterpret_cast<const short*>(message + metadata->getNullOffset(status, index)) != 0)
            return std::monostate{};

        const unsigned char* data = message + metadata->getOffset(status, index);
        const unsigned type = metadata->getType(status, index);
        const unsigned charset = metadata->getCharSet(status, index);
        const int scale = metadata->getScale(status, index);
        auto* util = Client::get().util();

        switch (type)
        {
        case SQL_TEXT:
        {
            std::string text(reinterpret_cast<const char*>(data), metadata->getLength(status, index));
            if (charset == charset_octets)
                return Bytes(text.begin(), text.end());
            // CHAR is space-padded to its full byte length; the padding is not part of the value.
            text.erase(text.find_last_not_of(' ') + 1);
            return text;
        }
        case SQL_VARYING:
        {
            unsigned short length = 0;
            std::memcpy(&length, data, sizeof(length));
            std::string text(reinterpret_cast<const char*>(data + sizeof(length)), length);
            if (charset == charset_octets)
                return Bytes(text.begin(), text.end());
            if (exact_as_text)
                return Decimal{std::move(text)};
            return text;
        }
        case SQL_SHORT: return scaled(*reinterpret_cast<const std::int16_t*>(data), scale);
        case SQL_LONG: return scaled(*reinterpret_cast<const std::int32_t*>(data), scale);
        case SQL_INT64: return scaled(*reinterpret_cast<const std::int64_t*>(data), scale);
        case SQL_FLOAT: return static_cast<double>(*reinterpret_cast<const float*>(data));
        case SQL_DOUBLE:
        case SQL_D_FLOAT: return *reinterpret_cast<const double*>(data);
        case SQL_BOOLEAN: return *data != 0;
        case SQL_TYPE_DATE: return date(util, *reinterpret_cast<const ISC_DATE*>(data));
        case SQL_TYPE_TIME: return time(util, *reinterpret_cast<const ISC_TIME*>(data));
        case SQL_TIMESTAMP:
        {
            const auto* stamp = reinterpret_cast<const ISC_TIMESTAMP*>(data);
            return Timestamp{date(util, stamp->timestamp_date), time(util, stamp->timestamp_time)};
        }
        case SQL_BLOB:
        {
            ISC_QUAD id;
            std::memcpy(&id, data, sizeof(id));
            auto bytes = read_blob_bytes(status, attachment, transaction, &id, options.max_blob_bytes);
            if (metadata->getSubType(status, index) == 1)
                return bytes;
            return Bytes(bytes.begin(), bytes.end());
        }
        default:
            return std::monostate{}; // Arrays and anything unknown.
        }
    }

private:
    static Value scaled(std::int64_t value, int scale)
    {
        if (scale == 0)
            return value;
        return Decimal{format_scaled(value, scale)};
    }

    static Date date(Firebird::IUtil* util, ISC_DATE value)
    {
        unsigned year = 0, month = 0, day = 0;
        util->decodeDate(value, &year, &month, &day);
        return {static_cast<int>(year), static_cast<int>(month), static_cast<int>(day)};
    }

    static Time time(Firebird::IUtil* util, ISC_TIME value)
    {
        unsigned hours = 0, minutes = 0, seconds = 0, fractions = 0;
        util->decodeTime(value, &hours, &minutes, &seconds, &fractions);
        return {static_cast<int>(hours), static_cast<int>(minutes), static_cast<int>(seconds), static_cast<int>(fractions)};
    }
};

// Writes a parameter's bytes into a new blob and returns its id. Binary blobs get the bytes as
// they are; text blobs are given UTF-8 and Firebird transliterates to the column's character set.
ISC_QUAD write_blob(ThrowStatusWrapper* status, Firebird::IAttachment* attachment, Firebird::ITransaction* transaction,
    const std::string& bytes, int sub_type, unsigned charset)
{
    // XPB builders are disposable rather than reference counted.
    const auto dispose = [](Firebird::IXpbBuilder* builder) { builder->dispose(); };
    std::unique_ptr<Firebird::IXpbBuilder, decltype(dispose)> bpb(nullptr, dispose);
    if (sub_type == 1 && charset != charset_utf8 && charset != 0)
    {
        bpb.reset(Client::get().util()->getXpbBuilder(status, Firebird::IXpbBuilder::BPB, nullptr, 0));
        bpb->insertInt(status, isc_bpb_source_type, 1);
        bpb->insertInt(status, isc_bpb_source_interp, static_cast<int>(charset_utf8));
        bpb->insertInt(status, isc_bpb_target_type, 1);
        bpb->insertInt(status, isc_bpb_target_interp, static_cast<int>(charset));
    }

    ISC_QUAD id{};
    Ref blob(attachment->createBlob(status, transaction, &id,
        bpb.get() ? bpb->getBufferLength(status) : 0, bpb.get() ? bpb->getBuffer(status) : nullptr));

    constexpr std::size_t max_segment = 32 * 1024;
    for (std::size_t offset = 0; offset < bytes.size(); offset += max_segment)
    {
        const auto length = std::min(max_segment, bytes.size() - offset);
        blob->putSegment(status, static_cast<unsigned>(length), bytes.data() + offset);
    }

    blob->close(status); // Releases the interface on success.
    blob.release();
    return id;
}

// Builds the input message: parameters sent as UTF-8 text (or NULL) and converted by Firebird,
// except BLOB parameters, which are written into a blob first so they have no size limit and
// binary data arrives unchanged.
struct Input
{
    Ref<IMessageMetadata> metadata;
    std::vector<unsigned char> buffer;
};

Input build_input(ThrowStatusWrapper* status, Firebird::IAttachment* attachment, Firebird::ITransaction* transaction,
    Firebird::IStatement* statement, const Parameters& parameters)
{
    Ref original(statement->getInputMetadata(status));
    const unsigned count = original->getCount(status);
    if (count != parameters.size())
        throw Error(ErrorKind::InvalidArgument,
            "The statement has " + std::to_string(count) + " parameter(s) but " + std::to_string(parameters.size())
                + " value(s) were given.");

    Input input;
    if (count == 0)
        return input;

    std::vector<bool> is_blob(count);
    Ref builder(original->getBuilder(status));
    for (unsigned i = 0; i < count; ++i)
    {
        is_blob[i] = original->getType(status, i) == SQL_BLOB;
        if (is_blob[i])
            continue; // Keeps its own type; the value is a blob id.

        // OCTETS strings hold bytes, not text: send them unconverted, like binary blobs.
        const auto type = original->getType(status, i);
        const bool octets = (type == SQL_TEXT || type == SQL_VARYING) && original->getCharSet(status, i) == charset_octets;
        const auto length = parameters[i] ? parameters[i]->size() : 0;
        builder->setType(status, i, SQL_VARYING);
        builder->setCharSet(status, i, octets ? charset_octets : charset_utf8);
        builder->setLength(status, i, static_cast<unsigned>(std::max<std::size_t>(length, 1)));
        builder->setScale(status, i, 0);
        builder->setSubType(status, i, 0);
    }
    input.metadata.reset(builder->getMetadata(status));
    input.buffer.assign(input.metadata->getMessageLength(status), 0);

    for (unsigned i = 0; i < count; ++i)
    {
        auto* null_flag = reinterpret_cast<short*>(input.buffer.data() + input.metadata->getNullOffset(status, i));
        if (!parameters[i])
        {
            *null_flag = -1;
            continue;
        }

        *null_flag = 0;
        auto* data = input.buffer.data() + input.metadata->getOffset(status, i);
        if (is_blob[i])
        {
            const auto id = write_blob(status, attachment, transaction, *parameters[i],
                original->getSubType(status, i), original->getCharSet(status, i));
            std::memcpy(data, &id, sizeof(id));
            continue;
        }

        if (parameters[i]->size() > max_text_parameter_bytes)
            throw Error(ErrorKind::InvalidArgument, "Parameter " + std::to_string(i + 1) + " is "
                + std::to_string(parameters[i]->size()) + " bytes long; text parameters are limited to "
                + std::to_string(max_text_parameter_bytes) + " bytes.");

        const auto length = static_cast<unsigned short>(parameters[i]->size());
        std::memcpy(data, &length, sizeof(length));
        std::memcpy(data + sizeof(length), parameters[i]->data(), length);
    }
    return input;
}

std::vector<Column> describe(ThrowStatusWrapper* status, IMessageMetadata* original)
{
    std::vector<Column> columns;
    const unsigned count = original->getCount(status);
    columns.reserve(count);

    for (unsigned i = 0; i < count; ++i)
    {
        Column column;
        column.name = original->getAlias(status, i);
        column.field = original->getField(status, i);
        column.relation = original->getRelation(status, i);
        column.type = type_name(status, original, i);
        column.kind = column_kind(original->getType(status, i), original->getSubType(status, i),
            original->getScale(status, i), original->getCharSet(status, i));
        column.nullable = original->isNullable(status, i);
        column.charset_id = original->getCharSet(status, i);
        columns.push_back(std::move(column));
    }
    return columns;
}

StatementType statement_type(unsigned type)
{
    switch (type)
    {
    case isc_info_sql_stmt_select: return StatementType::Select;
    case isc_info_sql_stmt_select_for_upd: return StatementType::SelectForUpdate;
    case isc_info_sql_stmt_insert: return StatementType::Insert;
    case isc_info_sql_stmt_update: return StatementType::Update;
    case isc_info_sql_stmt_delete: return StatementType::Delete;
    case isc_info_sql_stmt_ddl: return StatementType::Ddl;
    case isc_info_sql_stmt_exec_procedure: return StatementType::ExecuteProcedure;
    case isc_info_sql_stmt_set_generator: return StatementType::SetGenerator;
    case isc_info_sql_stmt_savepoint: return StatementType::Savepoint;
    case isc_info_sql_stmt_start_trans: return StatementType::StartTransaction;
    case isc_info_sql_stmt_commit: return StatementType::Commit;
    case isc_info_sql_stmt_rollback: return StatementType::Rollback;
    default: return StatementType::Other;
    }
}

} // namespace

ExecutionPlan prepare_plan(Firebird::IAttachment* attachment, std::string_view sql)
{
    Status status;
    try
    {
        Transaction transaction(status.get(), attachment, TransactionOptions{Isolation::ReadCommitted, true});
        Ref statement(attachment->prepare(status.get(), transaction.get(), static_cast<unsigned>(sql.size()),
            sql.data(), SQL_DIALECT_V6, 0));

        ExecutionPlan plan;
        if (const auto* detailed = statement->getPlan(status.get(), FB_TRUE))
            plan.detailed = detailed;
        if (const auto* compact = statement->getPlan(status.get(), FB_FALSE))
            plan.compact = compact;

        statement->free(status.get());
        statement.release();
        transaction.rollback(status.get());
        return plan;
    }
    catch (const FbException& e)
    {
        throw_error(e, is_connection_lost(e) ? ErrorKind::Connection : ErrorKind::Database,
            "Could not read the estimated execution plan");
    }
}

struct OpenStatement::Impl
{
    Firebird::IAttachment* attachment = nullptr;
    Firebird::ITransaction* transaction = nullptr; // Where it was prepared, then where it runs.
    QueryOptions options;
    unsigned type = 0; // Firebird's isc_info_sql_stmt_* value.

    Ref<Firebird::IStatement> statement;
    Ref<Firebird::IResultSet> cursor;
    Ref<IMessageMetadata> reading;
    std::vector<unsigned char> message;
    std::vector<bool> exact_as_text; // INT128 and DECFLOAT: read as text, but exact numbers.
    QueryResult result;

    // The row read past the last batch, to tell whether there are more; the next batch starts with it.
    std::optional<std::vector<Value>> pending;

    std::vector<Value> read_row(ThrowStatusWrapper* status)
    {
        const Reader reader{status, attachment, transaction, reading.get(), options};
        // One entry per column (result.columns may have been moved out by the caller).
        std::vector<Value> row;
        row.reserve(exact_as_text.size());
        for (unsigned i = 0; i < exact_as_text.size(); ++i)
            row.push_back(reader.read(message.data(), i, exact_as_text[i]));
        return row;
    }

    // The next row from the cursor, or nothing once it has ended.
    std::optional<std::vector<Value>> next(ThrowStatusWrapper* status)
    {
        if (!cursor.get() || cursor->fetchNext(status, message.data()) != Firebird::IStatus::RESULT_OK)
            return std::nullopt;
        return read_row(status);
    }
};

OpenStatement::OpenStatement(ThrowStatusWrapper* status, Firebird::IAttachment* attachment,
    Firebird::ITransaction* prepare_in, std::string_view sql, const QueryOptions& options)
    : impl_(std::make_unique<Impl>())
{
    auto& impl = *impl_;
    impl.attachment = attachment;
    impl.transaction = prepare_in;
    impl.options = options;

    impl.statement.reset(attachment->prepare(status, prepare_in, static_cast<unsigned>(sql.size()), sql.data(),
        SQL_DIALECT_V6, Firebird::IStatement::PREPARE_PREFETCH_METADATA));
    impl.type = impl.statement->getType(status);
    impl.result.statement_type = statement_type(impl.type);

    Ref original(impl.statement->getOutputMetadata(status));
    impl.result.columns = describe(status, original.get());

    impl.reading.reset(reading_metadata(status, original.get()));
    impl.message.resize(impl.reading->getMessageLength(status));

    for (unsigned i = 0; i < impl.result.columns.size(); ++i)
    {
        const auto type = original->getType(status, i);
        impl.exact_as_text.push_back(type == SQL_INT128 || type == SQL_DEC16 || type == SQL_DEC34);
    }
}

StatementType OpenStatement::type() const noexcept
{
    return impl_->result.statement_type;
}

void OpenStatement::start(ThrowStatusWrapper* status, Firebird::ITransaction* transaction, const Parameters& parameters)
{
    auto& impl = *impl_;
    impl.transaction = transaction;

    auto input = build_input(status, impl.attachment, transaction, impl.statement.get(), parameters);
    if (impl.type == isc_info_sql_stmt_select || impl.type == isc_info_sql_stmt_select_for_upd)
    {
        impl.cursor.reset(impl.statement->openCursor(status, transaction, input.metadata.get(),
            input.buffer.empty() ? nullptr : input.buffer.data(), impl.reading.get(), 0));
        return;
    }

    // DDL, DML, or EXECUTE PROCEDURE (which returns at most one row).
    impl.statement->execute(status, transaction, input.metadata.get(),
        input.buffer.empty() ? nullptr : input.buffer.data(), impl.reading.get(),
        impl.message.empty() ? nullptr : impl.message.data());
    if (!impl.result.columns.empty())
        impl.result.rows.push_back(impl.read_row(status));

    // Firebird reports MERGE and UPDATE OR INSERT as one of these three too.
    if (impl.type == isc_info_sql_stmt_insert || impl.type == isc_info_sql_stmt_update || impl.type == isc_info_sql_stmt_delete)
        impl.result.rows_affected = static_cast<std::int64_t>(impl.statement->getAffectedRecords(status));
}

OpenStatement::~OpenStatement() = default;

QueryResult& OpenStatement::result() noexcept
{
    return impl_->result;
}

std::vector<std::vector<Value>> OpenStatement::read(ThrowStatusWrapper* status, std::optional<std::size_t> count,
    const std::atomic<bool>* stop)
{
    auto& impl = *impl_;
    std::vector<std::vector<Value>> rows;

    while (!count || rows.size() < *count)
    {
        if (stop && stop->load(std::memory_order_relaxed))
            return rows;

        auto row = impl.pending ? std::exchange(impl.pending, std::nullopt) : impl.next(status);
        if (!row)
        {
            close(status);
            return rows;
        }
        rows.push_back(std::move(*row));
    }

    if (impl.options.exact_reads)
        return rows;

    // Read one more to know whether the cursor has ended; it starts the next batch.
    impl.pending = impl.next(status);
    if (!impl.pending)
        close(status);
    return rows;
}

bool OpenStatement::exhausted() const noexcept
{
    return !impl_->cursor.get() && !impl_->pending;
}

void OpenStatement::close(ThrowStatusWrapper* status)
{
    auto& impl = *impl_;
    if (impl.cursor.get())
    {
        impl.cursor->close(status); // Releases the interface on success.
        impl.cursor.release();
    }
    if (impl.statement.get())
    {
        impl.statement->free(status); // Releases the interface on success.
        impl.statement.release();
    }
}

namespace {

QueryResult execute_prepared(ThrowStatusWrapper* status, Firebird::IAttachment* attachment,
    Firebird::ITransaction* transaction, std::string_view sql, const Parameters& parameters, const QueryOptions& options)
{
    OpenStatement open(status, attachment, transaction, sql, options);
    open.start(status, transaction, parameters);
    auto rows = open.read(status, options.max_rows);
    auto result = std::move(open.result());
    result.rows.insert(result.rows.end(), std::make_move_iterator(rows.begin()), std::make_move_iterator(rows.end()));
    result.truncated = !open.exhausted();
    open.close(status);
    return result;
}

} // namespace

Transaction::Transaction(ThrowStatusWrapper* status, Firebird::IAttachment* attachment,
    const TransactionOptions& options)
{
    auto* tpb = Client::get().util()->getXpbBuilder(status, Firebird::IXpbBuilder::TPB, nullptr, 0);
    try
    {
        tpb->insertTag(status, options.read_only ? isc_tpb_read : isc_tpb_write);
        switch (options.isolation)
        {
        case Isolation::ReadCommitted:
            // With record versions: sees committed data, never waits on locks. Firebird 4+
            // upgrades this to read consistency by default.
            tpb->insertTag(status, isc_tpb_read_committed);
            tpb->insertTag(status, isc_tpb_rec_version);
            break;
        case Isolation::Snapshot:
            tpb->insertTag(status, isc_tpb_concurrency);
            break;
        case Isolation::SnapshotTableStability:
            tpb->insertTag(status, isc_tpb_consistency);
            break;
        }
        if (options.lock_timeout_seconds)
        {
            tpb->insertTag(status, isc_tpb_wait);
            if (*options.lock_timeout_seconds > 0)
                tpb->insertInt(status, isc_tpb_lock_timeout, *options.lock_timeout_seconds);
        }
        else
            tpb->insertTag(status, isc_tpb_nowait);
        transaction_ = attachment->startTransaction(status, tpb->getBufferLength(status), tpb->getBuffer(status));
    }
    catch (...)
    {
        tpb->dispose();
        throw;
    }
    tpb->dispose();
}

Transaction::~Transaction()
{
    if (!transaction_)
        return;

    // Rolling back after an error; a second failure here has nothing useful to report.
    Status status;
    try
    {
        transaction_->rollback(status.get());
    }
    catch (const FbException&)
    {
        transaction_->release();
    }
}

void Transaction::commit(ThrowStatusWrapper* status)
{
    transaction_->commit(status); // Releases the interface on success.
    transaction_ = nullptr;
}

void Transaction::rollback(ThrowStatusWrapper* status)
{
    transaction_->rollback(status); // Releases the interface on success.
    transaction_ = nullptr;
}

QueryResult run_statement(Firebird::IAttachment* attachment, std::string_view sql,
    const Parameters& parameters, const QueryOptions& options)
{
    Status status_holder;
    auto* status = status_holder.get();

    try
    {
        Transaction transaction(status, attachment);
        auto result = execute_prepared(status, attachment, transaction.get(), sql, parameters, options);
        transaction.commit(status);
        return result;
    }
    catch (const FbException& e)
    {
        throw_error(e, ErrorKind::Database, "Statement failed");
    }
}

QueryResult run_statement(Firebird::IAttachment* attachment, Firebird::ITransaction* transaction,
    std::string_view sql, const Parameters& parameters, const QueryOptions& options)
{
    Status status_holder;

    try
    {
        return execute_prepared(status_holder.get(), attachment, transaction, sql, parameters, options);
    }
    catch (const FbException& e)
    {
        throw_error(e, ErrorKind::Database, "Statement failed");
    }
}

void refine_declared_types(Firebird::IAttachment* attachment, QueryResult& result)
{
    for (auto& column : result.columns)
    {
        const bool numeric = column.type.rfind("NUMERIC(", 0) == 0 || column.type.rfind("DECIMAL(", 0) == 0;
        if (!numeric || column.relation.empty() || column.field.empty())
            continue;

        const auto lookup = run_statement(attachment,
            "select f.rdb$field_precision from rdb$relation_fields rf "
            "join rdb$fields f on f.rdb$field_name = rf.rdb$field_source "
            "where rf.rdb$relation_name = ? and rf.rdb$field_name = ?",
            {column.relation, column.field}, {});

        if (lookup.rows.empty())
            continue;
        const auto* precision = std::get_if<std::int64_t>(&lookup.rows[0][0]);
        if (!precision || *precision <= 0)
            continue;

        // "NUMERIC(18,2)" -> "NUMERIC(10,2)": keep the name and scale, replace the precision.
        const auto open = column.type.find('(');
        const auto comma = column.type.find(',');
        column.type = column.type.substr(0, open + 1) + std::to_string(*precision) + column.type.substr(comma);
    }
}

} // namespace firestudio::core::firebird
