#include <TiltedOnlinePCH.h>

#include <Services/SharedProgressService.h>

#include <Services/PapyrusService.h>
#include <Services/PartyService.h>
#include <Services/QuestService.h>
#include <Services/TransportService.h>
#include <World.h>

#include <Events/ActivateEvent.h>
#include <Events/CellChangeEvent.h>
#include <Events/DisconnectedEvent.h>
#include <Events/LockChangeEvent.h>
#include <Events/PartyJoinedEvent.h>
#include <Events/PartyLeftEvent.h>
#include <Events/UpdateEvent.h>
#include <Messages/NotifyLockChange.h>
#include <Messages/NotifySharedProgress.h>
#include <Messages/SharedProgressRequest.h>

#include <Forms/BGSKeyword.h>
#include <Forms/BGSLocation.h>
#include <Forms/IngredientItem.h>
#include <Forms/SpellItem.h>
#include <Forms/TESObjectCELL.h>
#include <Forms/TESQuest.h>
#include <Forms/TESShout.h>
#include <Forms/TESWorldSpace.h>
#include <Games/Overrides.h>
#include <Games/TES.h>
#include <Interface/UI.h>
#include <PlayerCharacter.h>

namespace
{
constexpr auto kPollInterval = 1s;
// One quest at a time, so its scripts get to run before the next one's.
constexpr auto kQuestInterval = 250ms;
// Scripts of the last quest may still start others for a bit.
constexpr auto kCatchUpTail = 5s;
// The leader may be on a loading screen, so ask again.
constexpr auto kAskInterval = 10s;
constexpr uint32_t kAskCount = 6;
// Past this, a lock opening isn't the player's doing any more (NPCs open their shops).
constexpr auto kLockAttemptTime = 5min;
// Walking in and out of a dungeon is told once in a while.
constexpr auto kEnteredInterval = 5min;

// Map marker references all use this base form (a TESObjectSTAT).
constexpr uint32_t kMapMarkerBase = 0x10;
constexpr uint32_t kDungeonKeyword = 0x130DB; // LocTypeDungeon
// The opening in Helgen takes the player's controls and moves them around: everyone goes through it on their own.
constexpr uint32_t kUnboundQuest = 0x3372B; // MQ101

bool IsPlayerInWorld() noexcept
{
    PlayerCharacter* pPlayer = PlayerCharacter::Get();
    UI* pUI = UI::Get();
    return pPlayer && pPlayer->parentCell && pUI && !pUI->GetMenuOpen(BSFixedString("Loading Menu")) && !pUI->GetMenuOpen(BSFixedString("Main Menu"));
}

const char* NameOf(const TESForm* apForm) noexcept
{
    const char* cpName = apForm ? apForm->GetName() : nullptr;
    return cpName ? cpName : "";
}

void SharedProgressHud(const std::string& acMessage) noexcept
{
    spdlog::info("[SharedProgressService]: message: {}", acMessage);
    Utils::ShowHudMessage(String(acMessage.c_str()));
}

TESForm* FormOfType(uint32_t aFormId, FormType aType) noexcept
{
    TESForm* pForm = TESForm::GetById(aFormId);
    return pForm && pForm->formType == aType ? pForm : nullptr;
}

// An id from another player's game may be anything here, so check it's a map marker before using it as one.
TESObjectREFR* MarkerById(uint32_t aFormId) noexcept
{
    auto* pRef = Cast<TESObjectREFR>(TESForm::GetById(aFormId));
    return pRef && pRef->baseForm && pRef->baseForm->formID == kMapMarkerBase ? pRef : nullptr;
}

// The Papyrus name, which PAPYRUS_FUNCTION also uses as the type
using ObjectReference = TESObjectREFR;

bool IsMarkerVisible(TESObjectREFR* apMarker) noexcept
{
    PAPYRUS_FUNCTION(bool, ObjectReference, IsMapMarkerVisible);
    return s_pIsMapMarkerVisible(apMarker);
}

bool CanTravelToMarker(TESObjectREFR* apMarker) noexcept
{
    PAPYRUS_FUNCTION(bool, ObjectReference, CanFastTravelToMarker);
    return s_pCanFastTravelToMarker(apMarker);
}

void AddMarkerToMap(TESObjectREFR* apMarker, bool aCanTravel) noexcept
{
    PAPYRUS_FUNCTION(void, ObjectReference, AddToMap, bool);
    s_pAddToMap(apMarker, aCanTravel);
}

bool IsDungeon(const BGSLocation* apLocation) noexcept
{
    for (uint32_t i = 0; i < apLocation->keywords.count; ++i)
    {
        const BGSKeyword* pKeyword = apLocation->keywords.keywords[i];
        if (pKeyword && pKeyword->formID == kDungeonKeyword)
            return true;
    }
    return false;
}

std::string LowerCase(std::string aText) noexcept
{
    for (char& c : aText)
        c = c >= 'A' && c <= 'Z' ? static_cast<char>(c - 'A' + 'a') : c;
    return aText;
}
} // namespace

