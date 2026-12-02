#include <firestudio/core/properties.h>

#include <firestudio/core/connection.h>
#include <firestudio/core/error.h>

#include <cctype>
#include <string>
#include <string_view>

namespace firestudio::core {

namespace {

std::string text_of(const Value& value)
{
    const auto* text = std::get_if<std::string>(&value);
    return text ? *text : std::string{};
}

std::int64_t number_of(const Value& value)
{
    const auto* number = std::get_if<std::int64_t>(&value);
    return number ? *number : 0;
}

std::string trim(std::string_view text)
{
    const auto is_space = [](char c) { return std::isspace(static_cast<unsigned char>(c)) != 0; };
    while (!text.empty() && is_space(text.front()))
        text.remove_prefix(1);
    while (!text.empty() && is_space(text.back()))
        text.remove_suffix(1);
    return std::string(text);
}

ShutdownMode shutdown_mode_of(std::int64_t code)
{
    switch (code)
    {
    case 1: return ShutdownMode::Multi;
    case 2: return ShutdownMode::Single;
    case 3: return ShutdownMode::Full;
    default: return ShutdownMode::Online;
    }
}

BackupState backup_state_of(std::int64_t code)
{
    switch (code)
    {
    case 1: return BackupState::Stalled;
    case 2: return BackupState::Merge;
    default: return BackupState::Normal;
    }
}

ReplicaMode replica_mode_of(std::int64_t code)
{
    switch (code)
    {
    case 1: return ReplicaMode::ReadOnly;
    case 2: return ReplicaMode::ReadWrite;
    default: return ReplicaMode::None;
    }
}

// MON$DATABASE and RDB$DATABASE in one row. Firebird 4 added columns; an ODS 13 database is always
// opened by Firebird 4 or newer, and an ODS 12 one only by Firebird 3.0, so the ODS tells which exist.
std::string properties_query(bool firebird4)
{
    std::string sql = R"(
        select
            rdb$get_context('SYSTEM', 'ENGINE_VERSION'),
            coalesce(d.rdb$character_set_name, 'NONE'),
            m.mon$owner,
            cast(m.mon$creation_date as timestamp),
            d.rdb$description,
            m.mon$database_name,
            m.mon$pages,
            m.mon$page_buffers,
            m.mon$reserve_space,
            m.mon$forced_writes,
            m.mon$read_only,
            m.mon$shutdown_mode,
            m.mon$backup_state,
            coalesce(d.rdb$linger, 0),
            m.mon$next_transaction,
            m.mon$oldest_active,
            m.mon$oldest_snapshot,
            m.mon$oldest_transaction,
            m.mon$sweep_interval)";

    if (firebird4)
        sql += R"(,
            m.mon$guid,
            d.rdb$sql_security,
            m.mon$replica_mode)";

    sql += R"(
        from mon$database m cross join rdb$database d)";
    return sql;
}

} // namespace

DatabaseProperties get_database_properties(Connection& connection)
{
    const auto info = connection.info();

    DatabaseProperties properties;
    properties.server_version = info.server_version;
    properties.ods_major = info.ods_major;
    properties.ods_minor = info.ods_minor;
    properties.sql_dialect = info.sql_dialect;
    properties.page_size = info.page_size;

    const bool firebird4 = info.ods_major >= 13;
    const auto result = connection.execute(properties_query(firebird4));
    if (result.rows.empty())
        throw Error(ErrorKind::Database, "Firebird returned no database properties.");

    const auto& row = result.rows[0];
    properties.engine_version = trim(text_of(row[0]));
    properties.character_set = trim(text_of(row[1]));
    properties.owner = trim(text_of(row[2]));
    if (const auto* created = std::get_if<Timestamp>(&row[3]))
        properties.created = *created;
    properties.description = text_of(row[4]);
    properties.file = trim(text_of(row[5]));
    properties.pages = number_of(row[6]);
    properties.size = properties.pages * properties.page_size;
    properties.page_buffers = number_of(row[7]);
    properties.reserve_space = number_of(row[8]) != 0;
    properties.forced_writes = number_of(row[9]) != 0;
    properties.read_only = number_of(row[10]) != 0;
    properties.shutdown_mode = shutdown_mode_of(number_of(row[11]));
    properties.backup_state = backup_state_of(number_of(row[12]));
    properties.linger = number_of(row[13]);
    properties.next_transaction = number_of(row[14]);
    properties.oldest_active = number_of(row[15]);
    properties.oldest_snapshot = number_of(row[16]);
    properties.oldest_interesting = number_of(row[17]);
    properties.sweep_interval = number_of(row[18]);

    if (firebird4)
    {
        properties.guid = trim(text_of(row[19]));
        // NULL means it was never set: Firebird's default, INVOKER.
        const auto* definer = std::get_if<bool>(&row[20]);
        properties.sql_security_definer = definer ? *definer : false;
        properties.replica_mode = replica_mode_of(number_of(row[21]));
    }

    // Secondary files of a multi-file database; shadows (a shadow number above 0) are not part of it.
    const auto files = connection.execute(R"(
        select rdb$file_name, rdb$file_start, rdb$file_length
        from rdb$files
        where coalesce(rdb$shadow_number, 0) = 0
        order by rdb$file_sequence)");
    for (const auto& file : files.rows)
        properties.secondary_files.push_back({trim(text_of(file[0])), number_of(file[1]), number_of(file[2])});

    return properties;
}

} // namespace firestudio::core
