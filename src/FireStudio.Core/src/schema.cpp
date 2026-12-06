#include <firestudio/core/schema.h>

#include <firestudio/core/connection.h>
#include <firestudio/core/error.h>

#include <algorithm>
#include <cctype>
#include <optional>
#include <string>

namespace firestudio::core {

namespace {

std::string text_of(const Value& value)
{
    const auto* text = std::get_if<std::string>(&value);
    return text ? *text : std::string{};
}

std::optional<std::int64_t> number_of(const Value& value)
{
    const auto* number = std::get_if<std::int64_t>(&value);
    return number ? std::optional(*number) : std::nullopt;
}

bool is_set(const Value& value)
{
    return number_of(value).value_or(0) != 0;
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

bool equals_ignoring_case(std::string_view a, std::string_view b)
{
    if (a.size() != b.size())
        return false;
    for (std::size_t i = 0; i < a.size(); ++i)
    {
        if (std::toupper(static_cast<unsigned char>(a[i])) != std::toupper(static_cast<unsigned char>(b[i])))
            return false;
    }
    return true;
}

// Removes a leading keyword ("DEFAULT", "CHECK", ...) if the text starts with it as a whole word.
std::string strip_keyword(std::string_view text, std::string_view keyword)
{
    auto trimmed = trim(text);
    if (trimmed.size() < keyword.size() || !equals_ignoring_case(std::string_view(trimmed).substr(0, keyword.size()), keyword))
        return trimmed;
    if (trimmed.size() > keyword.size()
        && (std::isalnum(static_cast<unsigned char>(trimmed[keyword.size()])) != 0 || trimmed[keyword.size()] == '_'
            || trimmed[keyword.size()] == '$'))
        return trimmed;
    return trim(std::string_view(trimmed).substr(keyword.size()));
}

// Removes parentheses around the whole expression: "(a + b)" -> "a + b", but "(a) + (b)" stays.
// Parentheses inside string literals and quoted names are ignored.
std::string strip_parentheses(std::string_view text)
{
    auto result = trim(text);
    while (result.size() >= 2 && result.front() == '(' && result.back() == ')')
    {
        int depth = 0;
        char quote = 0;
        bool wraps_all = true;
        for (std::size_t i = 0; i < result.size(); ++i)
        {
            const char c = result[i];
            if (quote != 0)
            {
                if (c == quote)
                    quote = 0; // A doubled quote simply closes and reopens.
                continue;
            }
            if (c == '\'' || c == '"')
                quote = c;
            else if (c == '(')
                ++depth;
            else if (c == ')' && --depth == 0 && i + 1 < result.size())
            {
                wraps_all = false;
                break;
            }
        }
        if (!wraps_all || depth != 0)
            break;
        result = trim(std::string_view(result).substr(1, result.size() - 2));
    }
    return result;
}

// "COMPUTED BY (a + b)" or "(a + b)" -> "a + b".
std::string computed_expression(std::string_view source)
{
    const auto trimmed = trim(source);
    const auto without_computed = strip_keyword(trimmed, "COMPUTED");
    return strip_parentheses(without_computed == trimmed ? trimmed : strip_keyword(without_computed, "BY"));
}

std::string quote_identifier(std::string_view name)
{
    std::string quoted = "\"";
    for (const char c : name)
    {
        quoted += c;
        if (c == '"')
            quoted += '"';
    }
    quoted += '"';
    return quoted;
}

// The RDB$FIELDS columns that describe a type, in the order the queries below select them.
struct FieldType
{
    std::int64_t type = 0;
    std::int64_t sub_type = 0;
    std::int64_t length = 0;
    std::int64_t precision = 0;
    std::int64_t scale = 0;
    std::optional<std::int64_t> character_length;
    std::string character_set;
    std::string collation;
    std::string default_collation;

    // Reads 9 columns starting at `first`: type, sub type, length, precision, scale, character
    // length, character set name, collation name, the character set's default collation name.
    static FieldType read(const std::vector<Value>& row, std::size_t first)
    {
        FieldType field;
        field.type = number_of(row[first]).value_or(0);
        field.sub_type = number_of(row[first + 1]).value_or(0);
        field.length = number_of(row[first + 2]).value_or(0);
        field.precision = number_of(row[first + 3]).value_or(0);
        field.scale = number_of(row[first + 4]).value_or(0);
        field.character_length = number_of(row[first + 5]);
        field.character_set = text_of(row[first + 6]);
        field.collation = text_of(row[first + 7]);
        field.default_collation = text_of(row[first + 8]);
        return field;
    }

    bool is_text() const { return type == 14 || type == 37 || type == 40 || (type == 261 && sub_type == 1); }

    // COLLATE to write, if it is not the character set's default.
    std::string explicit_collation() const
    {
        if (!is_text() || collation.empty() || collation == default_collation)
            return {};
        return collation;
    }

    std::string sql(const std::string& database_charset) const
    {
        std::string text = base_sql();
        if (is_text() && !character_set.empty() && character_set != database_charset)
            text += " CHARACTER SET " + character_set;
        return text;
    }

private:
    std::string base_sql() const
    {
        // Exact numerics are stored as integers with a scale; sub type 1/2 means NUMERIC/DECIMAL.
        if (type == 7 || type == 8 || type == 16 || type == 26)
        {
            if (sub_type == 1 || sub_type == 2 || scale < 0)
            {
                const auto default_precision = type == 7 ? 4 : type == 8 ? 9 : type == 16 ? 18 : 38;
                const auto digits = precision > 0 ? precision : default_precision;
                std::string text = sub_type == 2 ? "DECIMAL(" : "NUMERIC(";
                text += std::to_string(digits);
                if (scale != 0)
                    text += "," + std::to_string(-scale);
                return text + ")";
            }
        }

        switch (type)
        {
        case 7: return "SMALLINT";
        case 8: return "INTEGER";
        case 10: return "FLOAT";
        case 12: return "DATE";
        case 13: return "TIME";
        case 14: return "CHAR(" + std::to_string(character_length.value_or(length)) + ")";
        case 16: return "BIGINT";
        case 23: return "BOOLEAN";
        case 24: return "DECFLOAT(16)";
        case 25: return "DECFLOAT(34)";
        case 26: return "INT128";
        case 27: return "DOUBLE PRECISION";
        case 28: return "TIME WITH TIME ZONE";
        case 29: return "TIMESTAMP WITH TIME ZONE";
        case 35: return "TIMESTAMP";
        case 37: return "VARCHAR(" + std::to_string(character_length.value_or(length)) + ")";
        case 40: return "CSTRING(" + std::to_string(length) + ")";
        case 261:
            if (sub_type == 0)
                return "BLOB SUB_TYPE BINARY";
            if (sub_type == 1)
                return "BLOB SUB_TYPE TEXT";
            return "BLOB SUB_TYPE " + std::to_string(sub_type);
        default: return "UNKNOWN";
        }
    }
};

// The type columns FieldType::read expects, for RDB$FIELDS aliased as f and a collation id.
// Joins need: cs (RDB$CHARACTER_SETS) and coll (RDB$COLLATIONS).
constexpr auto field_type_columns = R"(
    f.rdb$field_type, f.rdb$field_sub_type, f.rdb$field_length, f.rdb$field_precision, f.rdb$field_scale,
    f.rdb$character_length, cs.rdb$character_set_name, coll.rdb$collation_name, cs.rdb$default_collate_name)";

std::string database_charset(Connection& connection)
{
    const auto result = connection.execute("select coalesce(rdb$character_set_name, 'NONE') from rdb$database");
    return result.rows.empty() ? std::string("NONE") : text_of(result.rows[0][0]);
}

[[noreturn]] void throw_not_found(std::string_view kind, std::string_view name)
{
    throw Error(ErrorKind::Database, std::string(kind) + " " + quote_identifier(name) + " does not exist.");
}

// RDB$REF_CONSTRAINTS keeps NO ACTION as RESTRICT; DDL writes it as NO ACTION.
std::string referential_action(const Value& value)
{
    auto action = trim(text_of(value));
    return action.empty() || action == "RESTRICT" ? std::string("NO ACTION") : action;
}

// Reads the CHECK, UNIQUE and FOREIGN KEY constraints of a table into it.
void read_constraints(Connection& connection, TableDefinition& table)
{
    // Each CHECK is enforced by a before-insert (type 1) and a before-update (type 3) trigger with
    // the same source; the insert one is enough.
    const auto checks = connection.execute(R"(
        select rc.rdb$constraint_name, t.rdb$trigger_source
        from rdb$relation_constraints rc
        join rdb$check_constraints cc on cc.rdb$constraint_name = rc.rdb$constraint_name
        join rdb$triggers t on t.rdb$trigger_name = cc.rdb$trigger_name
        where rc.rdb$relation_name = ? and rc.rdb$constraint_type = 'CHECK' and t.rdb$trigger_type = 1
        order by rc.rdb$constraint_name)",
        {table.name});
    for (const auto& row : checks.rows)
        table.checks.push_back({text_of(row[0]), strip_parentheses(strip_keyword(text_of(row[1]), "CHECK"))});