SharedProgressService::SharedProgressService(World& aWorld, entt::dispatcher& aDispatcher, TransportService& aTransport) noexcept
    : m_world(aWorld)
    , m_transport(aTransport)
{
    m_updateConnection = aDispatcher.sink<UpdateEvent>().connect<&SharedProgressService::OnUpdate>(this);
    m_disconnectedConnection = aDispatcher.sink<DisconnectedEvent>().connect<&SharedProgressService::OnDisconnected>(this);
    m_partyJoinedConnection = aDispatcher.sink<PartyJoinedEvent>().connect<&SharedProgressService::OnPartyJoined>(this);
    m_partyLeftConnection = aDispatcher.sink<PartyLeftEvent>().connect<&SharedProgressService::OnPartyLeft>(this);
    m_activateConnection = aDispatcher.sink<ActivateEvent>().connect<&SharedProgressService::OnActivate>(this);
    m_lockChangeConnection = aDispatcher.sink<LockChangeEvent>().connect<&SharedProgressService::OnLockChange>(this);
    m_notifyLockChangeConnection = aDispatcher.sink<NotifyLockChange>().connect<&SharedProgressService::OnNotifyLockChange>(this);
    m_cellChangeConnection = aDispatcher.sink<CellChangeEvent>().connect<&SharedProgressService::OnCellChange>(this);
    m_notifyConnection = aDispatcher.sink<NotifySharedProgress>().connect<&SharedProgressService::OnNotify>(this);

    auto* pEventList = EventDispatcherManager::Get();
    pEventList->containerChangedEvent.RegisterSink(this);
    pEventList->loadGameEvent.RegisterSink(this);
}

SharedProgressService::~SharedProgressService() noexcept
{
    auto* pEventList = EventDispatcherManager::Get();
    pEventList->containerChangedEvent.UnRegisterSink(this);
    pEventList->loadGameEvent.UnRegisterSink(this);
}

bool SharedProgressService::IsBehindParty(uint32_t aQuestFormId, uint16_t aStage) const noexcept
{
    if (!m_isCatchingUp)
        return false;

    std::scoped_lock _(m_questLock);
    const auto cIt = m_partyQuests.find(aQuestFormId);
    // The player can get further in one of the party's quests while the others are still being brought up to date
    const bool cIsAhead = cIt != m_partyQuests.end() && !(cIt->second & SharedProgressPayload::kQuestCompleted) && aStage > (cIt->second & 0xFFFF);
    return !cIsAhead;
}

void SharedProgressService::UpdateCatchingUp() noexcept
{
    m_isCatchingUp = !m_finishedQuests.empty() || !m_runningQuests.empty() || std::chrono::steady_clock::now() < m_catchUpEnd;
}

void SharedProgressService::UpdateBlocklist() noexcept
{
    const String& cText = m_world.GetServerSettings().QuestBlocklist;
    if (m_blocklistText == cText)
        return;

    std::scoped_lock _(m_questLock);
    m_blocklistText = cText;
    m_blocklist.clear();
    std::string entry;
    for (const char c : LowerCase(cText.c_str()) + ",")
    {
        if (c == ',')
        {
            if (entry.starts_with("0x"))
                entry.erase(0, 2);
            entry.erase(0, std::min(entry.find_first_not_of('0'), entry.size()));
            if (!entry.empty())
                m_blocklist.insert(String(entry.c_str()));
            entry.clear();
        }
        else if (c != ' ' && c != '\t' && c != '"')
            entry += c;
    }
}

bool SharedProgressService::IsBlocklisted(TESQuest* apQuest) const noexcept
{
    std::scoped_lock _(m_questLock);
    if (m_blocklist.empty())
        return false;

    const char* cpEditorId = apQuest->idName.AsAscii();
    return m_blocklist.contains(String(fmt::format("{:x}", apQuest->formID).c_str())) || (cpEditorId && m_blocklist.contains(String(LowerCase(cpEditorId).c_str())));
}

bool SharedProgressService::IsShared(uint32_t aFeature) const noexcept
{
    return (m_world.GetServerSettings().SharedProgress & aFeature) != 0;
}

