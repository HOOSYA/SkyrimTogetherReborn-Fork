#include <Services/SharedProgressService.h>

#include <Components.h>
#include <GameServer.h>
#include <World.h>

#include <Messages/NotifySharedProgress.h>
#include <Messages/SharedProgressRequest.h>

#include <Setting.h>

namespace
{
Console::Setting bQuests{"SharedProgress:bQuests", "Quests started, advanced or finished by one party member do so for the whole party", true};
Console::Setting bMiscQuests{"SharedProgress:bMiscQuests", "Also share the journal's miscellaneous quests (needs bQuests)", true};
Console::Setting bKeys{"SharedProgress:bKeys", "Keys one party member picks up are copied to the whole party", true};
Console::Setting bMapDiscoveries{"SharedProgress:bMapDiscoveries", "Places one party member discovers appear on everyone's map, with fast travel", true};
Console::Setting bUnlocks{"SharedProgress:bUnlocks", "Doors and containers one party member unlocks are unlocked for everyone, wherever they are", true};
Console::Setting bAlchemy{"SharedProgress:bAlchemy", "Ingredient effects one party member learns are known to everyone", true};
Console::Setting bWordsOfPower{"SharedProgress:bWordsOfPower", "Words of power one party member learns are taught to everyone (each still spends their own dragon souls)", true};
Console::Setting bNews{"SharedProgress:bNews", "Tell the party about level ups, learned spells, and dungeons entered or cleared", true};
Console::Setting bCatchUp{"SharedProgress:bCatchUp", "Players who join the party or load a save get the progress the party already has. It changes their save", true};
Console::StringSetting sQuestBlocklist{"SharedProgress:sQuestBlocklist", "Quests that are never shared: editor ids or hex form ids, separated by commas", ""};

// Names of spells and places; anything longer isn't one.
constexpr size_t kMaxTextLength = 128;
} // namespace

SharedProgressService::SharedProgressService(World& aWorld, entt::dispatcher& aDispatcher) noexcept
    : m_world(aWorld)
    , m_requestConnection(aDispatcher.sink<PacketEvent<SharedProgressRequest>>().connect<&SharedProgressService::OnRequest>(this))
{
}

uint32_t SharedProgressService::GetFeatures() noexcept
{
    uint32_t features = 0;
    if (bQuests)
        features |= kShareQuests;
    if (bQuests && bMiscQuests)
        features |= kShareMiscQuests;
    if (bKeys)
        features |= kShareKeys;
    if (bMapDiscoveries)
        features |= kShareMapDiscoveries;
    if (bUnlocks)
        features |= kShareUnlocks;
    if (bAlchemy)
        features |= kShareAlchemy;
    if (bWordsOfPower)
        features |= kShareWordsOfPower;
    if (bNews)
        features |= kShareNews;
    if (bCatchUp)
        features |= kShareCatchUp;
    return features;
}

const char* SharedProgressService::GetQuestBlocklist() noexcept
{
    return sQuestBlocklist.c_str();
}

void SharedProgressService::OnRequest(const PacketEvent<SharedProgressRequest>& acPacket) const noexcept
{
    Player* pSender = acPacket.pPlayer;
    const SharedProgressRequest& cRequest = acPacket.Packet;
    const SharedProgressPayload& cPayload = cRequest.Payload;

    PartyService::Party* pParty = m_world.GetPartyService().GetPlayerParty(pSender);
    if (!pParty)
        return;

    // Whoever asks may have loaded an older save: stages the party reached before can be reached, and are news, again.
    // Members who have them ignore them.
    if (cPayload.Kind == SharedProgressKind::Ask)
        pParty->QuestStages.clear();

    if (!(GetFeatures() & cPayload.GetFeature()) || cPayload.Text.size() > kMaxTextLength)
        return;

    NotifySharedProgress notify;
    notify.PlayerId = pSender->GetId();
    notify.Username = pSender->GetUsername();
    notify.Payload = cPayload;

    if (cPayload.Kind == SharedProgressKind::Ask)
    {
        // The leader's game knows what the party has; when the leader asks, any other member's does.
        Player* pAnswers = nullptr;
        for (Player* pMember : pParty->Members)
        {
            if (pMember == pSender)
                continue;
            if (!pAnswers || pMember->GetId() == pParty->LeaderPlayerId)
                pAnswers = pMember;
        }
        if (pAnswers)
            pAnswers->Send(notify);
        return;
    }

    if (cRequest.TargetId == 0)
    {
        // Quests and Done only make sense as an answer
        if (cPayload.Kind != SharedProgressKind::Quests && cPayload.Kind != SharedProgressKind::Done)
            GameServer::Get()->SendToParty(notify, pSender->GetParty(), pSender);
        return;
    }

    if (!(GetFeatures() & kShareCatchUp))
        return;
    for (Player* pMember : pParty->Members)
    {
        if (pMember != pSender && pMember->GetId() == cRequest.TargetId)
            pMember->Send(notify);
    }
}
