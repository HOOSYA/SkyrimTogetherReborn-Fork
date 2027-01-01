#pragma once

#include <Events/PacketEvent.h>

struct World;
struct SharedProgressRequest;

/**
 * @brief Shared progress: passes what a party member finds or learns on to the rest of the party.
 *
 * The server keeps none of it. When a player joins the party or loads a save, they ask for what the party has so far;
 * the leader's game, whose world the party follows, answers through here (another member answers the leader).
 * Quests are synced live by QuestService; only catching up on them goes through here.
 */
struct SharedProgressService
{
    SharedProgressService(World& aWorld, entt::dispatcher& aDispatcher) noexcept;
    ~SharedProgressService() noexcept = default;

    TP_NOCOPYMOVE(SharedProgressService);

    // SharedProgressFeature bits that are on in the server's settings.
    [[nodiscard]] static uint32_t GetFeatures() noexcept;
    [[nodiscard]] static const char* GetQuestBlocklist() noexcept;

private:
    void OnRequest(const PacketEvent<SharedProgressRequest>& acPacket) const noexcept;

    World& m_world;

    entt::scoped_connection m_requestConnection;
};