bool SharedProgressService::IsSharing(uint32_t aFeature) const noexcept
{
    return IsShared(aFeature) && m_transport.IsOnline() && m_world.GetPartyService().IsInParty();
}

void SharedProgressService::Reset() noexcept
{
    m_incoming.clear();
    m_sharedKeys.clear();
    m_unlocks.clear();
    m_pendingUnlocks.clear();
    m_finishedQuests.clear();
    m_runningQuests.clear();
    m_hasBaseline = false;
    m_asksLeft = 0;
    m_receivesAll = false;
    m_catchUpEnd = {};
    UpdateCatchingUp();
    std::scoped_lock _(m_questLock);
    m_partyQuests.clear();
}

void SharedProgressService::OnDisconnected(const DisconnectedEvent&) noexcept
{
    Reset();
}

void SharedProgressService::OnPartyLeft(const PartyLeftEvent&) noexcept
{
    Reset();
}

void SharedProgressService::OnPartyJoined(const PartyJoinedEvent& acEvent) noexcept
{
    Reset();
    if (!acEvent.IsLeader)
        AskForProgress();
}

BSTEventResult SharedProgressService::OnEvent(const TESLoadGameEvent*, const EventDispatcher<TESLoadGameEvent>*)
{
    m_world.GetRunner().Queue(
        [this]()
        {
            // The loaded save may lack what the previous one had: locks the party opened are opened again, and the rest is
            // asked for.
            const auto cUnlocks = m_unlocks;
            // Still to be applied or answered, the save doesn't change that
            auto incoming = std::move(m_incoming);
            Reset();
            m_incoming = std::move(incoming);
            m_unlocks = cUnlocks;
            m_pendingUnlocks = cUnlocks;
            m_marksDirty = true;
            if (m_transport.IsOnline() && m_world.GetPartyService().IsInParty())
                AskForProgress();
        });
    return BSTEventResult::kOk;
}

BSTEventResult SharedProgressService::OnEvent(const TESContainerChangedEvent* apEvent, const EventDispatcher<TESContainerChangedEvent>*)
{
    if (apEvent->newContainerID != 0x14 || !FormOfType(apEvent->baseFormID, FormType::KeyMaster))
        return BSTEventResult::kOk;

    // May come from a script thread
    m_world.GetRunner().Queue(
        [this, formId = apEvent->baseFormID]()
        {
            // What a quest hands out while catching up, the party had long ago
            if (!IsSharing(kShareKeys) || m_isCatchingUp || !m_sharedKeys.insert(formId).second)
                return;
            spdlog::info("[SharedProgressService]: sharing key {:X}", formId);
            Send(SharedProgressKind::Keys, {{formId, 0}});
        });
    return BSTEventResult::kOk;
}

void SharedProgressService::OnActivate(const ActivateEvent& acEvent) noexcept
{
    // Both picking a lock and opening it with a key start with this. The object may be gone by now, so only its id is used.
    if (acEvent.ObjectId && acEvent.pActivator == PlayerCharacter::Get())
    {
        m_lastActivated = acEvent.ObjectId;
        m_lastActivatedTime = std::chrono::steady_clock::now();
    }
}

void SharedProgressService::OnLockChange(const LockChangeEvent& acEvent) noexcept
{
    if (acEvent.IsLocked)
    {
        ForgetUnlock(acEvent.FormId);
        return;
    }

    if (acEvent.FormId != m_lastActivated || std::chrono::steady_clock::now() - m_lastActivatedTime > kLockAttemptTime)
        return;

    // Shared each time the player opens it, not only the first: places reset and lock again without an event
    m_lastActivated = 0;
    if (!IsSharing(kShareUnlocks))
        return;
    m_unlocks.insert(acEvent.FormId);

    spdlog::info("[SharedProgressService]: sharing unlocked {:X}", acEvent.FormId);
    Send(SharedProgressKind::Unlocks, {{acEvent.FormId, 0}});
}

void SharedProgressService::OnNotifyLockChange(const NotifyLockChange& acMessage) noexcept
{
    if (acMessage.IsLocked)
        ForgetUnlock(m_world.GetModSystem().GetGameId(acMessage.Id));
}

void SharedProgressService::ForgetUnlock(uint32_t aFormId) noexcept
{
    m_unlocks.erase(aFormId);
    m_pendingUnlocks.erase(aFormId);
}

void SharedProgressService::OnCellChange(const CellChangeEvent&) noexcept
{
    m_cellsDirty = true;
}

