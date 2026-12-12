#include <firestudio/core/metadata.h>

#include <firestudio/core/connection.h>
#include <firestudio/core/error.h>

#include <algorithm>
#include <limits>
#include <string>

namespace firestudio::core {

namespace {

// Every query returns: name, parent, description, system flag, then optional flag columns.
// Names are CHAR columns; Connection::execute already strips their padding.
struct ObjectQuery
{
    const char* sql;
    // Names of the flags that the extra columns represent, in order. A column that is true (1)
    // adds its flag.
    std::vector<const char*> flag_names;
};

ObjectQuery query_for(ObjectType type)
{
    switch (type)
    {
    case ObjectType::Table:
        // Relation types: 0 persistent, 2 external, 4/5 global temporary. 1 is a view, 3 virtual (MON$).
        return {R"(
            select rdb$relation_name, cast(null as varchar(63)), rdb$description, coalesce(rdb$system_flag, 0),
                   iif(rdb$relation_type = 2, 1, 0), iif(rdb$relation_type in (4, 5), 1, 0)
            from rdb$relations
            where rdb$view_blr is null and coalesce(rdb$relation_type, 0) in (0, 2, 4, 5)
            order by 1)",
            {"external", "global temporary"}};
    case ObjectType::View:
        return {R"(
            select rdb$relation_name, cast(null as varchar(63)), rdb$description, coalesce(rdb$system_flag, 0)
            from rdb$relations
            where rdb$view_blr is not null
            order by 1)",
            {}};
    case ObjectType::Procedure:
        return {R"(
            select rdb$procedure_name, cast(null as varchar(63)), rdb$description, coalesce(rdb$system_flag, 0)
            from rdb$procedures
            where rdb$package_name is null
            order by 1)",
            {}};
    case ObjectType::Function:
        return {R"(
            select rdb$function_name, cast(null as varchar(63)), rdb$description, coalesce(rdb$system_flag, 0),
                   iif(rdb$legacy_flag = 1, 1, 0)
            from rdb$functions
            where rdb$package_name is null
            order by 1)",
            {"legacy UDF"}};
    case ObjectType::Package:
        return {R"(
            select rdb$package_name, cast(null as varchar(63)), rdb$description, coalesce(rdb$system_flag, 0)
            from rdb$packages
            order by 1)",
            {}};
    case ObjectType::Trigger:
        return {R"(
            select rdb$trigger_name, rdb$relation_name, rdb$description, coalesce(rdb$system_flag, 0),
                   iif(rdb$trigger_inactive = 1, 1, 0)
            from rdb$triggers
            order by 1)",
            {"inactive"}};
    case ObjectType::Generator:
        return {R"(
            select rdb$generator_name, cast(null as varchar(63)), rdb$description, coalesce(rdb$system_flag, 0)
            from rdb$generators
            order by 1)",
            {}};
    case ObjectType::Domain:
        // Firebird creates an implicit RDB$nnn domain for every column declared without one.
        return {R"(
            select rdb$field_name, cast(null as varchar(63)), rdb$description,
                   iif(coalesce(rdb$system_flag, 0) <> 0 or rdb$field_name starting with 'RDB$', 1, 0)
            from rdb$fields
            order by 1)",
            {}};
    case ObjectType::Exception:
        return {R"(
            select rdb$exception_name, cast(null as varchar(63)), rdb$description, coalesce(rdb$system_flag, 0)
            from rdb$exceptions
            order by 1)",
            {}};
    case ObjectType::Role:
        return {R"(
            select rdb$role_name, cast(null as varchar(63)), rdb$description, coalesce(rdb$system_flag, 0)
            from rdb$roles
            order by 1)",
            {}};
    case ObjectType::Index:
        return {R"(
            select idx.rdb$index_name, idx.rdb$relation_name, idx.rdb$description, coalesce(idx.rdb$system_flag, 0),
                   iif(idx.rdb$index_inactive = 1, 1, 0), iif(idx.rdb$unique_flag = 1, 1, 0),
                   iif(exists(select 1 from rdb$relation_constraints con where con.rdb$index_name = idx.rdb$index_name), 1, 0)
            from rdb$indices idx
            order by 1)",
            {"inactive", "unique", "constraint"}};
    }
    return {"", {}};
}

