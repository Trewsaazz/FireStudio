#include "SchemaConversion.h"
#include "Interop.h"

namespace {

using namespace FireStudio::Bridge;
using System::Collections::Generic::IReadOnlyList;
using System::Collections::Generic::List;

IReadOnlyList<System::String^>^ ToManagedList(const std::vector<std::string>& names)
{
    auto result = gcnew List<System::String^>(static_cast<int>(names.size()));
    for (const auto& name : names)
        result->Add(Interop::ToManaged(name));
    return result->AsReadOnly();
}

ColumnDefinition^ ToManagedColumn(const firestudio::core::ColumnDefinition& column)
{
    auto result = gcnew ColumnDefinition();
    result->Name = Interop::ToManaged(column.name);
    result->DataType = Interop::ToManaged(column.data_type);
    result->Domain = Interop::ToManaged(column.domain);
    result->Collation = Interop::ToManaged(column.collation);
    result->NotNull = column.not_null;
    result->DefaultValue = Interop::ToManaged(column.default_value);
    result->ComputedBy = Interop::ToManaged(column.computed_by);
    result->Identity = column.identity;
    result->IdentityAlways = column.identity_always;
    result->IdentityStart = column.identity_start;
    result->IdentityIncrement = column.identity_increment;
    result->Description = Interop::ToManaged(column.description);
    return result;
}

} // namespace

