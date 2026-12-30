#include <TiltedOnlinePCH.h>

#include <Events/PapyrusFunctionRegisterEvent.h>

#include <Services/PapyrusService.h>

#include <World.h>

PapyrusService::PapyrusService(entt::dispatcher& aDispatcher) noexcept
{
    m_papyrusFunctionRegisterConnection = aDispatcher.sink<PapyrusFunctionRegisterEvent>().connect<&PapyrusService::HandlePapyrusFunctionEvent>(this);
}

const void* PapyrusService::Get(const String& acNamespace, const String& acFunction) const noexcept
{
    std::shared_lock _(m_lock);
    const auto itor = m_functions.find(acNamespace + "::" + acFunction);
    if (itor != std::end(m_functions))
        return itor->second;

    return nullptr;
}

const void* PapyrusLookup::Resolve() const noexcept
{
    if (const void* pFunction = m_pFunction.load(std::memory_order_acquire))
        return pFunction;

    const void* pFunction = World::Get().ctx().at<PapyrusService>().Get(m_pScope, m_pName);
    if (pFunction)
        m_pFunction.store(pFunction, std::memory_order_release);
    else if (!m_reported.test_and_set())
        spdlog::error("Papyrus function {}::{} isn't registered, calls to it are skipped until it is", m_pScope, m_pName);

    return pFunction;
}

void PapyrusService::HandlePapyrusFunctionEvent(const PapyrusFunctionRegisterEvent& acEvent) noexcept
{
    std::unique_lock _(m_lock);
    m_functions[acEvent.Namespace + "::" + acEvent.Name] = acEvent.Function;
}
