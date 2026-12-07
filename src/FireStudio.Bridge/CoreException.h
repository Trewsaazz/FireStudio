#pragma once

namespace FireStudio::Bridge {

// Mirrors firestudio::core::ErrorKind.
public enum class CoreErrorKind
{
    Internal,
    InvalidArgument,
    Connection,
    Database,
    Cancelled,
};

// A failure reported by the native core. The message is meant to be shown to users. One that came
// from Firebird also carries Firebird's codes for it (mirrors firestudio::core::Error).
public ref class CoreException : public System::Exception
{
public:
    CoreException(System::String^ message, CoreErrorKind kind)
        : System::Exception(message)
        , _kind(kind)
        , _gdsCodes(System::Array::AsReadOnly(gcnew array<long long>(0)))
        , _sqlCode(0)
        , _sqlState("")
    {
    }

    CoreException(System::String^ message, CoreErrorKind kind, array<long long>^ gdsCodes, int sqlCode, System::String^ sqlState)
        : System::Exception(message)
        , _kind(kind)
        , _gdsCodes(System::Array::AsReadOnly(gdsCodes != nullptr ? gdsCodes : gcnew array<long long>(0)))
        , _sqlCode(sqlCode)
        , _sqlState(sqlState != nullptr ? sqlState : "")
    {
    }

    property CoreErrorKind Kind { CoreErrorKind get() { return _kind; } }

    // Firebird's GDS codes (iberror.h), in the order Firebird gave them; empty when the error did
    // not come from Firebird.
    property System::Collections::Generic::IReadOnlyList<long long>^ GdsCodes
    {
        System::Collections::Generic::IReadOnlyList<long long>^ get() { return _gdsCodes; }
    }

    // Firebird's SQLCODE (e.g. -204); 0 when unknown.
    property int SqlCode { int get() { return _sqlCode; } }

    // The five-character SQLSTATE (e.g. "42S02"); empty when unknown.
    property System::String^ SqlState { System::String^ get() { return _sqlState; } }

    bool HasCode(long long code)
    {
        for each (long long gdsCode in _gdsCodes)
        {
            if (gdsCode == code)
                return true;
        }
        return false;
    }

private:
    CoreErrorKind _kind;
    System::Collections::Generic::IReadOnlyList<long long>^ _gdsCodes;
    int _sqlCode;
    System::String^ _sqlState;
};

} // namespace FireStudio::Bridge
