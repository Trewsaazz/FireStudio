#pragma once

#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

namespace firestudio::core {

class Connection;

// Definitions of individual database objects, read from the system tables, in the form the object
// editors show them and DDL is written in. All names are as stored (unquoted, usually upper case).
//
// Types are SQL text such as "VARCHAR(60)", "NUMERIC(12,2)" or "BLOB SUB_TYPE TEXT", followed by
// " CHARACTER SET x" when a text type's character set differs from the database's default, so a
// type can be written back into DDL unchanged. Expressions (defaults, checks, computed columns) are
// the source text Firebird kept, without their keyword and outer parentheses: "0", not "DEFAULT 0";
// "VALUE > 0", not "CHECK (VALUE > 0)".

// One column of a table or view.
struct ColumnDefinition
{
    std::string name;

    // The column's type. For a column based on a domain, the domain's type.
    std::string data_type;

    // The user domain the column was declared with; empty if declared with a plain type.
    std::string domain;

    // Explicit COLLATE, if it differs from the character set's default collation.
    std::string collation;

    // NOT NULL declared on the column itself (a NOT NULL domain is not reflected here).
    bool not_null = false;

    // The column's own DEFAULT expression; empty if none (a domain default may still apply).
    std::string default_value;

    // COMPUTED BY expression; empty for stored columns.
    std::string computed_by;

    // GENERATED ... AS IDENTITY.
    bool identity = false;
    bool identity_always = false;
    std::int64_t identity_start = 1;
    std::int64_t identity_increment = 1;

    std::string description;
};

// A CHECK constraint on a table.
struct CheckConstraint
{
    // As stored; Firebird names unnamed constraints INTEG_n.
    std::string name;

    // The condition, without CHECK and its outer parentheses: "qty > 0".
    std::string condition;
};

// A UNIQUE constraint on a table.
struct UniqueConstraint
{
    std::string name;

    // In key order.
    std::vector<std::string> columns;
};

// A FOREIGN KEY constraint on a table.
struct ForeignKeyConstraint
{
    std::string name;

    // This table's columns, in key order.
    std::vector<std::string> columns;

    // The table it references and that table's columns, matching `columns` one to one.
    std::string referenced_table;
    std::vector<std::string> referenced_columns;

    // "NO ACTION", "CASCADE", "SET NULL" or "SET DEFAULT", as written after ON UPDATE / ON DELETE.
    // Firebird stores NO ACTION as RESTRICT; it is reported as NO ACTION.
    std::string on_update = "NO ACTION";
    std::string on_delete = "NO ACTION";
};

struct TableDefinition
{
    std::string name;
    std::string description;

    // In position order.
    std::vector<ColumnDefinition> columns;

    // The PRIMARY KEY constraint's name and columns in key order; both empty if it has none.
    std::string primary_key_name;
    std::vector<std::string> primary_key;

    // The table's other constraints, each list in constraint name order. NOT NULL is not a
    // constraint here: it is ColumnDefinition::not_null.
    std::vector<CheckConstraint> checks;
    std::vector<UniqueConstraint> unique_keys;
    std::vector<ForeignKeyConstraint> foreign_keys;
};

struct ViewDefinition
{
    std::string name;
    std::string description;

    // The SELECT the view was created with.
    std::string source;

    // Column names in position order.
    std::vector<std::string> columns;
};

struct IndexDefinition
{
    std::string name;
    std::string table;
    std::string description;

    // Indexed columns in order; empty for an expression index.
    std::vector<std::string> columns;

    // COMPUTED BY expression of an expression index; empty otherwise.
    std::string expression;

    // WHERE condition of a partial index (Firebird 5 / ODS 13.1+); empty otherwise.
    std::string condition;

    bool unique = false;
    bool descending = false;
    bool active = true;

    // "PRIMARY KEY", "FOREIGN KEY" or "UNIQUE" when the index enforces a constraint (it is then
    // changed through the constraint, not directly); empty for a plain index.
    std::string constraint_type;
};

struct DomainDefinition
{
    std::string name;
    std::string description;
    std::string data_type;
    std::string collation;
    bool not_null = false;
    std::string default_value;

    // CHECK condition, written in terms of VALUE; empty if none.
    std::string check;
};

struct ExceptionDefinition
{
    std::string name;
    std::string description;
    std::string message;
};

struct GeneratorDefinition
{
    std::string name;
    std::string description;

    // The value GEN_ID(name, 0) returns now.
    std::int64_t current_value = 0;

    // The START WITH and INCREMENT BY values it was created (or last altered) with.
    std::int64_t initial_value = 0;
    std::int64_t increment = 1;
};

struct ProcedureParameter
{
    std::string name;

    // Full DDL type as declared: "INTEGER", "VARCHAR(40) CHARACTER SET WIN1252 COLLATE WIN_PTBR",
    // "D_AMOUNT", "TYPE OF D_AMOUNT", or "TYPE OF COLUMN ORDERS.AMOUNT".
    std::string data_type;
    bool not_null = false;

    // Input default expression without leading DEFAULT or '='; empty if none.
    std::string default_value;
};

struct ProcedureDefinition
{
    std::string name;
    std::string package;
    std::string description;
    std::vector<ProcedureParameter> inputs;
    std::vector<ProcedureParameter> outputs;

    // PSQL body after AS; empty for external (UDR) or packaged procedures (see describe_package).
    std::string source;
    std::string engine_name;
    std::string entrypoint;

