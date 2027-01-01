#pragma once

#include <Structs/GameId.h>

#include <TiltedCore/Buffer.hpp>
#include <TiltedCore/Stl.hpp>

using TiltedPhoques::String;
using TiltedPhoques::Vector;

// Shared progress: what one party member finds or learns, the whole party gets.

// Which parts are on. The server decides (SharedProgress:* settings) and tells clients in ServerSettings.
enum SharedProgressFeature : uint32_t
{
    kShareQuests = 1 << 0,
    kShareMiscQuests = 1 << 1,
    kShareKeys = 1 << 2,
    kShareMapDiscoveries = 1 << 3,
    kShareUnlocks = 1 << 4,
    kShareAlchemy = 1 << 5,
    kShareWordsOfPower = 1 << 6,
    kShareNews = 1 << 7,
    kShareCatchUp = 1 << 8,
};

enum class SharedProgressKind : uint8_t
{
    Ask,          // send me what the party has so far. The server passes it to the leader (PlayerId: who asks)
    Done,         // that was all of it
    Quests,       // quests: the furthest stage | kQuestCompleted. Only sent to answer Ask, QuestService syncs live changes
    Keys,         // key forms
    Markers,      // map marker references: kMarkerCanTravel or 0
    Unlocks,      // door and container references whose lock was opened
    Effects,      // ingredients: a bit for each known effect
    Words,        // words of power
    NewsLevel,    // Value of the only entry: the new level
    NewsSpell,    // Text: the spell
    NewsEntered,  // Text: the place, and its location as the only entry
    NewsCleared,  // same
    Count
};

struct SharedProgressEntry
{
    bool operator==(const SharedProgressEntry& acRhs) const noexcept { return Id == acRhs.Id && Value == acRhs.Value; }

    GameId Id{};
    uint32_t Value{};
};

struct SharedProgressPayload
{
    static constexpr uint32_t kQuestCompleted = 1 << 16;
    static constexpr uint32_t kMarkerCanTravel = 1;
    // More entries than this go in several messages.
    static constexpr size_t kMaxEntries = 256;

    bool operator==(const SharedProgressPayload& acRhs) const noexcept { return Kind == acRhs.Kind && Entries == acRhs.Entries && Text == acRhs.Text; }

    void Serialize(TiltedPhoques::Buffer::Writer& aWriter) const noexcept;
    void Deserialize(TiltedPhoques::Buffer::Reader& aReader) noexcept;

    // The setting this kind depends on, 0 for Count.
    [[nodiscard]] uint32_t GetFeature() const noexcept;

    SharedProgressKind Kind{SharedProgressKind::Count};
    Vector<SharedProgressEntry> Entries{};
    String Text{};
};
