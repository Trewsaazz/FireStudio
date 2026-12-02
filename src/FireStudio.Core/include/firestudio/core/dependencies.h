#pragma once

#include <firestudio/core/metadata.h>

#include <string>
#include <string_view>
#include <vector>

namespace firestudio::core {

class Connection;

// How one object depends on another. Read from the dependent's side ("A uses B"); the same kind
// describes the other side ("B is used by A").
enum class DependencyKind
{
    // A's code or definition refers to B: a view's SELECT, a routine's body, parameters and
    // variables declared with a domain, an expression index, a trigger's body.
    Reference,

    // Table A's foreign key `via` references table B.
    ForeignKey,

    // Table A's column `via` is based on domain B.
    Column,

    // Table A's CHECK constraint `via` refers to B.
    CheckConstraint,

    // Table A's computed column `via` refers to B.
    ComputedColumn,

    // A is a trigger on table or view B.
    Trigger,

    // A is an index on table B.
    Index,
};

// One object on the other side of a dependency.
struct Dependency
{
    ObjectType type = ObjectType::Table;
    std::string name;

    // The table or view a trigger or index belongs to; empty otherwise.
    std::string parent;

    DependencyKind kind = DependencyKind::Reference;

    // The constraint or column the dependency goes through, for ForeignKey, Column,
    // CheckConstraint and ComputedColumn; empty otherwise.
    std::string via;

    // The parts of the depended-on object involved: the columns of a table or view that are used
    // (for a foreign key, the referenced columns; for an index, its columns), or the routines of a
    // package that are called. Empty when the object is used as a whole.
    std::vector<std::string> parts;
};

struct Dependencies
{
    // What the object depends on.
    std::vector<Dependency> uses;

    // What depends on the object.
    std::vector<Dependency> used_by;
};

// Reads both sides of an object's dependencies: from RDB$DEPENDENCIES, plus what Firebird keeps
// elsewhere (foreign keys, columns based on a domain, a table's triggers and indices). Objects are
// listed once per kind and `via`, ordered by type, then name; an object's own CHECK constraints and
// computed columns are not listed as depending on it. Throws Error(Database) on failure.
[[nodiscard]] Dependencies get_dependencies(Connection& connection, ObjectType type, std::string_view name);

} // namespace firestudio::core