void SharedProgressService::Send(SharedProgressKind aKind, const Map<uint32_t, uint32_t>& acForms, uint32_t aTargetId) const noexcept
{
    SharedProgressRequest request;
    request.TargetId = aTargetId;
    request.Payload.Kind = aKind;

    for (const auto& [formId, value] : acForms)
    {
        SharedProgressEntry entry;
        entry.Value = value;
        // Forms made while playing (FF...) only exist in this game
        if (formId >= 0xFF000000 || !m_world.GetModSystem().GetServerModId(formId, entry.Id))
            continue;

        request.Payload.Entries.push_back(entry);
        if (request.Payload.Entries.size() == SharedProgressPayload::kMaxEntries)
        {
            m_transport.Send(request);
            request.Payload.Entries.clear();
        }
    }

    if (!request.Payload.Entries.empty())
        m_transport.Send(request);
}

void SharedProgressService::SendNews(SharedProgressKind aKind, const char* acpText, uint32_t aFormId, uint32_t aValue) const noexcept
{
    if (!IsSharing(kShareNews) || m_isCatchingUp)
        return;

    SharedProgressRequest request;
    request.Payload.Kind = aKind;
    request.Payload.Text = acpText;
    SharedProgressEntry entry;
    entry.Value = aValue;
    if (aFormId)
        m_world.GetModSystem().GetServerModId(aFormId, entry.Id);
    request.Payload.Entries.push_back(entry);
    m_transport.Send(request);
}

void SharedProgressService::AskForProgress() noexcept
{
    m_asksLeft = kAskCount;
    m_receivesAll = true;
    m_nextAsk = {};
}

void SharedProgressService::Answer(uint32_t aPlayerId) noexcept
{
    // Still catching up ourselves: they ask again until they get everything
    if (!IsSharing(kShareCatchUp) || m_isCatchingUp)
        return;

    // Bring what we know up to date first, a discovery from the last second counts too
    FindMarkers();
    PollMarkers(false);
    PollEffects(false);
    PollWords(false);

    if (IsShared(kShareKeys))
    {
        Map<uint32_t, uint32_t> keys;
        const Inventory cInventory = PlayerCharacter::Get()->GetInventory([](TESForm& aForm) { return aForm.formType == FormType::KeyMaster; });
        for (const auto& cEntry : cInventory.Entries)
        {
            if (cEntry.Count > 0)
                keys[m_world.GetModSystem().GetGameId(cEntry.BaseId)] = 0;
        }
        // Handed in or dropped since, but the party found them
        for (const uint32_t cFormId : m_sharedKeys)
            keys[cFormId] = 0;
        Send(SharedProgressKind::Keys, keys, aPlayerId);
    }

    if (IsShared(kShareMapDiscoveries))
        Send(SharedProgressKind::Markers, m_markers, aPlayerId);
    if (IsShared(kShareAlchemy))
        Send(SharedProgressKind::Effects, m_effects, aPlayerId);

    if (IsShared(kShareWordsOfPower))
    {
        Map<uint32_t, uint32_t> words;
        for (const uint32_t cFormId : m_words)
            words[cFormId] = 0;
        Send(SharedProgressKind::Words, words, aPlayerId);
    }

    if (IsShared(kShareUnlocks))
    {
        Map<uint32_t, uint32_t> unlocks;
        for (const uint32_t cFormId : m_unlocks)
            unlocks[cFormId] = 0;
        Send(SharedProgressKind::Unlocks, unlocks, aPlayerId);
    }

    size_t questCount = 0;
    if (IsShared(kShareQuests))
    {
        Map<uint32_t, uint32_t> quests;
        for (TESQuest* pQuest : ModManager::Get()->quests)
        {
            if (!pQuest || pQuest->type == TESQuest::Type::None || (pQuest->type == TESQuest::Type::Miscellaneous && !IsShared(kShareMiscQuests)))
                continue;

            const bool cCompleted = (pQuest->flags & TESQuest::Flags::Completed) != 0;
            if (pQuest->currentStage == 0 || (pQuest->flags & TESQuest::Flags::Failed) || (pQuest->IsStopped() && !cCompleted))
                continue;
            if (pQuest->formID == kUnboundQuest || QuestService::IsNonSyncableQuest(pQuest))
                continue;

            quests[pQuest->formID] = pQuest->currentStage | (cCompleted ? SharedProgressPayload::kQuestCompleted : 0);
        }
        questCount = quests.size();
        Send(SharedProgressKind::Quests, quests, aPlayerId);
    }

    // While the leader waits for the party's progress too (both loaded a save), this isn't all of it yet: without Done
    // they ask again. Other members do say so, or two players who wait for each other would never be done.
    if (!m_receivesAll || !m_world.GetPartyService().IsLeader())
    {
        SharedProgressRequest done;
        done.TargetId = aPlayerId;
        done.Payload.Kind = SharedProgressKind::Done;
        m_transport.Send(done);
    }

    spdlog::info(
        "[SharedProgressService]: sent the party's progress to player {}: {} markers, {} ingredients, {} words, {} locks, {} quests", aPlayerId, m_markers.size(), m_effects.size(),
        m_words.size(), m_unlocks.size(), questCount);
}

