#include <firestudio/core/dependencies.h>

#include <firestudio/core/connection.h>
#include <firestudio/core/error.h>

#include <algorithm>
#include <cstdint>
#include <map>
#include <optional>
#include <string>
#include <tuple>

namespace firestudio::core {

namespace {

// Object type codes in RDB$DEPENDENCIES (RDB$TYPES where RDB$FIELD_NAME = 'RDB$OBJECT_TYPE').
constexpr std::int64_t relation_code = 0;
constexpr std::int64_t view_code = 1;
constexpr std::int64_t trigger_code = 2;
constexpr std::int64_t computed_field_code = 3;
constexpr std::int64_t procedure_code = 5;
constexpr std::int64_t expression_index_code = 6;
constexpr std::int64_t exception_code = 7;
constexpr std::int64_t domain_code = 9;
constexpr std::int64_t index_code = 10;
constexpr std::int64_t role_code = 13;
constexpr std::int64_t generator_code = 14;
constexpr std::int64_t function_code = 15;
constexpr std::int64_t package_code = 18;
constexpr std::int64_t package_body_code = 19;

std::string text_of(const Value& value)
{
    const auto* text = std::get_if<std::string>(&value);
    return text ? *text : std::string{};
}

std::int64_t number_of(const Value& value)
{
    const auto* number = std::get_if<std::int64_t>(&value);
    return number ? *number : -1;
}

// The codes RDB$DEPENDENCIES may record an object of this type under.
std::vector<std::int64_t> codes_for(ObjectType type)
{
    switch (type)
    {
    case ObjectType::Table: return {relation_code};
    case ObjectType::View: return {view_code, relation_code};
    case ObjectType::Procedure: return {procedure_code};
    case ObjectType::Function: return {function_code};
    case ObjectType::Package: return {package_code, package_body_code};
    case ObjectType::Trigger: return {trigger_code};
    case ObjectType::Generator: return {generator_code};
    case ObjectType::Domain: return {domain_code};
    case ObjectType::Exception: return {exception_code};
    case ObjectType::Role: return {role_code};
    case ObjectType::Index: return {index_code, expression_index_code};
    }
    return {};
}

bool is_structural(DependencyKind kind) { return kind == DependencyKind::Trigger || kind == DependencyKind::Index; }

// Adds an entry, or merges it into the one already listed for the same object, kind and `via`.
// A trigger's or index's Reference entry and its Trigger or Index entry are one entry, of the
// latter kind: the body of a trigger on a table usually also refers to the table's columns.
void add(std::vector<Dependency>& list, Dependency entry, const std::string& part = {})
{
    if (!part.empty())
        entry.parts.push_back(part);

    auto it = std::find_if(list.begin(), list.end(), [&](const Dependency& listed) {
        if (listed.type != entry.type || listed.name != entry.name || listed.parent != entry.parent)
            return false;
        if (listed.kind == entry.kind && listed.via == entry.via)
            return true;
        return (listed.kind == DependencyKind::Reference && is_structural(entry.kind))
            || (entry.kind == DependencyKind::Reference && is_structural(listed.kind));
    });

    if (it == list.end())
    {
        list.push_back(std::move(entry));
        return;
    }

    if (is_structural(entry.kind))
    {
        it->kind = entry.kind;
        it->via = entry.via;
    }
    for (auto& added : entry.parts)
    {
        if (std::find(it->parts.begin(), it->parts.end(), added) == it->parts.end())
            it->parts.push_back(std::move(added));
    }
}

// Turns the names and codes RDB$DEPENDENCIES records into objects as the explorer lists them:
// CHECK constraint triggers and computed columns' internal domains become their table, packaged
// routines their package. Lookups are cached for one call of get_dependencies.
class Resolver
{
public:
    explicit Resolver(Connection& connection) : connection_(connection) {}

