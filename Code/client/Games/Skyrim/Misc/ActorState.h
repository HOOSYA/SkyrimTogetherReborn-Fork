#pragma once

#include <Misc/IMovementState.h>

struct ActorState : IMovementState
{
    virtual ~ActorState();

    uint32_t flags1;
    uint32_t flags2;

    bool IsWeaponDrawn() const noexcept { return (flags2 >> 5 & 7) >= 3; }

    bool IsWeaponFullyDrawn() const noexcept { return (flags2 >> 5 & 7) == 3; }

    bool IsBleedingOut() const noexcept { return (flags1 & 0x1E00000) == 0x1000000 || (flags1 & 0x1E00000) == 0xE00000; }

    // Same 4-bit knock-state field IsBleedingOut reads two values of; 0 is the normal/standing state, every other
    // value is a Havok-ragdoll-driven one (knocked into the air, getting up, bleeding out, staggering...).
    bool IsRagdolled() const noexcept { return (flags1 & 0x1E00000) != 0; }

    bool SetWeaponDrawn(bool aDraw) noexcept;
};