void SharedProgressService::OnNotify(const NotifySharedProgress& acMessage) noexcept
{
    m_incoming.push_back({acMessage.Username, acMessage.PlayerId, acMessage.Payload});
}

void SharedProgressService::OnUpdate(const UpdateEvent&) noexcept
{
    UpdateBlocklist();
    UpdateCatchingUp();

    if (!m_transport.IsOnline() || !m_world.GetPartyService().IsInParty() || !IsPlayerInWorld())
        return;

    const auto cNow = std::chrono::steady_clock::now();

    if (cNow >= m_nextPoll)
    {
        m_nextPoll = cNow + kPollInterval;

        const bool cBaseline = !m_hasBaseline;
        m_hasBaseline = true;
        FindMarkers();
        PollMarkers(cBaseline);
        PollEffects(cBaseline);
        PollWords(cBaseline);
        PollNews(PlayerCharacter::Get(), cBaseline);
        ApplyPendingUnlocks();
    }

    if (!m_hasBaseline)
        return;

    if (m_asksLeft > 0 && cNow >= m_nextAsk)
    {
        // Without catching up nobody answers, but the server still has to know that we may be at earlier quest stages
        m_asksLeft = IsShared(kShareCatchUp) ? m_asksLeft - 1 : 0;
        m_nextAsk = cNow + kAskInterval;
        SharedProgressRequest request;
        request.Payload.Kind = SharedProgressKind::Ask;
        m_transport.Send(request);
    }
    else if (m_receivesAll && m_asksLeft == 0 && cNow >= m_nextAsk)
        m_receivesAll = false; // nobody answered

    while (!m_incoming.empty())
    {
        const Incoming cIncoming = std::move(m_incoming.front());
        m_incoming.pop_front();
        Apply(cIncoming);
    }

    // Quest scripts don't run while the game is paused
    if (cNow >= m_nextQuest && UI::Get()->numPausesGame == 0)
    {
        m_nextQuest = cNow + kQuestInterval;
        ApplyNextQuest();
        UpdateCatchingUp();
    }
}

void SharedProgressService::FindMarkers() noexcept
{
    const auto cAdd = [this](TESObjectCELL* apCell)
    {
        if (!apCell)
            return;
        BSSpinLockGuard _(apCell->lock);
        for (TESObjectREFR* pRef : apCell->GetRefsByFormTypes({FormType::Static}))
        {
            if (pRef->baseForm->formID == kMapMarkerBase && !pRef->IsTemporary())
                m_markerRefs.insert(pRef->formID);
        }
    };

    if (m_marksDirty)
    {
        m_marksDirty = false;
        for (TESWorldSpace* pWorldSpace : ModManager::Get()->GetForms<TESWorldSpace>(FormType::WorldSpace))
        {
            if (pWorldSpace)
                cAdd(pWorldSpace->persistentCell);
        }
        spdlog::info("[SharedProgressService]: found {} map markers", m_markerRefs.size());
    }

    // Persistent references move to the cell they stand in while it's loaded. Only attached cells: the others may still
    // be filled by a loading thread.
    if (!m_cellsDirty)
        return;
    m_cellsDirty = false;
    const GridCellArray* pCells = TES::Get()->cells;
    if (!pCells || !pCells->arr || !PlayerCharacter::Get()->GetWorldSpace())
        return;
    for (uint32_t i = 0; i < pCells->dimension * pCells->dimension; ++i)
    {
        if (pCells->arr[i] && pCells->arr[i]->IsAttached())
            cAdd(pCells->arr[i]);
        else
            m_cellsDirty = true; // look again once it's there
    }
}