    // Null for things the explorer does not list (users, character sets, collations, implicit
    // domains, ...).
    std::optional<Dependency> resolve(const std::string& name, std::int64_t code, const std::string& package = {})
    {
        if (!package.empty() && (code == procedure_code || code == function_code))
            return Dependency{ObjectType::Package, package, {}, DependencyKind::Reference, {}, {name}};

        switch (code)
        {
        case relation_code:
        case view_code: return object(relation_type(name), name);
        case trigger_code: return trigger(name);
        case computed_field_code: return computed_column(name);
        case procedure_code: return object(ObjectType::Procedure, name);
        case function_code: return object(ObjectType::Function, name);
        case package_code:
        case package_body_code: return object(ObjectType::Package, name);
        case index_code:
        case expression_index_code: return Dependency{ObjectType::Index, name, index_table(name)};
        case exception_code: return object(ObjectType::Exception, name);
        case domain_code:
            // RDB$n domains are a column's or parameter's own type, not something to show.
            if (name.rfind("RDB$", 0) == 0)
                return std::nullopt;
            return object(ObjectType::Domain, name);
        case role_code: return object(ObjectType::Role, name);
        case generator_code: return object(ObjectType::Generator, name);
        default: return std::nullopt;
        }
    }

    ObjectType relation_type(const std::string& name)
    {
        auto [it, added] = views_.try_emplace(name, false);
        if (added)
        {
            it->second = !connection_
                               .execute("select 1 from rdb$relations where rdb$relation_name = ? and rdb$view_blr is not null",
                                   {name})
                               .rows.empty();
        }
        return it->second ? ObjectType::View : ObjectType::Table;
    }

    std::string index_table(const std::string& name)
    {
        const auto result = connection_.execute("select rdb$relation_name from rdb$indices where rdb$index_name = ?", {name});
        return result.rows.empty() ? std::string{} : text_of(result.rows[0][0]);
    }

private:
    static Dependency object(ObjectType type, const std::string& name) { return Dependency{type, name}; }

    // A CHECK constraint is enforced by triggers named CHECK_n; they stand for the constraint.
    std::optional<Dependency> trigger(const std::string& name)
    {
        const auto check = connection_.execute(R"(
            select rc.rdb$relation_name, rc.rdb$constraint_name
            from rdb$check_constraints cc
            join rdb$relation_constraints rc on rc.rdb$constraint_name = cc.rdb$constraint_name
            where cc.rdb$trigger_name = ? and rc.rdb$constraint_type = 'CHECK')",
            {name});
        if (!check.rows.empty())
        {
            const auto table = text_of(check.rows[0][0]);
            return Dependency{relation_type(table), table, {}, DependencyKind::CheckConstraint, text_of(check.rows[0][1])};
        }

        const auto owner = connection_.execute("select rdb$relation_name from rdb$triggers where rdb$trigger_name = ?", {name});
        return Dependency{ObjectType::Trigger, name, owner.rows.empty() ? std::string{} : text_of(owner.rows[0][0])};
    }

    // A computed column's expression is recorded under its internal RDB$n domain.
    std::optional<Dependency> computed_column(const std::string& domain)
    {
        const auto column = connection_.execute(
            "select rdb$relation_name, rdb$field_name from rdb$relation_fields where rdb$field_source = ?", {domain});
        if (column.rows.empty())
            return std::nullopt;
        const auto table = text_of(column.rows[0][0]);
        return Dependency{relation_type(table), table, {}, DependencyKind::ComputedColumn, text_of(column.rows[0][1])};
    }

    Connection& connection_;
    std::map<std::string, bool> views_;
};

// The names and codes the object is recorded under as a dependent, with the kind and `via` each
// stands for: a table also through its CHECK constraints' triggers and its computed columns.
std::vector<std::tuple<std::string, std::int64_t, DependencyKind, std::string>> dependent_identities(
    Connection& connection, ObjectType type, const std::string& name)
{
    std::vector<std::tuple<std::string, std::int64_t, DependencyKind, std::string>> identities;
    if (type == ObjectType::View)
    {
        identities.emplace_back(name, view_code, DependencyKind::Reference, std::string{});
        return identities;
    }
    for (const auto code : codes_for(type))
        identities.emplace_back(name, code, DependencyKind::Reference, std::string{});
    if (type != ObjectType::Table)
        return identities;

    const auto checks = connection.execute(R"(
        select cc.rdb$trigger_name, rc.rdb$constraint_name
        from rdb$relation_constraints rc
        join rdb$check_constraints cc on cc.rdb$constraint_name = rc.rdb$constraint_name
        where rc.rdb$relation_name = ? and rc.rdb$constraint_type = 'CHECK')",
        {name});
    for (const auto& row : checks.rows)
        identities.emplace_back(text_of(row[0]), trigger_code, DependencyKind::CheckConstraint, text_of(row[1]));

