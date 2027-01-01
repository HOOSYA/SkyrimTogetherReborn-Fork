#pragma once

#include <Forms/TESForm.h>

struct SpellItem;

struct TESShout : TESForm
{
    struct Variation
    {
        TESForm* pWord; // TESWordOfPower
        SpellItem* pSpell;
        float recoveryTime;
        uint32_t pad14;
    };
    static_assert(sizeof(Variation) == 0x18);

    uint8_t pad20[0x60 - 0x20];
    Variation variations[3]; // 0x60
};

static_assert(offsetof(TESShout, variations) == 0x60);
static_assert(sizeof(TESShout) == 0xA8);
