#pragma once

#include "SchemaDefinitions.h"

#include <brezee/core/schema.h>

namespace Brezee::Bridge {

// Native object definitions -> managed ones, field by field.
TableDefinition^ ToManaged(const brezee::core::TableDefinition& table);
ViewDefinition^ ToManaged(const brezee::core::ViewDefinition& view);
IndexDefinition^ ToManaged(const brezee::core::IndexDefinition& index);
DomainDefinition^ ToManaged(const brezee::core::DomainDefinition& domain);
ExceptionDefinition^ ToManaged(const brezee::core::ExceptionDefinition& exception);
GeneratorDefinition^ ToManaged(const brezee::core::GeneratorDefinition& generator);

} // namespace Brezee::Bridge