void SharedProgressService::PollMarkers(bool aBaseline) noexcept
{
    if (aBaseline)
        m_markers.clear();

    Map<uint32_t, uint32_t> found;
    for (const uint32_t cFormId : m_markerRefs)
    {
        const auto cKnown = m_markers.find(cFormId);
        if (cKnown != m_markers.end() && cKnown->second == SharedProgressPayload::kMarkerCanTravel)
            continue;

        TESObjectREFR* pMarker = MarkerById(cFormId);
        if (!pMarker || !IsMarkerVisible(pMarker))
            continue;

        const uint32_t cValue = CanTravelToMarker(pMarker) ? SharedProgressPayload::kMarkerCanTravel : 0;
        if (cKnown != m_markers.end() && cKnown->second == cValue)
            continue;

        found[cFormId] = cValue;
    }

    for (const auto& [formId, value] : found)
        m_markers[formId] = value;

    if (!aBaseline && !found.empty() && IsSharing(kShareMapDiscoveries))
    {
        spdlog::info("[SharedProgressService]: sharing {} map marker(s)", found.size());
        Send(SharedProgressKind::Markers, found);
    }
}

void SharedProgressService::PollEffects(bool aBaseline) noexcept
{
    if (aBaseline)
        m_effects.clear();

    Map<uint32_t, uint32_t> learned;
    for (const IngredientItem* pIngredient : ModManager::Get()->GetForms<IngredientItem>(FormType::Ingredient))
    {
        if (!pIngredient || pIngredient->knownEffects == 0)
            continue;
        uint32_t& known = m_effects[pIngredient->formID];
        if ((pIngredient->knownEffects & ~known) == 0)
            continue;
        known |= pIngredient->knownEffects;
        learned[pIngredient->formID] = known;
    }

    if (!aBaseline && !learned.empty() && IsSharing(kShareAlchemy))
    {
        spdlog::info("[SharedProgressService]: sharing effects of {} ingredient(s)", learned.size());
        Send(SharedProgressKind::Effects, learned);
    }
}

void SharedProgressService::PollWords(bool aBaseline) noexcept
{
    if (aBaseline)
        m_words.clear();

    Map<uint32_t, uint32_t> learned;
    for (const TESForm* pWord : ModManager::Get()->GetForms<TESForm>(FormType::WordOfPower))
    {
        if (pWord && (pWord->flags & TESForm::PLAYER_KNOWS) && m_words.insert(pWord->formID).second)
            learned[pWord->formID] = 0;
    }

    if (!aBaseline && !learned.empty() && IsSharing(kShareWordsOfPower))
    {
        spdlog::info("[SharedProgressService]: sharing {} word(s) of power", learned.size());
        Send(SharedProgressKind::Words, learned);
    }
}

void SharedProgressService::PollNews(PlayerCharacter* apPlayer, bool aBaseline) noexcept
{
    const uint32_t cLevel = apPlayer->GetLevel();
    if (!aBaseline && cLevel > m_level)
        SendNews(SharedProgressKind::NewsLevel, "", 0, cLevel);
    m_level = cLevel;

    if (aBaseline)
        m_spells.clear();
    for (uint32_t i = 0; i < apPlayer->addedSpells.size; ++i)
    {
        const auto* pSpell = reinterpret_cast<const SpellItem*>(apPlayer->addedSpells.Get(i));
        // unk6C[2] is the spell type, 0 for ones from spell tomes (not powers, abilities or diseases)
        if (!pSpell || pSpell->IsTemporary() || pSpell->unk6C[2] != 0 || !m_spells.insert(pSpell->formID).second)
            continue;
        if (!aBaseline && *NameOf(pSpell))
            SendNews(SharedProgressKind::NewsSpell, NameOf(pSpell), pSpell->formID);
    }

    const auto* pLocation = reinterpret_cast<const BGSLocation*>(apPlayer->GetCurrentLocation());
    const uint32_t cLocationId = pLocation ? pLocation->formID : 0;
    const bool cCleared = pLocation && pLocation->isCleared;
    if (cLocationId != m_locationId)
    {
        if (!aBaseline && pLocation && IsDungeon(pLocation) && *NameOf(pLocation))
        {
            const auto cNow = std::chrono::steady_clock::now();
            const auto cLast = m_enteredTimes.find(cLocationId);
            if (cLast == m_enteredTimes.end() || cNow - cLast->second > kEnteredInterval)
                SendNews(SharedProgressKind::NewsEntered, NameOf(pLocation), cLocationId);
            m_enteredTimes[cLocationId] = cNow;
        }
    }
    else if (!aBaseline && cCleared && !m_locationCleared && *NameOf(pLocation))
        SendNews(SharedProgressKind::NewsCleared, NameOf(pLocation), cLocationId);
    m_locationId = cLocationId;
    m_locationCleared = cCleared;
}

