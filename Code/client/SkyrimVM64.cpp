#include <TiltedOnlinePCH.h>
#include "TiltedOnlineApp.h"
#include <Misc/GameVM.h>

#include <atomic>

extern std::unique_ptr<TiltedOnlineApp> g_appInstance;

struct Main;

TP_THIS_FUNCTION(TVMUpdate, int, GameVM, float);
TP_THIS_FUNCTION(TMainLoop, short, Main);
TP_THIS_FUNCTION(TVMDestructor, uintptr_t, void);
using TRunConsoleCommands = void(void*);

static TVMUpdate* VMUpdate = nullptr;
static TMainLoop* MainLoop = nullptr;
static TVMDestructor* VMDestructor = nullptr;
static TRunConsoleCommands* RunConsoleCommands = nullptr;

static std::atomic<uint32_t> s_mainThreadId = 0;
static std::atomic<void*> s_pDeferredConsoleCommands = nullptr;

int TP_MAKE_THISCALL(HookVMUpdate, GameVM, float a2)
{
    if (apThis->inactive == 0)
        g_appInstance->Update();

    return TiltedPhoques::ThisCall(VMUpdate, apThis, a2);
}

// Runs the commands typed in the console. The console normally pauses the game, and a paused game calls this from the main
// loop. An unpaused one calls it from a job, and as the console doesn't pause while connected (see UI.cpp), "save" then ran
// in a job that needs a renderer lock held by the main thread, which was waiting for that job: the game froze for good.
// So whatever a job is asked to run is left for the main loop.
void HookRunConsoleCommands(void* apQueue)
{
    const uint32_t cMainThreadId = s_mainThreadId;
    if (cMainThreadId != 0 && cMainThreadId != GetCurrentThreadId())
    {
        s_pDeferredConsoleCommands = apQueue;
        return;
    }

    RunConsoleCommands(apQueue);
}

short TP_MAKE_THISCALL(HookMainLoop, Main)
{
    s_mainThreadId = GetCurrentThreadId();

    // No job is running at this point
    if (void* pQueue = s_pDeferredConsoleCommands.exchange(nullptr))
        RunConsoleCommands(pQueue);

    return TiltedPhoques::ThisCall(MainLoop, apThis);
}

uintptr_t TP_MAKE_THISCALL(HookVMDestructor, void)
{
    TP_EMPTY_HOOK_PLACEHOLDER

    return TiltedPhoques::ThisCall(VMDestructor, apThis);
}

static TiltedPhoques::Initializer s_mainHooks(
    []()
    {
        POINTER_SKYRIMSE(TMainLoop, cMainLoop, 36564);
        POINTER_SKYRIMSE(TVMUpdate, cVMUpdate, 53926);
        POINTER_SKYRIMSE(TVMDestructor, cVMDestructor, 40412);
        POINTER_SKYRIMSE(TRunConsoleCommands, cRunConsoleCommands, 52952);

        VMUpdate = cVMUpdate.Get();
        MainLoop = cMainLoop.Get();
        VMDestructor = cVMDestructor.Get();
        RunConsoleCommands = cRunConsoleCommands.Get();

        TP_HOOK(&VMUpdate, HookVMUpdate);
        TP_HOOK(&MainLoop, HookMainLoop);
        TP_HOOK(&VMDestructor, HookVMDestructor);
        TP_HOOK(&RunConsoleCommands, HookRunConsoleCommands);
    });