std::string text_of(const Value& value)
{
    const auto* text = std::get_if<std::string>(&value);
    return text ? *text : std::string{};
}

bool is_set(const Value& value)
{
    const auto* number = std::get_if<std::int64_t>(&value);
    return number && *number != 0;
}

struct CatalogText
{
    MetadataField field;
    std::string_view content;
    std::string_view joins;
    std::string_view member = "cast(null as varchar(63))";
};

std::vector<CatalogText> definition_text(ObjectType type, bool has_index_conditions)
{
    using enum MetadataField;
    constexpr auto relations = " join rdb$relations r on r.rdb$relation_name = o.object_name";
    constexpr auto procedures = " join rdb$procedures p on p.rdb$procedure_name = o.object_name and p.rdb$package_name is null";
    constexpr auto procedure_parameters = " join rdb$procedure_parameters p on p.rdb$procedure_name = o.object_name and p.rdb$package_name is null";
    constexpr auto functions = " join rdb$functions f on f.rdb$function_name = o.object_name and f.rdb$package_name is null";
    constexpr auto function_parameters = " join rdb$function_arguments a on a.rdb$function_name = o.object_name and a.rdb$package_name is null";
    constexpr auto packages = " join rdb$packages p on p.rdb$package_name = o.object_name";
    constexpr auto fields = " join rdb$fields f on f.rdb$field_name = o.object_name";
    constexpr auto indices = " join rdb$indices i on i.rdb$index_name = o.object_name";
    constexpr auto index_segments = " join rdb$index_segments s on s.rdb$index_name = o.object_name";
    constexpr auto columns = " join rdb$relation_fields rf on rf.rdb$relation_name = o.object_name";
    constexpr auto column_fields = " join rdb$relation_fields rf on rf.rdb$relation_name = o.object_name"
        " join rdb$fields f on f.rdb$field_name = rf.rdb$field_source";
    constexpr auto constraints = " join rdb$relation_constraints rc on rc.rdb$relation_name = o.object_name";

    switch (type)
    {
    case ObjectType::Table:
    case ObjectType::View:
    {
        std::vector<CatalogText> result{
            {Column, "trim(trailing from rf.rdb$field_name)", columns, "rf.rdb$field_name"},
            {Description, "rf.rdb$description", columns, "rf.rdb$field_name"},
            {DefaultValue, "coalesce(rf.rdb$default_source, f.rdb$default_source)", column_fields, "rf.rdb$field_name"},
            {Expression, "f.rdb$computed_source", column_fields, "rf.rdb$field_name"},
        };
        if (type == ObjectType::View)
            result.push_back({Definition, "r.rdb$view_source", relations});
        else
        {
            result.push_back({Definition, "r.rdb$external_file", relations});
            result.push_back({Constraint, "trim(trailing from rc.rdb$constraint_name)", constraints, "rc.rdb$constraint_name"});
            result.push_back({Constraint, "t.rdb$trigger_source",
                " join rdb$relation_constraints rc on rc.rdb$relation_name = o.object_name and rc.rdb$constraint_type = 'CHECK'"
                " join rdb$check_constraints cc on cc.rdb$constraint_name = rc.rdb$constraint_name"
                " join rdb$triggers t on t.rdb$trigger_name = cc.rdb$trigger_name", "rc.rdb$constraint_name"});
        }
        return result;
    }
    case ObjectType::Procedure:
        return {{Definition, "p.rdb$procedure_source", procedures}, {Definition, "p.rdb$entrypoint", procedures},
            {Parameter, "trim(trailing from p.rdb$parameter_name)", procedure_parameters, "p.rdb$parameter_name"},
            {DefaultValue, "p.rdb$default_source", procedure_parameters, "p.rdb$parameter_name"},
            {Description, "p.rdb$description", procedure_parameters, "p.rdb$parameter_name"}};
    case ObjectType::Function:
        return {{Definition, "f.rdb$function_source", functions}, {Definition, "f.rdb$entrypoint", functions},
            {Definition, "f.rdb$module_name", functions},
            {Parameter, "trim(trailing from a.rdb$argument_name)", function_parameters, "a.rdb$argument_name"},
            {DefaultValue, "a.rdb$default_source", function_parameters, "a.rdb$argument_name"},
            {Description, "a.rdb$description", function_parameters, "a.rdb$argument_name"}};
    case ObjectType::Package:
        return {{Definition, "p.rdb$package_header_source", packages}, {Definition, "p.rdb$package_body_source", packages},
            {Description, "p.rdb$description", " join rdb$procedures p on p.rdb$package_name = o.object_name", "p.rdb$procedure_name"},
            {Description, "f.rdb$description", " join rdb$functions f on f.rdb$package_name = o.object_name", "f.rdb$function_name"}};
    case ObjectType::Trigger:
        return {{Definition, "t.rdb$trigger_source", " join rdb$triggers t on t.rdb$trigger_name = o.object_name"}};
    case ObjectType::Index:
    {
        std::vector<CatalogText> result{{Expression, "i.rdb$expression_source", indices},
            {Column, "trim(trailing from s.rdb$field_name)", index_segments, "s.rdb$field_name"}};
        if (has_index_conditions)
            result.push_back({Expression, "i.rdb$condition_source", indices});
        return result;
    }
    case ObjectType::Domain:
        return {{DefaultValue, "f.rdb$default_source", fields}, {Constraint, "f.rdb$validation_source", fields}};
    case ObjectType::Exception:
        return {{Definition, "e.rdb$message", " join rdb$exceptions e on e.rdb$exception_name = o.object_name"}};
    default:
        return {};
    }
}