void SharedProgressService::Apply(const Incoming& acIncoming) noexcept
{
    const SharedProgressPayload& cPayload = acIncoming.Payload;
    switch (cPayload.Kind)
    {
    case SharedProgressKind::Ask: Answer(acIncoming.PlayerId); return;
    case SharedProgressKind::Done:
        if (m_receivesAll)
        {
            spdlog::info("[SharedProgressService]: received the party's progress, {} quests to bring up to date", m_finishedQuests.size() + m_runningQuests.size());
            SharedProgressHud("You caught up with your party's progress");
        }
        m_asksLeft = 0;
        m_receivesAll = false;
        return;
    case SharedProgressKind::NewsLevel:
    case SharedProgressKind::NewsSpell:
    case SharedProgressKind::NewsEntered:
    case SharedProgressKind::NewsCleared: ApplyNews(acIncoming); return;
    default: break;
    }

    for (const SharedProgressEntry& cEntry : cPayload.Entries)
    {
        const uint32_t cFormId = m_world.GetModSystem().GetGameId(cEntry.Id);
        if (cFormId == 0)
            continue; // from a mod we don't have

        switch (cPayload.Kind)
        {
        case SharedProgressKind::Quests:
        {
            (cEntry.Value & SharedProgressPayload::kQuestCompleted ? m_finishedQuests : m_runningQuests).push_back({cFormId, static_cast<uint16_t>(cEntry.Value)});
            std::scoped_lock _(m_questLock);
            m_partyQuests[cFormId] = cEntry.Value;
            m_isCatchingUp = true;
            break;
        }
        case SharedProgressKind::Keys: ApplyKey(cFormId, acIncoming); break;
        case SharedProgressKind::Markers: ApplyMarker(cFormId, cEntry.Value); break;
        case SharedProgressKind::Unlocks:
            m_unlocks.insert(cFormId);
            m_pendingUnlocks.insert(cFormId);
            break;
        case SharedProgressKind::Effects: ApplyEffects(cFormId, cEntry.Value); break;
        case SharedProgressKind::Words: ApplyWord(cFormId, acIncoming); break;
        default: break;
        }
    }
}

void SharedProgressService::ApplyKey(uint32_t aFormId, const Incoming& acIncoming) noexcept
{
    TESForm* pKey = FormOfType(aFormId, FormType::KeyMaster);
    if (!pKey)
        return;

    m_sharedKeys.insert(aFormId);

    PlayerCharacter* pPlayer = PlayerCharacter::Get();
    if (pPlayer->GetItemCountInInventory(pKey) > 0)
        return;

    Inventory::Entry entry{};
    if (!m_world.GetModSystem().GetServerModId(aFormId, entry.BaseId))
        return;
    entry.Count = 1;
    pPlayer->AddOrRemoveItem(entry);

    spdlog::info("[SharedProgressService]: got key {:X} from {}", aFormId, acIncoming.Username.c_str());
    if (!m_receivesAll)
        SharedProgressHud(fmt::format("{} found {}", acIncoming.Username.c_str(), *NameOf(pKey) ? NameOf(pKey) : "a key"));
}

void SharedProgressService::ApplyMarker(uint32_t aFormId, uint32_t aValue) noexcept
{
    TESObjectREFR* pMarker = MarkerById(aFormId);
    if (!pMarker)
        return;

    const bool cCanTravel = aValue == SharedProgressPayload::kMarkerCanTravel;
    if (IsMarkerVisible(pMarker) && (!cCanTravel || CanTravelToMarker(pMarker)))
        return;

    m_markerRefs.insert(aFormId);
    m_markers[aFormId] = cCanTravel ? SharedProgressPayload::kMarkerCanTravel : 0;
    AddMarkerToMap(pMarker, cCanTravel);
    spdlog::info("[SharedProgressService]: map marker {:X} added, fast travel: {}", aFormId, cCanTravel);
}

void SharedProgressService::ApplyEffects(uint32_t aFormId, uint32_t aEffects) noexcept
{
    auto* pIngredient = reinterpret_cast<IngredientItem*>(FormOfType(aFormId, FormType::Ingredient));
    if (!pIngredient)
        return;

    const uint16_t cNew = static_cast<uint16_t>(aEffects & ((1 << IngredientItem::kEffectCount) - 1) & ~pIngredient->knownEffects);
    if (cNew == 0)
        return;

    m_effects[aFormId] |= cNew;
    pIngredient->knownEffects |= cNew;
    pIngredient->MarkChanged(IngredientItem::kChangeUse);
    spdlog::info("[SharedProgressService]: learned effects {:X} of ingredient {:X}", cNew, aFormId);
}

