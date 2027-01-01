#pragma once

#include "Message.h"

#include <Structs/SharedProgressTypes.h>

// Something the local player found or learned, for the rest of the party (see NotifySharedProgress).
struct SharedProgressRequest final : ClientMessage
{
    static constexpr ClientOpcode Opcode = kSharedProgressRequest;

    SharedProgressRequest()
        : ClientMessage(Opcode)
    {
    }

    virtual ~SharedProgressRequest() = default;

    void SerializeRaw(TiltedPhoques::Buffer::Writer& aWriter) const noexcept override;
    void DeserializeRaw(TiltedPhoques::Buffer::Reader& aReader) noexcept override;

    bool operator==(const SharedProgressRequest& acRhs) const noexcept { return GetOpcode() == acRhs.GetOpcode() && TargetId == acRhs.TargetId && Payload == acRhs.Payload; }

    // Only for this party member (an answer to their Ask), 0 for the whole party.
    uint32_t TargetId{};
    SharedProgressPayload Payload{};
};
