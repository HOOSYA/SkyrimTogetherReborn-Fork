#include <Messages/SharedProgressRequest.h>
#include <TiltedCore/Serialization.hpp>

void SharedProgressRequest::SerializeRaw(TiltedPhoques::Buffer::Writer& aWriter) const noexcept
{
    Serialization::WriteVarInt(aWriter, TargetId);
    Payload.Serialize(aWriter);
}

void SharedProgressRequest::DeserializeRaw(TiltedPhoques::Buffer::Reader& aReader) noexcept
{
    ClientMessage::DeserializeRaw(aReader);

    TargetId = Serialization::ReadVarInt(aReader) & 0xFFFFFFFF;
    Payload.Deserialize(aReader);
}
