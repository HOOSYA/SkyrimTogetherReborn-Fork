#include "EnchantmentItem.h"

#include <Systems/ModSystem.h>
#include <Magic/EffectItem.h>
#include <World.h>
#include <Games/BGSCreatedObjectManager.h>

EnchantmentItem* EnchantmentItem::Create(const Inventory::EnchantmentData& aData) noexcept
{
    TP_THIS_FUNCTION(TAddWeaponEnchantment, EnchantmentItem*, void, GameArray<EffectItem>*);
    POINTER_SKYRIMSE(TAddWeaponEnchantment, addWeaponEnchantment, 36165);
    TP_THIS_FUNCTION(TAddArmorEnchantment, EnchantmentItem*, void, GameArray<EffectItem>*);
    POINTER_SKYRIMSE(TAddArmorEnchantment, addArmorEnchantment, 36166);

    ModSystem& modSystem = World::Get().GetModSystem();

    // The engine reads every effect's setting without checking it when it copies the effects (crash at SkyrimSE+14368C
    // on 1.6.1170), so leave out the ones that come from a mod this client doesn't have.
    Vector<EffectItem> resolvedEffects;
    resolvedEffects.reserve(aData.Effects.size());
    for (const Inventory::EffectItem& effect : aData.Effects)
    {
        auto* pEffectSetting = Cast<EffectSetting>(TESForm::GetById(modSystem.GetGameId(effect.EffectId)));
        if (!pEffectSetting)
        {
            spdlog::warn("Dropped enchantment effect {:X}:{:X}, not found on this client (missing mod?)", effect.EffectId.ModId, effect.EffectId.BaseId);
            continue;
        }

        EffectItem effectItem{};
        effectItem.data.fMagnitude = effect.Magnitude;
        effectItem.data.iArea = effect.Area;
        effectItem.data.iDuration = effect.Duration;
        effectItem.fRawCost = effect.RawCost;
        effectItem.pEffectSetting = pEffectSetting;

        // TODO: TESCondition?

        resolvedEffects.push_back(effectItem);
    }

    if (resolvedEffects.empty())
        return nullptr;

    GameArray<EffectItem> effects{};
    effects.Resize(resolvedEffects.size());
    for (uint32_t i = 0; i < resolvedEffects.size(); i++)
        effects[i] = resolvedEffects[i];

    BGSCreatedObjectManager* objManager = BGSCreatedObjectManager::Get();

    EnchantmentItem* pItem = nullptr;
    if (aData.IsWeapon)
    {
        pItem = TiltedPhoques::ThisCall(addWeaponEnchantment, objManager, &effects);
    }
    else
    {
        pItem = TiltedPhoques::ThisCall(addArmorEnchantment, objManager, &effects);
    }

    return pItem;
}
