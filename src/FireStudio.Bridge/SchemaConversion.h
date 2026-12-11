#pragma once

#include "SchemaDefinitions.h"

#include <firestudio/core/schema.h>

namespace FireStudio::Bridge {

// Native object definitions -> managed ones, field by field.
TableDefinition^ ToManaged(const firestudio::core::TableDefinition& table);
ViewDefinition^ ToManaged(const firestudio::core::ViewDefinition& view);
IndexDefinition^ ToManaged(const firestudio::core::IndexDefinition& index);
DomainDefinition^ ToManaged(const firestudio::core::DomainDefinition& domain);
ExceptionDefinition^ ToManaged(const firestudio::core::ExceptionDefinition& exception);
GeneratorDefinition^ ToManaged(const firestudio::core::GeneratorDefinition& generator);
ProcedureDefinition^ ToManaged(const firestudio::core::ProcedureDefinition& procedure);
TriggerDefinition^ ToManaged(const firestudio::core::TriggerDefinition& trigger);
SchemaOutline^ ToManaged(const firestudio::core::SchemaOutline& outline);

} // namespace FireStudio::Bridge