std::string metadata_search_sql(ObjectType type, bool has_index_conditions)
{
    const auto objects = query_for(type);
    std::string sql = "with objects (object_name, parent_name, description, system_flag";
    for (std::size_t i = 0; i < objects.flag_names.size(); ++i)
        sql += ", flag_" + std::to_string(i);
    sql += ") as (";
    sql += objects.sql;
    sql += "), candidates (object_name, parent_name, member_name, field_no, content) as (";

    auto append = [&](const CatalogText& text) {
        sql += "select o.object_name, o.parent_name, " + std::string(text.member) + ", "
            + std::to_string(static_cast<int>(text.field)) + ", cast(" + std::string(text.content)
            + " as blob sub_type text character set utf8) from objects o" + std::string(text.joins)
            + " where o.system_flag = 0";
    };
    append({MetadataField::Name, "trim(trailing from o.object_name)", ""});
    sql += " union all ";
    append({MetadataField::Description, "o.description", ""});
    for (const auto& text : definition_text(type, has_index_conditions))
    {
        sql += " union all ";
        append(text);
    }

    sql += R"(), term (needle) as (select cast(? as varchar(512) character set utf8) from rdb$database),
        located as (
            select c.object_name, c.parent_name, c.member_name, c.field_no, c.content,
                   position(upper(t.needle) in upper(c.content)) as hit_at
            from candidates c cross join term t where c.content containing t.needle
        )
        select first (?) object_name, trim(trailing from parent_name), trim(trailing from member_name), field_no,
               cast(substring(content from iif(hit_at > 40, hit_at - 40, 1) for 160) as varchar(160) character set utf8)
        from located order by object_name, field_no, member_name, 5)";
    return sql;
}

} // namespace

