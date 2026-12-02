#pragma once

#include <string_view>

namespace firestudio::core {

// Semantic version of the FireStudio core library, UTF-8 encoded.
[[nodiscard]] std::string_view version() noexcept;

} // namespace firestudio::core
