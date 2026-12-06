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
