#pragma once

namespace FireStudio::Bridge {

// Information about the native FireStudio core library.
public ref class CoreInfo abstract sealed
{
public:
    static property System::String^ Version { System::String^ get(); }
};

} // namespace FireStudio::Bridge
