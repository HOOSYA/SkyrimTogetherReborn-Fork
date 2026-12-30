#include "ActiveEffect.h"

#include <intrin.h>

// The game doesn't delete an active effect that leaves its target right away. 36961 queues the delete as a task and flags
// the effect so that it's only queued once, but it checks and sets that flag in two steps. Two threads letting go of the
// same effect at once both queue it, and the second task crashes on the freed effect. This does the same work as the
// original, with the flag checked and set in one step.
// Based on absol89's fix: https://github.com/absol89/TiltedEvolutionScriptFixes/commit/d880960a

using TQueueDelete = void(void*, ActiveEffect*);
using TDetach = void(ActiveEffect*);
using TQueueTask = void(void*, void*);

static TQueueDelete* RealQueueDelete = nullptr;

static_assert(offsetof(ActiveEffect, uiFlags) == 0x7C);

static void HookQueueDelete(void* apTaskQueue, ActiveEffect* apEffect)
{
    constexpr long cQueuedForDelete = 0x40000000;

    if (!apEffect || (_InterlockedOr(reinterpret_cast<volatile long*>(&apEffect->uiFlags), cQueuedForDelete) & cQueuedForDelete))
        return;

    struct Task
    {
        uint32_t Type = 0x37; // delete active effect
        ActiveEffect* pEffect = nullptr;
        uint8_t Unused[0x70]{}; // the queue copies whole tasks, and other types are larger
    };
    static_assert(sizeof(Task) == 0x80);

    Task task;
    task.pEffect = apEffect;

    POINTER_SKYRIMSE(TDetach, s_detach, 34087);
    POINTER_SKYRIMSE(TQueueTask, s_queueTask, 36993);

    s_detach.Get()(apEffect);
    s_queueTask.Get()(apTaskQueue, &task);
}

static TiltedPhoques::Initializer s_activeEffectHooks(
    []()
    {
        POINTER_SKYRIMSE(TQueueDelete, s_queueDelete, 36961);

        RealQueueDelete = s_queueDelete.Get();

        TP_HOOK(&RealQueueDelete, HookQueueDelete);
    });
