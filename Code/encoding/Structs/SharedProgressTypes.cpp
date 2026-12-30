#include <Structs/SharedProgressTypes.h>
#include <TiltedCore/Serialization.hpp>

using TiltedPhoques::Serialization;

void SharedProgressPayload::Serialize(TiltedPhoques::Buffer::Writer& aWriter) const noexcept
{
    aWriter.WriteBits(static_cast<uint8_t>(Kind), 8);
    Serialization::WriteVarInt(aWriter, Entries.size());
    for (const auto& cEntry : Entries)
    {
        cEntry.Id.Serialize(aWriter);
        Serialization::WriteVarInt(aWriter, cEntry.Value);
    }
    Serialization::WriteString(aWriter, Text);
}

void SharedProgressPayload::Deserialize(TiltedPhoques::Buffer::Reader& aReader) noexcept
{
    uint64_t kind = 0;
    aReader.ReadBits(kind, 8);
    Kind = kind < static_cast<uint64_t>(SharedProgressKind::Count) ? static_cast<SharedProgressKind>(kind) : SharedProgressKind::Count;

    Entries.clear();
    Text.clear();
    const uint64_t cCount = Serialization::ReadVarInt(aReader);
    if (cCount > kMaxEntries)
    {
        // Broken or hostile
        Kind = SharedProgressKind::Count;
        return;
    }

    Entries.reserve(static_cast<size_t>(cCount));
    for (uint64_t i = 0; i < cCount; ++i)
    {
        SharedProgressEntry entry;
        entry.Id.Deserialize(aReader);
        entry.Value = Serialization::ReadVarInt(aReader) & 0xFFFFFFFF;
        Entries.push_back(entry);
    }
    Text = Serialization::ReadString(aReader);
}

uint32_t SharedProgressPayload::GetFeature() const noexcept
{
    switch (Kind)
    {
    case SharedProgressKind::Ask:
    case SharedProgressKind::Done: return kShareCatchUp;
    case SharedProgressKind::Quests: return kShareQuests;
    case SharedProgressKind::Keys: return kShareKeys;
    case SharedProgressKind::Markers: return kShareMapDiscoveries;
    case SharedProgressKind::Unlocks: return kShareUnlocks;
    case SharedProgressKind::Effects: return kShareAlchemy;
    case SharedProgressKind::Words: return kShareWordsOfPower;
    case SharedProgressKind::NewsLevel:
    case SharedProgressKind::NewsSpell:
    case SharedProgressKind::NewsEntered:
    case SharedProgressKind::NewsCleared: return kShareNews;
    default: return 0;
    }
}
