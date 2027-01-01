#pragma once

#include <Misc/GameVM.h>

#include <atomic>
#include <shared_mutex>

struct TESForm;
struct TESObjectREFR;
struct PapyrusFunctionRegisterEvent;

/**
 * @brief Handles registering and executing Papyrus functions.
 */
struct PapyrusService
{
    PapyrusService(entt::dispatcher& aDispatcher) noexcept;
    ~PapyrusService() noexcept = default;

    TP_NOCOPYMOVE(PapyrusService);

    const void* Get(const String& acNamespace, const String& acFunction) const noexcept;

    void HandlePapyrusFunctionEvent(const PapyrusFunctionRegisterEvent&) noexcept;

private:
    // Filled while the game registers its functions, read from any thread that calls one
    mutable std::shared_mutex m_lock;
    Map<String, void*> m_functions;

    entt::scoped_connection m_papyrusFunctionRegisterConnection;
};

/**
 * @brief Finds a Papyrus function when it's first called, and looks again next time if it isn't registered yet.
 */
struct PapyrusLookup
{
    PapyrusLookup(const char* apScope, const char* apName) noexcept
        : m_pScope(apScope)
        , m_pName(apName)
    {
    }

    // For a caller that already looked the function up
    explicit PapyrusLookup(const void* apAddress) noexcept
        : m_pScope("")
        , m_pName("")
        , m_pFunction(apAddress)
    {
    }

    // Null while the function isn't registered
    const void* Resolve() const noexcept;

private:
    const char* m_pScope;
    const char* m_pName;
    mutable std::atomic<const void*> m_pFunction{nullptr};
    mutable std::atomic_flag m_reported = ATOMIC_FLAG_INIT;
};

template <class Return, class Type, class... Args> struct PapyrusFunction
{
    using TFunction = Return(__fastcall*)(BSScript::IVirtualMachine*, uint32_t, const Type*, Args...);

    PapyrusFunction(const char* apScope, const char* apName) noexcept
        : m_lookup(apScope, apName)
    {
    }

    PapyrusFunction(const void* apAddress) noexcept
        : m_lookup(apAddress)
    {
    }

    Return operator()(const Type* apThis, Args... args) const noexcept
    {
        const auto pFunction = reinterpret_cast<TFunction>(m_lookup.Resolve());
        if (!pFunction)
            return Return();

        return pFunction(GameVM::Get()->virtualMachine, 0, apThis, std::forward<Args>(args)...);
    }

private:
    PapyrusLookup m_lookup;
};

template <class Return, class... Args> struct GlobalPapyrusFunction
{
    using TFunction = Return(__fastcall*)(BSScript::IVirtualMachine*, Args...);

    GlobalPapyrusFunction(const char* apScope, const char* apName) noexcept
        : m_lookup(apScope, apName)
    {
    }

    GlobalPapyrusFunction(const void* apAddress) noexcept
        : m_lookup(apAddress)
    {
    }

    Return operator()(Args... args) const noexcept
    {
        const auto pFunction = reinterpret_cast<TFunction>(m_lookup.Resolve());
        if (!pFunction)
            return Return();

        return pFunction(GameVM::Get()->virtualMachine, std::forward<Args>(args)...);
    }

private:
    PapyrusLookup m_lookup;
};

struct RefrOrInventoryObj
{
    const TESObjectREFR* pRefr;
    TESForm* pInventoryForm;
    uint16_t itemCount;
};

template <class Return, class Type, class... Args> struct LatentPapyrusFunction
{
    using TFunction = Return(__fastcall*)(BSScript::IVirtualMachine*, uint32_t, const RefrOrInventoryObj&, Args...);

    LatentPapyrusFunction(const char* apScope, const char* apName) noexcept
        : m_lookup(apScope, apName)
    {
    }

    LatentPapyrusFunction(const void* apAddress) noexcept
        : m_lookup(apAddress)
    {
    }

    Return operator()(const Type* apThis, Args... args) const noexcept
    {
        const auto pFunction = reinterpret_cast<TFunction>(m_lookup.Resolve());
        if (!pFunction)
            return Return();

        RefrOrInventoryObj self{apThis, nullptr, 0};

        return pFunction(GameVM::Get()->virtualMachine, 0, self, std::forward<Args>(args)...);
    }

private:
    PapyrusLookup m_lookup;
};

#define PAPYRUS_FUNCTION(returnType, scope, name, ...) static PapyrusFunction<returnType, scope, __VA_ARGS__> s_p##name(#scope, #name);
#define GLOBAL_PAPYRUS_FUNCTION(returnType, scope, name, ...) static GlobalPapyrusFunction<returnType, __VA_ARGS__> s_p##name(#scope, #name);
#define LATENT_PAPYRUS_FUNCTION(returnType, scope, name, ...) static LatentPapyrusFunction<returnType, scope, __VA_ARGS__> s_p##name(#scope, #name);
