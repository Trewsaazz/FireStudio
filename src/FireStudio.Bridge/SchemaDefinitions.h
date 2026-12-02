#pragma once

namespace FireStudio::Bridge {

// Object definitions, mirroring firestudio/core/schema.h. Types are SQL text ("VARCHAR(60)",
// "NUMERIC(12,2)", plus " CHARACTER SET x" when not the database default); expressions are source
// text without their keyword and outer parentheses ("0", not "DEFAULT 0"). Strings are never null.

// Mirrors firestudio::core::ColumnDefinition.
public ref class ColumnDefinition sealed
{
public:
    property System::String^ Name;

    // The column's type; for a column based on a domain, the domain's type.
    property System::String^ DataType;

    // The user domain it was declared with; empty for a plain type.
    property System::String^ Domain;

    // Explicit COLLATE; empty for the character set's default.
    property System::String^ Collation;

    // NOT NULL on the column itself.
    property bool NotNull;

    // The column's own DEFAULT; empty if none.
    property System::String^ DefaultValue;

    // COMPUTED BY expression; empty for stored columns.
    property System::String^ ComputedBy;

    property bool Identity;
    property System::String^ Description;
};

// Mirrors firestudio::core::CheckConstraint.
public ref class CheckConstraint sealed
{
public:
    property System::String^ Name;

    // Without CHECK and its outer parentheses: "qty > 0".
    property System::String^ Condition;
};

// Mirrors firestudio::core::UniqueConstraint.
public ref class UniqueConstraint sealed
{
public:
    property System::String^ Name;
    property System::Collections::Generic::IReadOnlyList<System::String^>^ Columns;
};

// Mirrors firestudio::core::ForeignKeyConstraint.
public ref class ForeignKeyConstraint sealed
{
public:
    property System::String^ Name;
    property System::Collections::Generic::IReadOnlyList<System::String^>^ Columns;
    property System::String^ ReferencedTable;

    // Matching Columns one to one.
    property System::Collections::Generic::IReadOnlyList<System::String^>^ ReferencedColumns;

    // "NO ACTION", "CASCADE", "SET NULL" or "SET DEFAULT".
    property System::String^ OnUpdate;
    property System::String^ OnDelete;
};

// Mirrors firestudio::core::TableDefinition.
public ref class TableDefinition sealed
{
public:
    property System::String^ Name;
    property System::String^ Description;

    // In position order.
    property System::Collections::Generic::IReadOnlyList<ColumnDefinition^>^ Columns;

    // The PRIMARY KEY constraint and its columns in key order; empty if none.
    property System::String^ PrimaryKeyName;
    property System::Collections::Generic::IReadOnlyList<System::String^>^ PrimaryKey;

    // The other constraints, each list in name order.
    property System::Collections::Generic::IReadOnlyList<CheckConstraint^>^ Checks;
    property System::Collections::Generic::IReadOnlyList<UniqueConstraint^>^ UniqueKeys;
    property System::Collections::Generic::IReadOnlyList<ForeignKeyConstraint^>^ ForeignKeys;
};

// Mirrors firestudio::core::ViewDefinition.
public ref class ViewDefinition sealed
{
public:
    property System::String^ Name;
    property System::String^ Description;

    // The SELECT the view was created with.
    property System::String^ Source;

    property System::Collections::Generic::IReadOnlyList<System::String^>^ Columns;
};

// Mirrors firestudio::core::IndexDefinition.
public ref class IndexDefinition sealed
{
public:
    property System::String^ Name;
    property System::String^ Table;
    property System::String^ Description;

    // Indexed columns in order; empty for an expression index.
    property System::Collections::Generic::IReadOnlyList<System::String^>^ Columns;

    // COMPUTED BY expression; empty for a column index.
    property System::String^ Expression;

    property bool Unique;
    property bool Descending;
    property bool Active;

    // "PRIMARY KEY", "FOREIGN KEY" or "UNIQUE" if the index enforces a constraint; empty otherwise.
    property System::String^ ConstraintType;
};

// Mirrors firestudio::core::DomainDefinition.
public ref class DomainDefinition sealed
{
public:
    property System::String^ Name;
    property System::String^ Description;
    property System::String^ DataType;
    property System::String^ Collation;
    property bool NotNull;
    property System::String^ DefaultValue;

    // CHECK condition in terms of VALUE; empty if none.
    property System::String^ Check;
};

// Mirrors firestudio::core::ExceptionDefinition.
public ref class ExceptionDefinition sealed
{
public:
    property System::String^ Name;
    property System::String^ Description;
    property System::String^ Message;
};

// Mirrors firestudio::core::GeneratorDefinition.
public ref class GeneratorDefinition sealed
{
public:
    property System::String^ Name;
    property System::String^ Description;

    // What GEN_ID(name, 0) returns now.
    property long long CurrentValue;

    property long long InitialValue;
    property long long Increment;
};

} // namespace FireStudio::Bridge
