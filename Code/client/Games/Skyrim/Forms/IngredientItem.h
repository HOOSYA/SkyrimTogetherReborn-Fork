#pragma once

#include <Forms/MagicItem.h>

struct IngredientItem : MagicItem
{
    static constexpr uint32_t kEffectCount = 4;
    // Change flag that saves knownEffects
    static constexpr uint32_t kChangeUse = 1u << 31;

    uint8_t pad90[0x138 - 0x90];
    uint16_t knownEffects; // 0x138, a bit for each effect the player knows
    uint16_t playerUses;
    uint32_t pad13C;
};

static_assert(offsetof(IngredientItem, knownEffects) == 0x138);
static_assert(sizeof(IngredientItem) == 0x140);
