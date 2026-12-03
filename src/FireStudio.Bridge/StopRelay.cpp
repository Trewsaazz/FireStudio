#include "StopRelay.h"

#pragma managed(push, off)

namespace FireStudio::Bridge {

std::atomic<bool>* NewStopFlag()
{
    return new std::atomic<bool>(false);
}

void DeleteStopFlag(std::atomic<bool>* stop)
{
    delete stop;
}

void RaiseStopFlag(std::atomic<bool>* stop)
{
    stop->store(true);
}

} // namespace FireStudio::Bridge

#pragma managed(pop)