std::vector<DatabaseObject> list_objects(Connection& connection, ObjectType type, bool include_system)
{
    const auto query = query_for(type);
    const auto result = connection.execute(query.sql);

    std::vector<DatabaseObject> objects;
    objects.reserve(result.rows.size());

    for (const auto& row : result.rows)
    {
        DatabaseObject object;
        object.type = type;
        object.name = text_of(row[0]);
        object.parent = text_of(row[1]);
        object.description = text_of(row[2]);
        object.is_system = is_set(row[3]);

        if (object.is_system && !include_system)
            continue;

        for (std::size_t i = 0; i < query.flag_names.size(); ++i)
        {
            if (is_set(row[4 + i]))
                object.flags.emplace_back(query.flag_names[i]);
        }

        objects.push_back(std::move(object));
    }

    return objects;
}

MetadataSearchResult search_metadata(Connection& connection, std::string_view text, std::size_t limit,
    const std::atomic<bool>* stop)
{
    MetadataSearchResult result;
    if (text.empty())
        return result;
    if (limit == 0 || limit >= static_cast<std::size_t>((std::numeric_limits<int>::max)()))
        throw Error(ErrorKind::InvalidArgument, "The metadata search limit is out of range.");
    if (stop && stop->load())
        throw Error(ErrorKind::Cancelled, "operation was cancelled");

    const auto info = connection.info();
    const bool has_index_conditions = info.ods_major > 13 || (info.ods_major == 13 && info.ods_minor >= 1);
    for (const auto type : {ObjectType::Table, ObjectType::View, ObjectType::Procedure, ObjectType::Function,
             ObjectType::Package, ObjectType::Trigger, ObjectType::Generator, ObjectType::Domain,
             ObjectType::Exception, ObjectType::Role, ObjectType::Index})
    {
        const auto rows = connection.execute(metadata_search_sql(type, has_index_conditions),
            {std::string(text), std::to_string(limit - result.matches.size() + 1)}, {}, stop);
        for (const auto& row : rows.rows)
        {
            if (result.matches.size() == limit)
            {
                result.has_more = true;
                return result;
            }
            result.matches.push_back({type, text_of(row[0]), text_of(row[1]), text_of(row[2]),
                static_cast<MetadataField>(std::get<std::int64_t>(row[3])), text_of(row[4])});
        }
    }
    return result;
}

std::vector<std::string> get_primary_key_columns(Connection& connection, std::string_view table)
{
    constexpr auto sql = R"(
        select seg.rdb$field_name
        from rdb$relation_constraints con
        join rdb$index_segments seg on seg.rdb$index_name = con.rdb$index_name
        where con.rdb$relation_name = ? and con.rdb$constraint_type = 'PRIMARY KEY'
        order by seg.rdb$field_position)";

    const auto result = connection.execute(sql, {std::string(table)});

    std::vector<std::string> columns;
    columns.reserve(result.rows.size());
    for (const auto& row : result.rows)
        columns.push_back(text_of(row[0]));
    return columns;
}

std::vector<std::string> get_foreign_key_columns(Connection& connection, std::string_view table)
{
    constexpr auto sql = R"(
        select seg.rdb$field_name
        from rdb$relation_constraints con
        join rdb$index_segments seg on seg.rdb$index_name = con.rdb$index_name
        where con.rdb$relation_name = ? and con.rdb$constraint_type = 'FOREIGN KEY'
        order by con.rdb$constraint_name, seg.rdb$field_position)";

    const auto result = connection.execute(sql, {std::string(table)});

    // A column can be in several foreign keys; list it once, where it first appears.
    std::vector<std::string> columns;
    for (const auto& row : result.rows)
    {
        auto column = text_of(row[0]);
        if (std::find(columns.begin(), columns.end(), column) == columns.end())
            columns.push_back(std::move(column));
    }
    return columns;
}

} // namespace firestudio::core