    const auto computed = connection.execute(R"(
        select rf.rdb$field_source, rf.rdb$field_name
        from rdb$relation_fields rf
        join rdb$fields f on f.rdb$field_name = rf.rdb$field_source
        where rf.rdb$relation_name = ? and f.rdb$computed_blr is not null)",
        {name});
    for (const auto& row : computed.rows)
        identities.emplace_back(text_of(row[0]), computed_field_code, DependencyKind::ComputedColumn, text_of(row[1]));

    return identities;
}

void read_uses(Connection& connection, Resolver& resolver, ObjectType type, const std::string& name, std::vector<Dependency>& uses)
{
    for (const auto& [dependent, code, kind, via] : dependent_identities(connection, type, name))
    {
        const auto rows = connection.execute(R"(
            select rdb$depended_on_name, rdb$depended_on_type, rdb$field_name, rdb$package_name
            from rdb$dependencies
            where rdb$dependent_name = ? and rdb$dependent_type = ?
            order by rdb$depended_on_name, rdb$field_name)",
            {dependent, std::to_string(code)});
        for (const auto& row : rows.rows)
        {
            auto entry = resolver.resolve(text_of(row[0]), number_of(row[1]), text_of(row[3]));
            if (!entry)
                continue;
            entry->kind = kind;
            entry->via = via;
            add(uses, std::move(*entry), text_of(row[2]));
        }
    }

    if (type == ObjectType::Table)
    {
        const auto foreign_keys = connection.execute(R"(
            select rc.rdb$constraint_name, target.rdb$relation_name, target_seg.rdb$field_name
            from rdb$relation_constraints rc
            join rdb$ref_constraints ref on ref.rdb$constraint_name = rc.rdb$constraint_name
            join rdb$relation_constraints target on target.rdb$constraint_name = ref.rdb$const_name_uq
            join rdb$index_segments target_seg on target_seg.rdb$index_name = target.rdb$index_name
            where rc.rdb$relation_name = ? and rc.rdb$constraint_type = 'FOREIGN KEY'
            order by rc.rdb$constraint_name, target_seg.rdb$field_position)",
            {name});
        for (const auto& row : foreign_keys.rows)
            add(uses, Dependency{ObjectType::Table, text_of(row[1]), {}, DependencyKind::ForeignKey, text_of(row[0])}, text_of(row[2]));

        const auto domains = connection.execute(R"(
            select rdb$field_name, rdb$field_source
            from rdb$relation_fields
            where rdb$relation_name = ? and rdb$field_source not starting with 'RDB$'
            order by rdb$field_position)",
            {name});
        for (const auto& row : domains.rows)
            add(uses, Dependency{ObjectType::Domain, text_of(row[1]), {}, DependencyKind::Column, text_of(row[0])});
    }
    else if (type == ObjectType::Trigger)
    {
        const auto owner = connection.execute("select rdb$relation_name from rdb$triggers where rdb$trigger_name = ?", {name});
        if (!owner.rows.empty() && !text_of(owner.rows[0][0]).empty())
        {
            const auto table = text_of(owner.rows[0][0]);
            add(uses, Dependency{resolver.relation_type(table), table, {}, DependencyKind::Trigger});
        }
    }
    else if (type == ObjectType::Index)
    {
        const auto table = resolver.index_table(name);
        if (!table.empty())
        {
            Dependency entry{resolver.relation_type(table), table, {}, DependencyKind::Index};
            const auto segments = connection.execute(
                "select rdb$field_name from rdb$index_segments where rdb$index_name = ? order by rdb$field_position", {name});
            for (const auto& row : segments.rows)
                entry.parts.push_back(text_of(row[0]));
            add(uses, std::move(entry));
        }
    }
}

