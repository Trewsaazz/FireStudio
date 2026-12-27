#include "QueryResultConversion.h"
#include "Interop.h"

#include <firestudio/core/query.h>

#include <cstring>
#include <string>
#include <type_traits>

namespace FireStudio::Bridge {

namespace {

// Converts one core value to the .NET type documented on ResultColumnKind.
System::Object^ ToManagedValue(const firestudio::core::Value& value)
{
    using namespace firestudio::core;

    return std::visit([](const auto& v) -> System::Object^ {
        using T = std::decay_t<decltype(v)>;
        if constexpr (std::is_same_v<T, std::monostate>)
            return nullptr;
        else if constexpr (std::is_same_v<T, bool> || std::is_same_v<T, std::int64_t> || std::is_same_v<T, double>)
            return v;
        else if constexpr (std::is_same_v<T, Decimal>)
        {
            auto text = Interop::ToManaged(v.text);
            System::Decimal parsed;
            // System.Decimal keeps 28-29 digits and rounds the rest, so keep the text unless it round-trips.
            if (System::Decimal::TryParse(text, System::Globalization::NumberStyles::Float,
                    System::Globalization::CultureInfo::InvariantCulture, parsed)
                && System::String::Equals(parsed.ToString(System::Globalization::CultureInfo::InvariantCulture), text))
                return parsed;
            return text;
        }
        else if constexpr (std::is_same_v<T, std::string>)
            return Interop::ToManaged(v);
        else if constexpr (std::is_same_v<T, Date>)
            return System::DateOnly(v.year, v.month, v.day);
        else if constexpr (std::is_same_v<T, Time>)
            return System::TimeOnly(System::TimeSpan(v.hours, v.minutes, v.seconds).Ticks + v.fractions * 1000LL);
        else if constexpr (std::is_same_v<T, Timestamp>)
            return System::DateTime(v.date.year, v.date.month, v.date.day, v.time.hours, v.time.minutes, v.time.seconds)
                .AddTicks(v.time.fractions * 1000LL);
        else if constexpr (std::is_same_v<T, Bytes>)
        {
            auto bytes = gcnew array<System::Byte>(static_cast<int>(v.size()));
            for (int i = 0; i < bytes->Length; ++i)
                bytes[i] = v[static_cast<std::size_t>(i)];
            return bytes;
        }
        else
            return nullptr;
    }, value);
}

} // namespace

QueryResultData^ ToManagedQueryResult(const firestudio::core::QueryResult& result)
{
    auto columns = gcnew System::Collections::Generic::List<ResultColumn^>(static_cast<int>(result.columns.size()));
    for (const auto& column : result.columns)
    {
        auto managed = gcnew ResultColumn();
        managed->Name = Interop::ToManaged(column.name);
        managed->Field = Interop::ToManaged(column.field);
        managed->Relation = Interop::ToManaged(column.relation);
        managed->TypeName = Interop::ToManaged(column.type);
        managed->Kind = static_cast<ResultColumnKind>(static_cast<int>(column.kind));
        managed->IsNullable = column.nullable;
        managed->CharacterSetId = static_cast<int>(column.charset_id);
        columns->Add(managed);
    }

    auto data = gcnew QueryResultData();
    data->Columns = columns->AsReadOnly();
    data->Rows = ToManagedRows(result.rows);
    data->Truncated = result.truncated;
    if (result.rows_affected)
        data->RowsAffected = *result.rows_affected;
    data->StatementType = static_cast<ResultStatementType>(static_cast<int>(result.statement_type));
    return data;
}

System::Collections::Generic::IReadOnlyList<array<System::Object^>^>^ ToManagedRows(
    const std::vector<std::vector<firestudio::core::Value>>& rows)
{
    auto list = gcnew System::Collections::Generic::List<array<System::Object^>^>(static_cast<int>(rows.size()));
    for (const auto& row : rows)
    {
        auto values = gcnew array<System::Object^>(static_cast<int>(row.size()));
        for (int i = 0; i < values->Length; ++i)
            values[i] = ToManagedValue(row[static_cast<std::size_t>(i)]);
        list->Add(values);
    }
    return list->AsReadOnly();
}

firestudio::core::Parameters ToNativeParameters(System::Collections::Generic::IList<System::Object^>^ parameters)
{
    firestudio::core::Parameters native;
    if (parameters == nullptr)
        return native;

    for each (System::Object^ parameter in parameters)
    {
        if (parameter == nullptr)
            native.push_back(std::nullopt);
        else if (auto text = dynamic_cast<System::String^>(parameter))
            native.push_back(Interop::ToNative(text));
        else if (auto bytes = dynamic_cast<array<System::Byte>^>(parameter))
        {
            std::string raw(static_cast<std::size_t>(bytes->Length), '\0');
            if (bytes->Length > 0)
            {
                pin_ptr<System::Byte> pinned = &bytes[0];
                std::memcpy(raw.data(), pinned, raw.size());
            }
            native.push_back(std::move(raw));
        }
        else
            throw gcnew System::ArgumentException(
                "Parameters must be strings, byte arrays or null, not " + parameter->GetType()->Name + ".", "parameters");
    }
    return native;
}

} // namespace FireStudio::Bridge
