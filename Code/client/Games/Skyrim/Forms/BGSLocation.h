#pragma once

#include <Forms/TESForm.h>
#include <Components/BGSKeywordForm.h>
#include <Components/TESFullName.h>

struct BGSLocation : TESForm
{
    TESFullName fullName;
    BGSKeywordForm keywords;
    uint8_t pad48[0xEC - 0x48];
    bool isCleared; // 0xEC
    bool wasEverCleared;
    uint16_t padEE;
};

static_assert(offsetof(BGSLocation, keywords) == 0x30);
static_assert(offsetof(BGSLocation, isCleared) == 0xEC);
static_assert(sizeof(BGSLocation) == 0xF0);