namespace FireStudio::Bridge {

TableDefinition^ ToManaged(const firestudio::core::TableDefinition& table)
{
    auto columns = gcnew List<ColumnDefinition^>(static_cast<int>(table.columns.size()));
    for (const auto& column : table.columns)
        columns->Add(ToManagedColumn(column));

    auto result = gcnew TableDefinition();
    result->Name = Interop::ToManaged(table.name);
    result->Description = Interop::ToManaged(table.description);
    result->Columns = columns->AsReadOnly();
    result->PrimaryKeyName = Interop::ToManaged(table.primary_key_name);
    result->PrimaryKey = ToManagedList(table.primary_key);

    auto checks = gcnew List<CheckConstraint^>(static_cast<int>(table.checks.size()));
    for (const auto& check : table.checks)
    {
        auto managed = gcnew CheckConstraint();
        managed->Name = Interop::ToManaged(check.name);
        managed->Condition = Interop::ToManaged(check.condition);
        checks->Add(managed);
    }
    result->Checks = checks->AsReadOnly();

    auto unique_keys = gcnew List<UniqueConstraint^>(static_cast<int>(table.unique_keys.size()));
    for (const auto& key : table.unique_keys)
    {
        auto managed = gcnew UniqueConstraint();
        managed->Name = Interop::ToManaged(key.name);
        managed->Columns = ToManagedList(key.columns);
        unique_keys->Add(managed);
    }
    result->UniqueKeys = unique_keys->AsReadOnly();

    auto foreign_keys = gcnew List<ForeignKeyConstraint^>(static_cast<int>(table.foreign_keys.size()));
    for (const auto& key : table.foreign_keys)
    {
        auto managed = gcnew ForeignKeyConstraint();
        managed->Name = Interop::ToManaged(key.name);
        managed->Columns = ToManagedList(key.columns);
        managed->ReferencedTable = Interop::ToManaged(key.referenced_table);
        managed->ReferencedColumns = ToManagedList(key.referenced_columns);
        managed->OnUpdate = Interop::ToManaged(key.on_update);
        managed->OnDelete = Interop::ToManaged(key.on_delete);
        foreign_keys->Add(managed);
    }
    result->ForeignKeys = foreign_keys->AsReadOnly();
    return result;
}

ViewDefinition^ ToManaged(const firestudio::core::ViewDefinition& view)
{
    auto result = gcnew ViewDefinition();
    result->Name = Interop::ToManaged(view.name);
    result->Description = Interop::ToManaged(view.description);
    result->Source = Interop::ToManaged(view.source);
    result->Columns = ToManagedList(view.columns);
    return result;
}

IndexDefinition^ ToManaged(const firestudio::core::IndexDefinition& index)
{
    auto result = gcnew IndexDefinition();
    result->Name = Interop::ToManaged(index.name);
    result->Table = Interop::ToManaged(index.table);
    result->Description = Interop::ToManaged(index.description);
    result->Columns = ToManagedList(index.columns);
    result->Expression = Interop::ToManaged(index.expression);
    result->Condition = Interop::ToManaged(index.condition);
    result->Unique = index.unique;
    result->Descending = index.descending;
    result->Active = index.active;
    result->ConstraintType = Interop::ToManaged(index.constraint_type);
    return result;
}

DomainDefinition^ ToManaged(const firestudio::core::DomainDefinition& domain)
{
    auto result = gcnew DomainDefinition();
    result->Name = Interop::ToManaged(domain.name);
    result->Description = Interop::ToManaged(domain.description);
    result->DataType = Interop::ToManaged(domain.data_type);
    result->Collation = Interop::ToManaged(domain.collation);
    result->NotNull = domain.not_null;
    result->DefaultValue = Interop::ToManaged(domain.default_value);
    result->Check = Interop::ToManaged(domain.check);
    return result;
}

ExceptionDefinition^ ToManaged(const firestudio::core::ExceptionDefinition& exception)
{
    auto result = gcnew ExceptionDefinition();
    result->Name = Interop::ToManaged(exception.name);
    result->Description = Interop::ToManaged(exception.description);
    result->Message = Interop::ToManaged(exception.message);
    return result;
}

GeneratorDefinition^ ToManaged(const firestudio::core::GeneratorDefinition& generator)
{
    auto result = gcnew GeneratorDefinition();
    result->Name = Interop::ToManaged(generator.name);
    result->Description = Interop::ToManaged(generator.description);
    result->CurrentValue = generator.current_value;
    result->InitialValue = generator.initial_value;
    result->Increment = generator.increment;
    return result;
}

static IReadOnlyList<ProcedureParameter^>^ ToManagedParameters(const std::vector<firestudio::core::ProcedureParameter>& parameters)
{
    auto list = gcnew List<ProcedureParameter^>(static_cast<int>(parameters.size()));
    for (const auto& parameter : parameters)
    {
        auto managed = gcnew ProcedureParameter();
        managed->Name = Interop::ToManaged(parameter.name);
        managed->DataType = Interop::ToManaged(parameter.data_type);
        managed->NotNull = parameter.not_null;
        managed->DefaultValue = Interop::ToManaged(parameter.default_value);
        list->Add(managed);
    }
    return list->AsReadOnly();
}

ProcedureDefinition^ ToManaged(const firestudio::core::ProcedureDefinition& procedure)
{
    auto result = gcnew ProcedureDefinition();
    result->Name = Interop::ToManaged(procedure.name);
    result->Package = Interop::ToManaged(procedure.package);
    result->Description = Interop::ToManaged(procedure.description);
    result->Inputs = ToManagedParameters(procedure.inputs);
    result->Outputs = ToManagedParameters(procedure.outputs);
    result->Source = Interop::ToManaged(procedure.source);
    result->EngineName = Interop::ToManaged(procedure.engine_name);
    result->Entrypoint = Interop::ToManaged(procedure.entrypoint);
    result->SqlSecurity = Interop::ToManaged(procedure.sql_security);
    return result;
}

FunctionDefinition^ ToManaged(const firestudio::core::FunctionDefinition& function)
{
    auto result = gcnew FunctionDefinition();
    result->Name = Interop::ToManaged(function.name);
    result->Package = Interop::ToManaged(function.package);
    result->Description = Interop::ToManaged(function.description);
    result->Inputs = ToManagedParameters(function.inputs);
    result->ReturnType = Interop::ToManaged(function.return_type);
    result->ReturnNotNull = function.return_not_null;
    result->Deterministic = function.deterministic;
    result->Source = Interop::ToManaged(function.source);
    result->EngineName = Interop::ToManaged(function.engine_name);
    result->Entrypoint = Interop::ToManaged(function.entrypoint);
    result->ModuleName = Interop::ToManaged(function.module_name);
    result->Legacy = function.legacy;
    result->SqlSecurity = Interop::ToManaged(function.sql_security);
    return result;
}

PackageDefinition^ ToManaged(const firestudio::core::PackageDefinition& package)
{
    auto routines = gcnew List<PackageRoutineInfo^>(static_cast<int>(package.routines.size()));
    for (const auto& routine : package.routines)
    {
        auto managed = gcnew PackageRoutineInfo();
        managed->Kind = routine.kind == firestudio::core::RoutineKind::Function ? OutlineRoutineKind::Function : OutlineRoutineKind::Procedure;
        managed->Name = Interop::ToManaged(routine.name);
        managed->IsPrivate = routine.is_private;
        managed->Selectable = routine.selectable;
        managed->EngineName = Interop::ToManaged(routine.engine_name);
        managed->Entrypoint = Interop::ToManaged(routine.entrypoint);
        routines->Add(managed);
    }

    auto result = gcnew PackageDefinition();
    result->Name = Interop::ToManaged(package.name);
    result->Description = Interop::ToManaged(package.description);
    result->HeaderSource = Interop::ToManaged(package.header_source);
    result->BodySource = Interop::ToManaged(package.body_source);
    result->ValidBody = package.valid_body;
    result->SqlSecurity = Interop::ToManaged(package.sql_security);
    result->Routines = routines->AsReadOnly();
    return result;
}

TriggerDefinition^ ToManaged(const firestudio::core::TriggerDefinition& trigger)
{
    auto result = gcnew TriggerDefinition();
    result->Name = Interop::ToManaged(trigger.name);
    result->Description = Interop::ToManaged(trigger.description);
    result->Kind = trigger.kind == firestudio::core::TriggerKind::Database ? TriggerKind::Database
        : trigger.kind == firestudio::core::TriggerKind::Ddl ? TriggerKind::Ddl
        : TriggerKind::Dml;
    result->Table = Interop::ToManaged(trigger.table);
    result->Timing = trigger.timing == firestudio::core::TriggerTiming::After ? TriggerTiming::After : TriggerTiming::Before;
    result->OnInsert = trigger.on_insert;
    result->OnUpdate = trigger.on_update;
    result->OnDelete = trigger.on_delete;
    result->DatabaseEvent = Interop::ToManaged(trigger.database_event);
    result->DdlEvents = Interop::ToManaged(trigger.ddl_events);
    result->Active = trigger.active;
    result->Position = trigger.position;
    result->Source = Interop::ToManaged(trigger.source);
    result->EngineName = Interop::ToManaged(trigger.engine_name);
    result->Entrypoint = Interop::ToManaged(trigger.entrypoint);
    result->SqlSecurity = Interop::ToManaged(trigger.sql_security);
    result->IsSystem = trigger.is_system;
    return result;
}

SchemaOutline^ ToManaged(const firestudio::core::SchemaOutline& outline)
{
    const auto items = [](const std::vector<firestudio::core::OutlineItem>& native) {
        auto list = gcnew List<OutlineItem^>(static_cast<int>(native.size()));
        for (const auto& item : native)
        {
            auto managed = gcnew OutlineItem();
            managed->Name = Interop::ToManaged(item.name);
            managed->DataType = Interop::ToManaged(item.data_type);
            list->Add(managed);
        }
        return list->AsReadOnly();
    };

    auto relations = gcnew List<OutlineRelation^>(static_cast<int>(outline.relations.size()));
    for (const auto& relation : outline.relations)
    {
        auto managed = gcnew OutlineRelation();
        managed->Name = Interop::ToManaged(relation.name);
        managed->IsView = relation.is_view;
        managed->IsSystem = relation.is_system;
        managed->Columns = items(relation.columns);
        managed->PrimaryKey = ToManagedList(relation.primary_key);
        relations->Add(managed);
    }

    auto routines = gcnew List<OutlineRoutine^>(static_cast<int>(outline.routines.size()));
    for (const auto& routine : outline.routines)
    {
        auto managed = gcnew OutlineRoutine();
        managed->Kind = routine.kind == firestudio::core::RoutineKind::Function ? OutlineRoutineKind::Function : OutlineRoutineKind::Procedure;
        managed->Package = Interop::ToManaged(routine.package);
        managed->Name = Interop::ToManaged(routine.name);
        managed->IsSystem = routine.is_system;
        managed->Selectable = routine.selectable;
        managed->Inputs = items(routine.inputs);
        managed->Outputs = items(routine.outputs);
        managed->ReturnType = Interop::ToManaged(routine.return_type);
        routines->Add(managed);
    }

    auto packages = gcnew List<OutlinePackage^>(static_cast<int>(outline.packages.size()));
    for (const auto& package : outline.packages)
    {
        auto managed = gcnew OutlinePackage();
        managed->Name = Interop::ToManaged(package.name);
        managed->IsSystem = package.is_system;
        packages->Add(managed);
    }

    auto foreign_keys = gcnew List<OutlineForeignKey^>(static_cast<int>(outline.foreign_keys.size()));
    for (const auto& key : outline.foreign_keys)
    {
        auto managed = gcnew OutlineForeignKey();
        managed->Name = Interop::ToManaged(key.name);
        managed->Table = Interop::ToManaged(key.table);
        managed->Columns = ToManagedList(key.columns);
        managed->ReferencedTable = Interop::ToManaged(key.referenced_table);
        managed->ReferencedColumns = ToManagedList(key.referenced_columns);
        foreign_keys->Add(managed);
    }

    auto result = gcnew SchemaOutline();
    result->Relations = relations->AsReadOnly();
    result->Routines = routines->AsReadOnly();
    result->Packages = packages->AsReadOnly();
    result->ForeignKeys = foreign_keys->AsReadOnly();
    return result;
}

} // namespace FireStudio::Bridge