    const auto unique_keys = connection.execute(R"(
        select rc.rdb$constraint_name, seg.rdb$field_name
        from rdb$relation_constraints rc
        join rdb$index_segments seg on seg.rdb$index_name = rc.rdb$index_name
        where rc.rdb$relation_name = ? and rc.rdb$constraint_type = 'UNIQUE'
        order by rc.rdb$constraint_name, seg.rdb$field_position)",
        {table.name});
    for (const auto& row : unique_keys.rows)
    {
        const auto name = text_of(row[0]);
        if (table.unique_keys.empty() || table.unique_keys.back().name != name)
            table.unique_keys.push_back({name, {}});
        table.unique_keys.back().columns.push_back(text_of(row[1]));
    }

    // The referenced columns are those of the PRIMARY KEY or UNIQUE constraint the foreign key
    // points at, segment by segment.
    const auto foreign_keys = connection.execute(R"(
        select rc.rdb$constraint_name, seg.rdb$field_name, target.rdb$relation_name, target_seg.rdb$field_name,
               ref.rdb$update_rule, ref.rdb$delete_rule
        from rdb$relation_constraints rc
        join rdb$ref_constraints ref on ref.rdb$constraint_name = rc.rdb$constraint_name
        join rdb$relation_constraints target on target.rdb$constraint_name = ref.rdb$const_name_uq
        join rdb$index_segments seg on seg.rdb$index_name = rc.rdb$index_name
        join rdb$index_segments target_seg on target_seg.rdb$index_name = target.rdb$index_name
            and target_seg.rdb$field_position = seg.rdb$field_position
        where rc.rdb$relation_name = ? and rc.rdb$constraint_type = 'FOREIGN KEY'
        order by rc.rdb$constraint_name, seg.rdb$field_position)",
        {table.name});
    for (const auto& row : foreign_keys.rows)
    {
        const auto name = text_of(row[0]);
        if (table.foreign_keys.empty() || table.foreign_keys.back().name != name)
        {
            ForeignKeyConstraint key;
            key.name = name;
            key.referenced_table = text_of(row[2]);
            key.on_update = referential_action(row[4]);
            key.on_delete = referential_action(row[5]);
            table.foreign_keys.push_back(std::move(key));
        }
        table.foreign_keys.back().columns.push_back(text_of(row[1]));
        table.foreign_keys.back().referenced_columns.push_back(text_of(row[3]));
    }
}

} // namespace

