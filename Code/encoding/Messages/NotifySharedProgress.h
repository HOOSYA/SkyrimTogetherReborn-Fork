#pragma once

#include "Message.h"

#include <Structs/SharedProgressTypes.h>

// Something a party member found or learned (see SharedProgressRequest).
struct NotifySharedProgress final : ServerMessage
{
    static constexpr ServerOpcode Opcode = kNotifySharedProgress;

    NotifySharedProgress()
        : ServerMessage(Opcode)
    {
    }

    virtual ~NotifySharedProgress() = default;

    void SerializeRaw(TiltedPhoques::Buffer::Writer& aWriter) const noexcept override;
    void DeserializeRaw(TiltedPhoques::Buffer::Reader& aReader) noexcept override;

    bool operator==(const NotifySharedProgress& acRhs) const noexcept { return GetOpcode() == acRhs.GetOpcode() && PlayerId == acRhs.PlayerId && Username == acRhs.Username && Payload == acRhs.Payload; }

    uint32_t PlayerId{}; // the party member it comes from
    String Username{};
    SharedProgressPayload Payload{};
};
