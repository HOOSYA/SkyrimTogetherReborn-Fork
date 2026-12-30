#pragma once

#include <Events/EventDispatcher.h>
#include <Games/Events.h>
#include <Structs/SharedProgressTypes.h>

#include <deque>

struct World;
struct TransportService;
struct UpdateEvent;
struct ActivateEvent;
struct LockChangeEvent;
struct DisconnectedEvent;
struct PartyJoinedEvent;
struct PartyLeftEvent;
struct NotifySharedProgress;
struct TESQuest;
struct PlayerCharacter;

/**
 * @brief Shared progress: what one party member finds or learns, the whole party gets.
 *
 * Keys, map discoveries, picked locks, ingredient effects and words of power are given to the other members as they
 * happen, along with news (level ups, spells, dungeons). Live quest changes are QuestService's.
 *
 * Sending: keys come from the container changed event, locks from the lock hook (only ones the player activated, NPCs
 * open their shops too). The rest has no event that says what changed, so it's compared with what we knew a moment ago.
 * That starts over after a load, so an older save doesn't count as news. Only what's gained while in a party is sent.
 *
 * Applying: in OnUpdate, once the player is in the world. What we apply is marked as known first, so it isn't sent back.
 * A lock in a place that isn't loaded waits until it is.
 *
 * Catching up: a player who joins the party or loads a save asks for what the party has, and gets it from the leader's
 * game. For quests that's the furthest stage of each. Its fragment runs like any other, and what it starts in turn is
 * kept to ourselves (IsCatchingUp), since the party is past it. Quests only move forward, finished ones are left alone.
 */
struct SharedProgressService final : BSTEventSink<TESContainerChangedEvent>, BSTEventSink<TESLoadGameEvent>
{
    SharedProgressService(World& aWorld, entt::dispatcher& aDispatcher, TransportService& aTransport) noexcept;
    ~SharedProgressService() noexcept override;

    TP_NOCOPYMOVE(SharedProgressService);

    // Whether quests are being brought up to the party's, so changes here aren't progress to share.
    [[nodiscard]] bool IsCatchingUp() const noexcept;
    // Whether the server's settings keep this quest from being shared.
    [[nodiscard]] bool IsBlocklisted(TESQuest* apQuest) noexcept;

    BSTEventResult OnEvent(const TESContainerChangedEvent*, const EventDispatcher<TESContainerChangedEvent>*) override;
    BSTEventResult OnEvent(const TESLoadGameEvent*, const EventDispatcher<TESLoadGameEvent>*) override;

private:
    struct Incoming
    {
        String Username{};
        uint32_t PlayerId{};
        SharedProgressPayload Payload{};
    };

    void OnUpdate(const UpdateEvent&) noexcept;
    void OnDisconnected(const DisconnectedEvent&) noexcept;
    void OnPartyJoined(const PartyJoinedEvent& acEvent) noexcept;
    void OnPartyLeft(const PartyLeftEvent&) noexcept;
    void OnActivate(const ActivateEvent& acEvent) noexcept;
    void OnLockChange(const LockChangeEvent& acEvent) noexcept;
    void OnNotify(const NotifySharedProgress& acMessage) noexcept;

    void Reset() noexcept;
    [[nodiscard]] bool IsShared(uint32_t aFeature) const noexcept;
    [[nodiscard]] bool IsSharing(uint32_t aFeature) const noexcept;

    void Send(SharedProgressKind aKind, const Map<uint32_t, uint32_t>& acForms, uint32_t aTargetId = 0) const noexcept;
    void SendNews(SharedProgressKind aKind, const char* acpText, uint32_t aFormId = 0, uint32_t aValue = 0) const noexcept;
    void AskForProgress() noexcept;
    void Answer(uint32_t aPlayerId) noexcept;

    // Compare with what we knew and send what's new. With aBaseline, only remember it.
    void PollMarkers(bool aBaseline) noexcept;
    void PollEffects(bool aBaseline) noexcept;
    void PollWords(bool aBaseline) noexcept;
    void PollNews(PlayerCharacter* apPlayer, bool aBaseline) noexcept;
    void FindMarkers() noexcept;

    void Apply(const Incoming& acIncoming) noexcept;
    void ApplyKey(uint32_t aFormId, const Incoming& acIncoming) noexcept;
    void ApplyMarker(uint32_t aFormId, uint32_t aValue) noexcept;
    void ApplyEffects(uint32_t aFormId, uint32_t aEffects) noexcept;
    void ApplyWord(uint32_t aFormId, const Incoming& acIncoming) noexcept;
    void ApplyNews(const Incoming& acIncoming) const noexcept;
    void ApplyPendingUnlocks() noexcept;
    void ApplyNextQuest() noexcept;

    World& m_world;
    TransportService& m_transport;

    std::deque<Incoming> m_incoming{};

    // Known on this side, by form id
    TiltedPhoques::Set<uint32_t> m_markerRefs{};
    Map<uint32_t, uint32_t> m_markers{}; // on the map -> can be fast traveled to
    Map<uint32_t, uint32_t> m_effects{};
    TiltedPhoques::Set<uint32_t> m_words{};
    TiltedPhoques::Set<uint32_t> m_spells{};
    TiltedPhoques::Set<uint32_t> m_sharedKeys{};
    TiltedPhoques::Set<uint32_t> m_unlocks{};
    TiltedPhoques::Set<uint32_t> m_pendingUnlocks{};
    uint32_t m_level{};
    uint32_t m_locationId{};
    bool m_locationCleared{};
    uint32_t m_lastActivated{};

    bool m_hasBaseline{};
    bool m_marksDirty{true};
    std::chrono::steady_clock::time_point m_nextPoll{};

    // Catching up
    struct PendingQuest
    {
        uint32_t FormId{};
        uint16_t Stage{};
    };
    std::deque<PendingQuest> m_finishedQuests{}; // applied before the running ones, which they may start
    std::deque<PendingQuest> m_runningQuests{};
    uint32_t m_asksLeft{};
    bool m_receivesAll{};
    std::chrono::steady_clock::time_point m_nextAsk{};
    std::chrono::steady_clock::time_point m_nextQuest{};
    std::chrono::steady_clock::time_point m_catchUpEnd{};

    String m_blocklistText{};
    TiltedPhoques::Set<String> m_blocklist{};

    entt::scoped_connection m_updateConnection;
    entt::scoped_connection m_disconnectedConnection;
    entt::scoped_connection m_partyJoinedConnection;
    entt::scoped_connection m_partyLeftConnection;
    entt::scoped_connection m_activateConnection;
    entt::scoped_connection m_lockChangeConnection;
    entt::scoped_connection m_notifyConnection;
};
