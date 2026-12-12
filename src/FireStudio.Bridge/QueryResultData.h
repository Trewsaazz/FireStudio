#pragma once

namespace FireStudio::Bridge {

// Mirrors firestudio::core::ColumnKind: how a column's values arrive in .NET.
public enum class ResultColumnKind
{
    Boolean,   // bool
    Integer,   // long
    Decimal,   // decimal, or string when the value has more digits than System.Decimal holds
    Float,     // double
    Text,      // string
    Date,      // DateOnly
    Time,      // TimeOnly
    Timestamp, // DateTime (unspecified kind)
    Binary,    // byte[]
    Unknown,   // always null
};

// Mirrors firestudio::core::StatementType: what kind of statement ran, as Firebird reports it.
public enum class ResultStatementType
{
    Other,
    Select,           // SELECT, a selectable procedure, EXECUTE BLOCK that returns rows.
    SelectForUpdate,  // SELECT ... FOR UPDATE (WITH LOCK comes as Select).
    Insert,           // INSERT; MERGE and UPDATE OR INSERT come as one of these three as well.
    Update,
    Delete,
    Ddl,              // CREATE, ALTER, RECREATE, DROP, COMMENT, GRANT, REVOKE, ...
    ExecuteProcedure, // EXECUTE PROCEDURE, and EXECUTE BLOCK that returns no rows.
    SetGenerator,
    Savepoint,
    StartTransaction,
    Commit,
    Rollback,
};

// One column of a query result. Mirrors firestudio::core::Column.
public ref class ResultColumn sealed
{
public:
    property System::String^ Name;
    property System::String^ Field;
    property System::String^ Relation;
    property System::String^ TypeName;
    property ResultColumnKind Kind;
    property bool IsNullable;

    // Firebird's id of the character set of a CHAR, VARCHAR or text BLOB column (0 NONE, 1 OCTETS, 4 UTF8, ...).
    property int CharacterSetId;
};

// The rows of a query. Each row has one value per column; SQL NULL is null.
public ref class QueryResultData sealed
{
public:
    property System::Collections::Generic::IReadOnlyList<ResultColumn^>^ Columns;
    property System::Collections::Generic::IReadOnlyList<array<System::Object^>^>^ Rows;

    // True when more rows were available than requested.
    property bool Truncated;

    // How many rows an INSERT, UPDATE, DELETE, MERGE or UPDATE OR INSERT changed; null for every
    // other kind of statement.
    property System::Nullable<long long> RowsAffected;

    property ResultStatementType StatementType;
};

} // namespace FireStudio::Bridge
