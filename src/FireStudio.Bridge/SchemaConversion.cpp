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

} // namespace FireStudio::Bridge
