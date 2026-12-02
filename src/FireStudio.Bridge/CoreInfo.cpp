#include "CoreInfo.h"
#include "Interop.h"

#include <firestudio/core/version.h>

namespace FireStudio::Bridge {

System::String^ CoreInfo::Version::get()
{
    return Interop::ToManaged(firestudio::core::version());
}

} // namespace FireStudio::Bridge