TableDefinition describe_table(Connection& connection, std::string_view name)
{
    const auto relation = connection.execute(
        "select rdb$description from rdb$relations where rdb$relation_name = ? and rdb$view_blr is null",
        {std::string(name)});
    if (relation.rows.empty())
        throw_not_found("Table", name);

    TableDefinition table;
    table.name = name;
    table.description = text_of(relation.rows[0][0]);

    const auto charset = database_charset(connection);

    // A column declared with a plain type gets an implicit RDB$nnn domain; any other is a user
    // domain. The column's own collation overrides the domain's.
    const auto columns = connection.execute(std::string(R"(
        select rf.rdb$field_name, rf.rdb$field_source, rf.rdb$null_flag, rf.rdb$default_source,
               f.rdb$computed_source, rf.rdb$identity_type, rf.rdb$description,)") + field_type_columns + R"(
        from rdb$relation_fields rf
        join rdb$fields f on f.rdb$field_name = rf.rdb$field_source
        left join rdb$character_sets cs on cs.rdb$character_set_id = f.rdb$character_set_id
        left join rdb$collations coll on coll.rdb$character_set_id = f.rdb$character_set_id
            and coll.rdb$collation_id = iif(rf.rdb$field_source starting with 'RDB$',
                coalesce(rf.rdb$collation_id, f.rdb$collation_id), rf.rdb$collation_id)
        where rf.rdb$relation_name = ?
        order by rf.rdb$field_position)",
        {std::string(name)});

    for (const auto& row : columns.rows)
    {
        const auto type = FieldType::read(row, 7);
        const auto source = text_of(row[1]);

        ColumnDefinition column;
        column.name = text_of(row[0]);
        column.domain = source.rfind("RDB$", 0) == 0 ? std::string{} : source;
        column.data_type = type.sql(charset);
        column.collation = type.explicit_collation();
        column.not_null = is_set(row[2]);
        column.default_value = strip_keyword(text_of(row[3]), "DEFAULT");
        column.computed_by = computed_expression(text_of(row[4]));
        column.identity = number_of(row[5]).has_value();
        column.description = text_of(row[6]);
        table.columns.push_back(std::move(column));
    }

    const auto key = connection.execute(R"(
        select con.rdb$constraint_name, seg.rdb$field_name
        from rdb$relation_constraints con
        join rdb$index_segments seg on seg.rdb$index_name = con.rdb$index_name
        where con.rdb$relation_name = ? and con.rdb$constraint_type = 'PRIMARY KEY'
        order by seg.rdb$field_position)",
        {std::string(name)});
    for (const auto& row : key.rows)
    {
        table.primary_key_name = text_of(row[0]);
        table.primary_key.push_back(text_of(row[1]));
    }

    read_constraints(connection, table);
    return table;
}