void SharedProgressService::ApplyWord(uint32_t aFormId, const Incoming& acIncoming) noexcept
{
    TESForm* pWord = FormOfType(aFormId, FormType::WordOfPower);
    if (!pWord || (pWord->flags & TESForm::PLAYER_KNOWS))
        return;

    // Word walls do the same: give the shout, then teach the word. Unlocking it still takes a dragon soul.
    m_words.insert(aFormId);
    for (TESShout* pShout : ModManager::Get()->GetForms<TESShout>(FormType::Shout))
    {
        if (!pShout || std::none_of(std::begin(pShout->variations), std::end(pShout->variations), [pWord](const auto& acVariation) { return acVariation.pWord == pWord; }))
            continue;

        PlayerCharacter::Get()->AddShout(pShout);
        if (!m_receivesAll)
            SharedProgressHud(fmt::format("{} learned a word of {}", acIncoming.Username.c_str(), NameOf(pShout)));
        break;
    }
    pWord->flags |= TESForm::PLAYER_KNOWS;
    pWord->MarkChanged(1); // form flags
    spdlog::info("[SharedProgressService]: learned word of power {:X}", aFormId);
}

void SharedProgressService::ApplyNews(const Incoming& acIncoming) const noexcept
{
    const SharedProgressPayload& cPayload = acIncoming.Payload;
    const char* cpName = acIncoming.Username.c_str();
    const char* cpText = cPayload.Text.c_str();
    const SharedProgressEntry cEntry = cPayload.Entries.empty() ? SharedProgressEntry{} : cPayload.Entries.front();

    if (cPayload.Kind == SharedProgressKind::NewsLevel)
        SharedProgressHud(fmt::format("{} reached level {}", cpName, cEntry.Value));
    else if (cPayload.Kind == SharedProgressKind::NewsSpell)
        SharedProgressHud(fmt::format("{} learned {}", cpName, cpText));
    else
    {
        // We're there with them
        const uint32_t cLocationId = m_world.GetModSystem().GetGameId(cEntry.Id);
        if (cLocationId != 0 && cLocationId == m_locationId)
            return;
        SharedProgressHud(fmt::format("{} {} {}", cpName, cPayload.Kind == SharedProgressKind::NewsEntered ? "entered" : "cleared", cpText));
    }
}

void SharedProgressService::ApplyPendingUnlocks() noexcept
{
    Vector<uint32_t> done;
    for (const uint32_t cFormId : m_pendingUnlocks)
    {
        auto* pObject = Cast<TESObjectREFR>(TESForm::GetById(cFormId));
        TESObjectCELL* pCell = pObject ? pObject->GetParentCellEx() : nullptr;
        if (!pCell || !pCell->IsAttached())
            continue;

        done.push_back(cFormId);
        Lock* pLock = pObject->GetLock();
        if (!pLock || !pLock->IsLocked())
            continue;

        // The player may have tried this lock, but it's not them who opened it
        if (m_lastActivated == cFormId)
            m_lastActivated = 0;
        pLock->SetLock(false);
        pObject->LockChange();
        spdlog::info("[SharedProgressService]: unlocked {:X}", cFormId);
        // ObjectService tells the server, which otherwise locks it again for whoever comes here next
        m_world.GetRunner().Trigger(LockChangeEvent(cFormId, false, pLock->lockLevel));
    }

    for (const uint32_t cFormId : done)
        m_pendingUnlocks.erase(cFormId);
}

void SharedProgressService::ApplyNextQuest() noexcept
{
    while (!m_finishedQuests.empty() || !m_runningQuests.empty())
    {
        auto& queue = m_finishedQuests.empty() ? m_runningQuests : m_finishedQuests;
        const PendingQuest cNext = queue.front();
        queue.pop_front();

        auto* pQuest = Cast<TESQuest>(TESForm::GetById(cNext.FormId));
        if (!pQuest || pQuest->formID == kUnboundQuest || QuestService::IsNonSyncableQuest(pQuest))
            continue;
        if ((pQuest->flags & TESQuest::Flags::Completed) || pQuest->currentStage >= cNext.Stage)
            continue;

        m_catchUpEnd = std::chrono::steady_clock::now() + kCatchUpTail;

        ScopedQuestOverride _;
        const uint16_t cPrevious = pQuest->currentStage;
        const bool cReached = pQuest->ScriptSetStage(cNext.Stage);
        spdlog::info("[SharedProgressService]: quest {:X} ({}) brought from stage {} to {}: {}", pQuest->formID, pQuest->idName.AsAscii(), cPrevious, cNext.Stage, cReached ? "done" : "refused");
        return;
    }
}