    // Firebird 4+ SQL SECURITY: "DEFINER", "INVOKER", or empty (default / Firebird 3.0).
    std::string sql_security;
};

struct FunctionDefinition
{
    std::string name;
    std::string package;
    std::string description;
    std::vector<ProcedureParameter> inputs;
    std::string return_type;
    bool return_not_null = false;
    bool deterministic = false;

    // PSQL body after AS; empty for external/legacy UDFs or packaged functions (see describe_package).
    std::string source;
    std::string engine_name;
    std::string entrypoint;
    std::string module_name;
    bool legacy = false;

    // Firebird 4+ SQL SECURITY: "DEFINER", "INVOKER", or empty (default / Firebird 3.0).
    std::string sql_security;
};

enum class TriggerKind
{
    Dml,
    Database,
    Ddl,
};

enum class TriggerTiming
{
    Before,
    After,
};

struct TriggerDefinition
{
    std::string name;
    std::string description;
    TriggerKind kind = TriggerKind::Dml;

    // Owning table or view for Dml triggers; empty otherwise.
    std::string table;
    TriggerTiming timing = TriggerTiming::Before;
    bool on_insert = false;
    bool on_update = false;
    bool on_delete = false;

    // For Database triggers: "CONNECT", "DISCONNECT", "TRANSACTION START", "TRANSACTION COMMIT", or "TRANSACTION ROLLBACK".
    std::string database_event;

    // For Ddl triggers: "ANY DDL STATEMENT" or "CREATE TABLE OR ALTER TABLE ...".
    std::string ddl_events;
    bool active = true;
    std::int64_t position = 0;

    // PSQL body after AS (leading AS stripped from RDB$TRIGGER_SOURCE); empty for external triggers.
    std::string source;
    std::string engine_name;
    std::string entrypoint;
    std::string sql_security;
    bool is_system = false;
};

// A named, typed item in a schema outline: a column, a parameter or an argument.
struct OutlineItem
{
    std::string name;
    std::string data_type;
};

// A table, view or virtual (MON$) table with its columns, in position order.
struct OutlineRelation
{
    std::string name;
    bool is_view = false;
    bool is_system = false;
    std::vector<OutlineItem> columns;

    // The PRIMARY KEY's columns in key order; empty for a view or a table without one.
    std::vector<std::string> primary_key;
};

enum class RoutineKind
{
    Procedure,
    Function,
};

// A stored procedure or function that can be called from SQL; a package member has its package's
// name in `package` (private members are left out).
struct OutlineRoutine
{
    RoutineKind kind = RoutineKind::Procedure;
    std::string package;
    std::string name;
    bool is_system = false;

    // A procedure with SUSPEND, used in FROM; others are run with EXECUTE PROCEDURE.
    bool selectable = false;

    // Input parameters (procedures) or arguments (functions), in order.
    std::vector<OutlineItem> inputs;

    // Output parameters of a procedure, in order.
    std::vector<OutlineItem> outputs;

    // The type a function returns.
    std::string return_type;
};

struct OutlinePackage
{
    std::string name;
    bool is_system = false;
};

struct PackageRoutine
{
    RoutineKind kind = RoutineKind::Procedure;
    std::string name;
    bool is_private = false;
    bool selectable = false;
    std::string engine_name;
    std::string entrypoint;
};

struct PackageDefinition
{
    std::string name;
    std::string description;
    std::string header_source;
    std::string body_source;
    bool valid_body = false;

    // Firebird 4+ SQL SECURITY: "DEFINER", "INVOKER", or empty (default / Firebird 3.0).
    std::string sql_security;

    // All procedures and functions declared or implemented in the package (including private ones).
    std::vector<PackageRoutine> routines;
};

// A FOREIGN KEY of `table`: its columns and the referenced table's columns, matching one to one.
struct OutlineForeignKey
{
    std::string name;
    std::string table;
    std::vector<std::string> columns;
    std::string referenced_table;
    std::vector<std::string> referenced_columns;
};

// Every name SQL completion offers and the keys the query builder joins on, read in a few queries
// for the whole database. Each list is ordered by name (routines by package, then name; foreign
// keys by table, then name); system objects are included and flagged.
struct SchemaOutline
{
    std::vector<OutlineRelation> relations;
    std::vector<OutlineRoutine> routines;
    std::vector<OutlinePackage> packages;
    std::vector<OutlineForeignKey> foreign_keys;
};

// Reads the outline of the whole database. Throws Error(Database) if the system tables cannot be
// read.
[[nodiscard]] SchemaOutline get_schema_outline(Connection& connection);

// Each reads one object's definition. Throws Error(Database) if there is no such object, or if the
// system tables cannot be read.
[[nodiscard]] TableDefinition describe_table(Connection& connection, std::string_view name);
[[nodiscard]] ViewDefinition describe_view(Connection& connection, std::string_view name);
[[nodiscard]] IndexDefinition describe_index(Connection& connection, std::string_view name);
[[nodiscard]] DomainDefinition describe_domain(Connection& connection, std::string_view name);
[[nodiscard]] ExceptionDefinition describe_exception(Connection& connection, std::string_view name);
[[nodiscard]] GeneratorDefinition describe_generator(Connection& connection, std::string_view name);
[[nodiscard]] ProcedureDefinition describe_procedure(Connection& connection, std::string_view name, std::string_view package = {});
[[nodiscard]] FunctionDefinition describe_function(Connection& connection, std::string_view name, std::string_view package = {});
[[nodiscard]] PackageDefinition describe_package(Connection& connection, std::string_view name);
[[nodiscard]] TriggerDefinition describe_trigger(Connection& connection, std::string_view name);

} // namespace firestudio::core