ViewDefinition describe_view(Connection& connection, std::string_view name)
{
    const auto relation = connection.execute(
        "select rdb$view_source, rdb$description from rdb$relations where rdb$relation_name = ? and rdb$view_blr is not null",
        {std::string(name)});
    if (relation.rows.empty())
        throw_not_found("View", name);

    ViewDefinition view;
    view.name = name;
    view.source = trim(text_of(relation.rows[0][0]));
    view.description = text_of(relation.rows[0][1]);

    const auto columns = connection.execute(
        "select rdb$field_name from rdb$relation_fields where rdb$relation_name = ? order by rdb$field_position",
        {std::string(name)});
    for (const auto& row : columns.rows)
        view.columns.push_back(text_of(row[0]));

    return view;
}

SchemaOutline get_schema_outline(Connection& connection)
{
    const auto charset = database_charset(connection);
    SchemaOutline outline;

    // The type columns FieldType::read expects, from f (RDB$FIELDS) or, for a legacy UDF's
    // argument that has no field source, from the argument row a. Collations are not needed.
    const auto type_columns = [](bool with_argument) {
        if (!with_argument)
            return std::string(R"(
                f.rdb$field_type, f.rdb$field_sub_type, f.rdb$field_length, f.rdb$field_precision, f.rdb$field_scale,
                f.rdb$character_length, cs.rdb$character_set_name, cast(null as varchar(63)), cast(null as varchar(63)))");
        return std::string(R"(
                coalesce(f.rdb$field_type, a.rdb$field_type), coalesce(f.rdb$field_sub_type, a.rdb$field_sub_type),
                coalesce(f.rdb$field_length, a.rdb$field_length), coalesce(f.rdb$field_precision, a.rdb$field_precision),
                coalesce(f.rdb$field_scale, a.rdb$field_scale), coalesce(f.rdb$character_length, a.rdb$character_length),
                cs.rdb$character_set_name, cast(null as varchar(63)), cast(null as varchar(63)))");
    };

    const auto relations = connection.execute(R"(
        select r.rdb$relation_name, iif(r.rdb$view_blr is null, 0, 1), coalesce(r.rdb$system_flag, 0),
               rf.rdb$field_name,)" + type_columns(false) + R"(
        from rdb$relations r
        left join rdb$relation_fields rf on rf.rdb$relation_name = r.rdb$relation_name
        left join rdb$fields f on f.rdb$field_name = rf.rdb$field_source
        left join rdb$character_sets cs on cs.rdb$character_set_id = f.rdb$character_set_id
        order by r.rdb$relation_name, rf.rdb$field_position)");
    for (const auto& row : relations.rows)
    {
        auto name = text_of(row[0]);
        if (outline.relations.empty() || outline.relations.back().name != name)
        {
            OutlineRelation relation;
            relation.name = std::move(name);
            relation.is_view = is_set(row[1]);
            relation.is_system = is_set(row[2]);
            outline.relations.push_back(std::move(relation));
        }
        if (is_null(row[3]))
            continue;
        outline.relations.back().columns.push_back({text_of(row[3]), FieldType::read(row, 4).sql(charset)});
    }

    // Procedure types: 1 selectable, 2 executable (null before Firebird 2.1 kept no type).
    // Parameter type 0 is an input, 1 an output.
    const auto procedures = connection.execute(R"(
        select p.rdb$package_name, p.rdb$procedure_name, coalesce(p.rdb$system_flag, 0),
               iif(p.rdb$procedure_type = 1, 1, 0), a.rdb$parameter_name, a.rdb$parameter_type,)" + type_columns(false) + R"(
        from rdb$procedures p
        left join rdb$procedure_parameters a on a.rdb$procedure_name = p.rdb$procedure_name
            and a.rdb$package_name is not distinct from p.rdb$package_name
        left join rdb$fields f on f.rdb$field_name = a.rdb$field_source
        left join rdb$character_sets cs on cs.rdb$character_set_id = f.rdb$character_set_id
        where coalesce(p.rdb$private_flag, 0) = 0
        order by p.rdb$package_name, p.rdb$procedure_name, a.rdb$parameter_type, a.rdb$parameter_number)");
    for (const auto& row : procedures.rows)
    {
        auto package = text_of(row[0]);
        auto name = text_of(row[1]);
        auto& routines = outline.routines;
        if (routines.empty() || routines.back().kind != RoutineKind::Procedure || routines.back().package != package
            || routines.back().name != name)
        {
            OutlineRoutine routine;
            routine.kind = RoutineKind::Procedure;
            routine.package = std::move(package);
            routine.name = std::move(name);
            routine.is_system = is_set(row[2]);
            routine.selectable = is_set(row[3]);
            routines.push_back(std::move(routine));
        }
        if (is_null(row[4]))
            continue;
        OutlineItem parameter{text_of(row[4]), FieldType::read(row, 6).sql(charset)};
        (is_set(row[5]) ? routines.back().outputs : routines.back().inputs).push_back(std::move(parameter));
    }

    // A function's return value is the argument at RDB$RETURN_ARGUMENT (0 for PSQL functions).
    const auto functions = connection.execute(R"(
        select fn.rdb$package_name, fn.rdb$function_name, coalesce(fn.rdb$system_flag, 0),
               a.rdb$argument_name, iif(a.rdb$argument_position = fn.rdb$return_argument, 1, 0),)" + type_columns(true) + R"(
        from rdb$functions fn
        left join rdb$function_arguments a on a.rdb$function_name = fn.rdb$function_name
            and a.rdb$package_name is not distinct from fn.rdb$package_name
        left join rdb$fields f on f.rdb$field_name = a.rdb$field_source
        left join rdb$character_sets cs on cs.rdb$character_set_id = coalesce(f.rdb$character_set_id, a.rdb$character_set_id)
        where coalesce(fn.rdb$private_flag, 0) = 0
        order by fn.rdb$package_name, fn.rdb$function_name, a.rdb$argument_position)");
    for (const auto& row : functions.rows)
    {
        auto package = text_of(row[0]);
        auto name = text_of(row[1]);
        auto& routines = outline.routines;
        if (routines.empty() || routines.back().kind != RoutineKind::Function || routines.back().package != package
            || routines.back().name != name)
        {
            OutlineRoutine routine;
            routine.kind = RoutineKind::Function;
            routine.package = std::move(package);
            routine.name = std::move(name);
            routine.is_system = is_set(row[2]);
            routines.push_back(std::move(routine));
        }
        if (is_null(row[5]))
            continue;
        auto type = FieldType::read(row, 5).sql(charset);
        if (is_set(row[4]))
            routines.back().return_type = std::move(type);
        else
            routines.back().inputs.push_back({text_of(row[3]), std::move(type)});
    }

    const auto packages = connection.execute(
        "select rdb$package_name, coalesce(rdb$system_flag, 0) from rdb$packages order by 1");
    for (const auto& row : packages.rows)
        outline.packages.push_back({text_of(row[0]), is_set(row[1])});

    // Key rows come grouped by relation, so the last relation found is usually the next one wanted.
    OutlineRelation* last = nullptr;
    const auto relation_named = [&](const std::string& name) -> OutlineRelation* {
        if (last == nullptr || last->name != name)
        {
            const auto it = std::find_if(outline.relations.begin(), outline.relations.end(),
                [&](const OutlineRelation& relation) { return relation.name == name; });
            last = it != outline.relations.end() ? &*it : nullptr;
        }
        return last;
    };

    const auto primary_keys = connection.execute(R"(
        select con.rdb$relation_name, seg.rdb$field_name
        from rdb$relation_constraints con
        join rdb$index_segments seg on seg.rdb$index_name = con.rdb$index_name
        where con.rdb$constraint_type = 'PRIMARY KEY'
        order by con.rdb$relation_name, seg.rdb$field_position)");
    for (const auto& row : primary_keys.rows)
        if (auto* relation = relation_named(text_of(row[0])))
            relation->primary_key.push_back(text_of(row[1]));

    // As in describe_table: the referenced columns are those of the key the foreign key points at,
    // segment by segment.
    const auto foreign_keys = connection.execute(R"(
        select rc.rdb$relation_name, rc.rdb$constraint_name, seg.rdb$field_name, target.rdb$relation_name,
               target_seg.rdb$field_name
        from rdb$relation_constraints rc
        join rdb$ref_constraints ref on ref.rdb$constraint_name = rc.rdb$constraint_name
        join rdb$relation_constraints target on target.rdb$constraint_name = ref.rdb$const_name_uq
        join rdb$index_segments seg on seg.rdb$index_name = rc.rdb$index_name
        join rdb$index_segments target_seg on target_seg.rdb$index_name = target.rdb$index_name
            and target_seg.rdb$field_position = seg.rdb$field_position
        where rc.rdb$constraint_type = 'FOREIGN KEY'
        order by rc.rdb$relation_name, rc.rdb$constraint_name, seg.rdb$field_position)");
    for (const auto& row : foreign_keys.rows)
    {
        auto table = text_of(row[0]);
        auto name = text_of(row[1]);
        auto& keys = outline.foreign_keys;
        if (keys.empty() || keys.back().table != table || keys.back().name != name)
        {
            OutlineForeignKey key;
            key.name = std::move(name);
            key.table = std::move(table);
            key.referenced_table = text_of(row[3]);
            keys.push_back(std::move(key));
        }
        keys.back().columns.push_back(text_of(row[2]));
        keys.back().referenced_columns.push_back(text_of(row[4]));
    }

    return outline;
}

