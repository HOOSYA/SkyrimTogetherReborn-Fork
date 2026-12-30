#pragma once

#include <Forms/TESForm.h>

#include <Components/TESFullName.h>

struct TESWorldSpace : TESForm
{
    // aX and aY are coordinates, not positions
    TESObjectCELL* LoadCell(int32_t aXCoordinate, int32_t aYCoordinate) noexcept;

    TESFullName fullName;
    uint8_t pad30[0x88 - 0x30];
    // Holds the worldspace's persistent references, map markers among them
    TESObjectCELL* persistentCell; // 0x88
};

static_assert(offsetof(TESWorldSpace, persistentCell) == 0x88);
