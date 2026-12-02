#pragma once

#include <firestudio/core/query.h>

#include <cstdint>
#include <optional>
#include <string>
#include <vector>

namespace firestudio::core {

class Connection;

// Who may attach to the database (MON$SHUTDOWN_MODE).
enum class ShutdownMode
{
    Online,
    Multi,  // Shut down: only the owner and SYSDBA may attach, many times.
    Single, // Shut down: one attachment by the owner or SYSDBA.
    Full,   // Shut down: no attachments at all (only exclusive access by the server).
};

// The nbackup state (MON$BACKUP_STATE).
enum class BackupState
{
    Normal,
    Stalled, // Locked by nbackup: changes go to the delta file.
    Merge,   // Unlocked: the delta file is being merged back.
};

// Replication (MON$REPLICA_MODE, Firebird 4 and newer).
enum class ReplicaMode
{
    None,
    ReadOnly,
    ReadWrite,
};

// One secondary file of a multi-file database (RDB$FILES, shadows excluded).
struct SecondaryFile
{
    std::string name;
    std::int64_t start_page = 0;

    // In pages; 0 when the file has no fixed length (the last file grows).
    std::int64_t length = 0;
};

// What FireStudio shows about a database. Fields that only Firebird 4 and newer have are optional:
// empty for an ODS 12 (Firebird 3.0) database.
struct DatabaseProperties
{
    // General
    std::string engine_version; // e.g. "5.0.4", or "3.0.14" for an ODS 12 file opened by Engine12
    std::string server_version; // e.g. "WI-V5.0.4.1812 Firebird 5.0"
    int ods_major = 0;
    int ods_minor = 0;
    int sql_dialect = 0;
    std::string character_set; // The default character set; "NONE" if none was given at creation
    std::string owner;
    std::optional<Timestamp> created; // In the session's time zone
    std::string description;          // COMMENT ON DATABASE
    std::optional<std::string> guid;  // Firebird 4+
    std::optional<bool> sql_security_definer; // Default SQL SECURITY, Firebird 4+: true = DEFINER, false = INVOKER

    // Storage
    std::string file;            // The database file as the engine sees it (MON$DATABASE_NAME)
    int page_size = 0;           // In bytes
    std::int64_t pages = 0;      // Allocated pages, all files together
    std::int64_t size = 0;       // pages * page_size, in bytes
    std::int64_t page_buffers = 0;
    bool reserve_space = true;   // False when created or set with "no reserve" (full pages)
    bool forced_writes = true;   // Synchronous writes
    bool read_only = false;
    std::vector<SecondaryFile> secondary_files;

    // State
    ShutdownMode shutdown_mode = ShutdownMode::Online;
    BackupState backup_state = BackupState::Normal;
    std::optional<ReplicaMode> replica_mode; // Firebird 4+
    std::int64_t linger = 0; // Seconds the database stays open after the last detach

    // Transactions
    std::int64_t next_transaction = 0;
    std::int64_t oldest_active = 0;
    std::int64_t oldest_snapshot = 0;
    std::int64_t oldest_interesting = 0;
    std::int64_t sweep_interval = 0; // 0 = automatic sweep off
};

// Reads a database's properties. Works on every supported version (ODS 12 and 13). Throws Error
// (Database) when Firebird refuses, or (InvalidArgument) when the connection is closed.
[[nodiscard]] DatabaseProperties get_database_properties(Connection& connection);

} // namespace firestudio::core