IndexDefinition describe_index(Connection& connection, std::string_view name)
{
    const auto result = connection.execute(R"(
        select i.rdb$relation_name, i.rdb$unique_flag, i.rdb$index_type, i.rdb$index_inactive,
               i.rdb$expression_source, i.rdb$description, rc.rdb$constraint_type
        from rdb$indices i
        left join rdb$relation_constraints rc on rc.rdb$index_name = i.rdb$index_name
        where i.rdb$index_name = ?)",
        {std::string(name)});
    if (result.rows.empty())
        throw_not_found("Index", name);

    const auto& row = result.rows[0];
    IndexDefinition index;
    index.name = name;
    index.table = text_of(row[0]);
    index.unique = is_set(row[1]);
    index.descending = is_set(row[2]);
    index.active = !is_set(row[3]);
    index.expression = computed_expression(text_of(row[4]));
    index.description = text_of(row[5]);
    index.constraint_type = text_of(row[6]);

    const auto segments = connection.execute(
        "select rdb$field_name from rdb$index_segments where rdb$index_name = ? order by rdb$field_position",
        {std::string(name)});
    for (const auto& segment : segments.rows)
        index.columns.push_back(text_of(segment[0]));

    return index;
}

DomainDefinition describe_domain(Connection& connection, std::string_view name)
{
    const auto result = connection.execute(std::string(R"(
        select f.rdb$null_flag, f.rdb$default_source, f.rdb$validation_source, f.rdb$description,)") + field_type_columns + R"(
        from rdb$fields f
        left join rdb$character_sets cs on cs.rdb$character_set_id = f.rdb$character_set_id
        left join rdb$collations coll on coll.rdb$character_set_id = f.rdb$character_set_id
            and coll.rdb$collation_id = f.rdb$collation_id
        where f.rdb$field_name = ?)",
        {std::string(name)});
    if (result.rows.empty())
        throw_not_found("Domain", name);

    const auto& row = result.rows[0];
    const auto type = FieldType::read(row, 4);

    DomainDefinition domain;
    domain.name = name;
    domain.not_null = is_set(row[0]);
    domain.default_value = strip_keyword(text_of(row[1]), "DEFAULT");
    domain.check = strip_parentheses(strip_keyword(text_of(row[2]), "CHECK"));
    domain.description = text_of(row[3]);
    domain.data_type = type.sql(database_charset(connection));
    domain.collation = type.explicit_collation();
    return domain;
}