void read_used_by(Connection& connection, Resolver& resolver, ObjectType type, const std::string& name, std::vector<Dependency>& used_by)
{
    const auto add_dependents = [&](const QueryResult& rows, bool member_is_part) {
        for (const auto& row : rows.rows)
        {
            auto entry = resolver.resolve(text_of(row[0]), number_of(row[1]));
            if (entry)
                add(used_by, std::move(*entry), member_is_part ? text_of(row[3]) : text_of(row[2]));
        }
    };

    if (type == ObjectType::Package)
    {
        // Calls to its routines are recorded under the routine's name, with the package's.
        add_dependents(connection.execute(R"(
            select rdb$dependent_name, rdb$dependent_type, rdb$field_name, rdb$depended_on_name
            from rdb$dependencies
            where rdb$package_name = ?
            order by rdb$dependent_name, rdb$depended_on_name)",
                           {name}),
            true);
    }
    for (const auto code : codes_for(type))
    {
        add_dependents(connection.execute(R"(
            select rdb$dependent_name, rdb$dependent_type, rdb$field_name, rdb$depended_on_name
            from rdb$dependencies
            where rdb$depended_on_name = ? and rdb$depended_on_type = ? and rdb$package_name is null
            order by rdb$dependent_name, rdb$field_name)",
                           {name, std::to_string(code)}),
            false);
    }

    if (type == ObjectType::Table || type == ObjectType::View)
    {
        const auto triggers = connection.execute(R"(
            select rdb$trigger_name from rdb$triggers
            where rdb$relation_name = ? and coalesce(rdb$system_flag, 0) = 0
            order by rdb$trigger_name)",
            {name});
        for (const auto& row : triggers.rows)
            add(used_by, Dependency{ObjectType::Trigger, text_of(row[0]), name, DependencyKind::Trigger});
    }

    if (type == ObjectType::Table)
    {
        const auto indices = connection.execute(R"(
            select i.rdb$index_name, seg.rdb$field_name
            from rdb$indices i
            left join rdb$index_segments seg on seg.rdb$index_name = i.rdb$index_name
            where i.rdb$relation_name = ?
            order by i.rdb$index_name, seg.rdb$field_position)",
            {name});
        for (const auto& row : indices.rows)
            add(used_by, Dependency{ObjectType::Index, text_of(row[0]), name, DependencyKind::Index}, text_of(row[1]));

        const auto foreign_keys = connection.execute(R"(
            select rc.rdb$constraint_name, rc.rdb$relation_name, target_seg.rdb$field_name
            from rdb$relation_constraints target
            join rdb$ref_constraints ref on ref.rdb$const_name_uq = target.rdb$constraint_name
            join rdb$relation_constraints rc on rc.rdb$constraint_name = ref.rdb$constraint_name
            join rdb$index_segments target_seg on target_seg.rdb$index_name = target.rdb$index_name
            where target.rdb$relation_name = ?
            order by rc.rdb$constraint_name, target_seg.rdb$field_position)",
            {name});
        for (const auto& row : foreign_keys.rows)
            add(used_by, Dependency{ObjectType::Table, text_of(row[1]), {}, DependencyKind::ForeignKey, text_of(row[0])}, text_of(row[2]));
    }
    else if (type == ObjectType::Domain)
    {
        const auto columns = connection.execute(R"(
            select rf.rdb$relation_name, rf.rdb$field_name
            from rdb$relation_fields rf
            join rdb$relations r on r.rdb$relation_name = rf.rdb$relation_name
            where rf.rdb$field_source = ? and r.rdb$view_blr is null
            order by rf.rdb$relation_name, rf.rdb$field_position)",
            {name});
        for (const auto& row : columns.rows)
            add(used_by, Dependency{ObjectType::Table, text_of(row[0]), {}, DependencyKind::Column, text_of(row[1])});
    }
}

// Drops what is part of the object itself (its own CHECK constraints and computed columns, a
// package body's use of its header) and sorts the rest. A table's foreign key to itself stays.
void finish(std::vector<Dependency>& list, ObjectType type, const std::string& name)
{
    std::erase_if(list, [&](const Dependency& entry) {
        return entry.type == type && entry.name == name && entry.kind != DependencyKind::ForeignKey;
    });
    std::stable_sort(list.begin(), list.end(), [](const Dependency& a, const Dependency& b) {
        return std::tie(a.type, a.name, a.parent, a.kind, a.via) < std::tie(b.type, b.name, b.parent, b.kind, b.via);
    });
}

} // namespace

Dependencies get_dependencies(Connection& connection, ObjectType type, std::string_view name)
{
    const std::string object(name);
    Resolver resolver(connection);

    Dependencies dependencies;
    read_uses(connection, resolver, type, object, dependencies.uses);
    read_used_by(connection, resolver, type, object, dependencies.used_by);
    finish(dependencies.uses, type, object);
    finish(dependencies.used_by, type, object);
    return dependencies;
}

} // namespace firestudio::core
