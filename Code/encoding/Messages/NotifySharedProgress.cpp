#include <Messages/NotifySharedProgress.h>
#include <TiltedCore/Serialization.hpp>

void NotifySharedProgress::SerializeRaw(TiltedPhoques::Buffer::Writer& aWriter) const noexcept
{
    Serialization::WriteVarInt(aWriter, PlayerId);
    Serialization::WriteString(aWriter, Username);
    Payload.Serialize(aWriter);
}

void NotifySharedProgress::DeserializeRaw(TiltedPhoques::Buffer::Reader& aReader) noexcept
{
    ServerMessage::DeserializeRaw(aReader);

    PlayerId = Serialization::ReadVarInt(aReader) & 0xFFFFFFFF;
    Username = Serialization::ReadString(aReader);
    Payload.Deserialize(aReader);
}