ExceptionDefinition describe_exception(Connection& connection, std::string_view name)
{
    const auto result = connection.execute(
        "select rdb$message, rdb$description from rdb$exceptions where rdb$exception_name = ?", {std::string(name)});
    if (result.rows.empty())
        throw_not_found("Exception", name);

    ExceptionDefinition exception;
    exception.name = name;
    exception.message = text_of(result.rows[0][0]);
    exception.description = text_of(result.rows[0][1]);
    return exception;
}

GeneratorDefinition describe_generator(Connection& connection, std::string_view name)
{
    const auto result = connection.execute(
        "select rdb$initial_value, rdb$generator_increment, rdb$description from rdb$generators where rdb$generator_name = ?",
        {std::string(name)});
    if (result.rows.empty())
        throw_not_found("Sequence", name);

    GeneratorDefinition generator;
    generator.name = name;
    generator.initial_value = number_of(result.rows[0][0]).value_or(0);
    generator.increment = number_of(result.rows[0][1]).value_or(1);
    generator.description = text_of(result.rows[0][2]);

    const auto value = connection.execute("select gen_id(" + quote_identifier(name) + ", 0) from rdb$database");
    generator.current_value = number_of(value.rows[0][0]).value_or(0);
    return generator;
}

} // namespace firestudio::core
