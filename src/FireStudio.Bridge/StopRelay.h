#pragma once

#include <atomic>

namespace FireStudio::Bridge {

// Native helpers for StopRelay: std::atomic cannot be used from managed code.
#pragma managed(push, off)
std::atomic<bool>* NewStopFlag();
void DeleteStopFlag(std::atomic<bool>* stop);
void RaiseStopFlag(std::atomic<bool>* stop);
#pragma managed(pop)

// One call's stop flag, set from a cancellation token's callback, which then runs `cancel`
// (the connection's Cancel). Register Fire with the token; dispose the registration before
// disposing this, so the flag is only freed once nothing can set it.
ref class StopRelay sealed
{
public:
    explicit StopRelay(System::Action^ cancel)
        : _stop(NewStopFlag())
        , _cancel(cancel)
    {
    }

    ~StopRelay() { this->!StopRelay(); }

    !StopRelay()
    {
        DeleteStopFlag(_stop);
        _stop = nullptr;
    }

    const std::atomic<bool>* Flag() { return _stop; }

    void Fire()
    {
        RaiseStopFlag(_stop);
        _cancel();
    }

private:
    std::atomic<bool>* _stop;
    System::Action^ _cancel;
};

} // namespace FireStudio::Bridge
