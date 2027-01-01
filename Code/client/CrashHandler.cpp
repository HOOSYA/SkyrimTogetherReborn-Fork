#include <BranchInfo.h>
#include "CrashHandler.h"
#include <DbgHelp.h>
#include <Windows.h>
#include <atomic>
#include <chrono>
#include <filesystem>
#include <iomanip>
#include <iostream>
#include <sstream>
#include <strsafe.h>

using time_point = std::chrono::system_clock::time_point;

std::string SerializeTimePoint(const time_point& time, const std::string& format)
{
    std::time_t tt = std::chrono::system_clock::to_time_t(time);
    std::tm tm = *std::gmtime(&tt); // GMT (UTC)
    // std::tm tm = *std::localtime(&tt); //Locale time-zone, usually UTC by default.
    std::stringstream ss;
    ss << std::put_time(&tm, format.c_str());
    return ss.str();
}

namespace
{
// The dump is written on its own thread. The crashing thread may hold a lock the dump writer needs, most likely the heap's
// after memory corruption, and writing the dump from it could then hang the game instead of letting it crash.
constexpr DWORD kDumpTimeoutMs = 15000;

HANDLE s_dumpRequested = nullptr;
HANDLE s_dumpFinished = nullptr;
PEXCEPTION_POINTERS s_pDumpException = nullptr;
DWORD s_dumpThreadId = 0;
std::atomic<bool> s_dumpWritten = false;

void WriteDump() noexcept
{
    try
    {
        MINIDUMP_EXCEPTION_INFORMATION M;
        char dumpPath[MAX_PATH];

        M.ThreadId = s_dumpThreadId;
        M.ExceptionPointers = s_pDumpException;
        M.ClientPointers = 0;

        std::ostringstream oss;
        oss << "crash_" << SerializeTimePoint(std::chrono::system_clock::now(), "UTC_%Y-%m-%d_%H-%M-%S")
            << ".dmp";

        GetModuleFileNameA(NULL, dumpPath, sizeof(dumpPath));
        std::filesystem::path modulePath(dumpPath);
        auto subPath = modulePath.parent_path();

        CrashHandler::RemovePreviousDump(subPath);

        subPath /= oss.str();

        HANDLE hDumpFile = CreateFileA(subPath.string().c_str(), GENERIC_WRITE, 0, NULL, CREATE_ALWAYS,
                                       FILE_ATTRIBUTE_NORMAL, NULL);
        if (hDumpFile == INVALID_HANDLE_VALUE)
            return;

        // baseline settings from https://stackoverflow.com/a/63123214/5273909
        auto dumpSettings = MiniDumpWithDataSegs | MiniDumpWithProcessThreadData | MiniDumpWithHandleData |
                            MiniDumpWithThreadInfo |
                            /*
                            //MiniDumpWithPrivateReadWriteMemory | // this one gens bad dump
                            MiniDumpWithUnloadedModules |
                            MiniDumpWithFullMemoryInfo |
                            MiniDumpWithTokenInformation |
                            MiniDumpWithPrivateWriteCopyMemory |
                            */
                            0;

        s_dumpWritten = MiniDumpWriteDump(GetCurrentProcess(), GetCurrentProcessId(), hDumpFile, (MINIDUMP_TYPE)dumpSettings,
                                          &M, NULL, NULL) != FALSE;
        CloseHandle(hDumpFile);
    }
    catch (...) // Mini-dump is best effort only.
    {
    }
}

DWORD WINAPI DumpThread(void*)
{
    WaitForSingleObject(s_dumpRequested, INFINITE);
    WriteDump();
    SetEvent(s_dumpFinished);
    return 0;
}
} // namespace

LONG WINAPI VectoredExceptionHandler(PEXCEPTION_POINTERS pExceptionInfo)
{
    static int alreadyCrashed = 0;
    auto retval = EXCEPTION_CONTINUE_SEARCH;

    // Serialize 
    static std::mutex singleThreaded;
    const std::lock_guard lock{singleThreaded};

    // Check for severe, not continuable and not software-originated exception
    if (pExceptionInfo->ExceptionRecord->ExceptionCode == EXCEPTION_ACCESS_VIOLATION &&
        alreadyCrashed++ == 0)
    {
        spdlog::critical (__FUNCTION__ ": crash occurred!"); 
        
        spdlog::error(__FUNCTION__ ": exception code is {:x}, at address {}, flags {:x} ",
                      pExceptionInfo->ExceptionRecord->ExceptionCode,
                      pExceptionInfo->ExceptionRecord->ExceptionAddress,
                      pExceptionInfo->ExceptionRecord->ExceptionFlags);

        // Before anything below can hang: these lines are what a crash report needs most
        if (auto pLogger = spdlog::default_logger())
            pLogger->flush();

#if (IS_MASTER)
        volatile static bool bMiniDump = false;
#else
        volatile static bool bMiniDump = true;
#endif
        if (bMiniDump)
        {
            s_pDumpException = pExceptionInfo;
            s_dumpThreadId = GetCurrentThreadId();
            const bool cFinished = s_dumpRequested && s_dumpFinished && SetEvent(s_dumpRequested) &&
                                   WaitForSingleObject(s_dumpFinished, kDumpTimeoutMs) == WAIT_OBJECT_0;

            if (!cFinished || !s_dumpWritten)
                spdlog::critical(__FUNCTION__ ": coredump may have failed.");
            else
                spdlog::critical(__FUNCTION__ ": coredump created -> flush logs.");
        }

        // Something in STR breaks top-level unhandled exception filters.
        // The Win API for them is pretty clunky (non-atomic, not chainable), 
        // but they can do some important things. If someone actually set one
        // they probably meant it; make sure it actually runs.
        // This will make more CrashLogger mods work with STR.

        // Get the current unhandled exception filter. If it has changed
        // from when STR started up, invoke it here.
        LPTOP_LEVEL_EXCEPTION_FILTER pCurrentUnhandledExceptionFilter = SetUnhandledExceptionFilter(CrashHandler::GetOriginalUnhandledExceptionFilter());
        SetUnhandledExceptionFilter(pCurrentUnhandledExceptionFilter);
        if (pCurrentUnhandledExceptionFilter != CrashHandler::GetOriginalUnhandledExceptionFilter())
        {
            spdlog::critical(__FUNCTION__ ": UnhandledExceptionFilter() workaround triggered.");

            singleThreaded.unlock();        // Might reenter, but is safe at this point.
            if ((*pCurrentUnhandledExceptionFilter)(pExceptionInfo) == EXCEPTION_CONTINUE_EXECUTION)
                retval = EXCEPTION_CONTINUE_EXECUTION;
            singleThreaded.lock();
        }

        spdlog::shutdown();
    }
    return retval;
}

LPTOP_LEVEL_EXCEPTION_FILTER CrashHandler::m_pUnhandled;
CrashHandler::CrashHandler()
{
    // Record the original (or as close as we can get) top-level unhandled exception handler.
    // We grab this so we can see if it is changed, presumably by a mod or even graphics drivers.
    // Something in STR breaks unhandled exception handling, so we'll fake it if necessary.
    // This is the only way to get the current setting, but the race is small.
    m_pUnhandled = SetUnhandledExceptionFilter(NULL);
    SetUnhandledExceptionFilter(m_pUnhandled);

#if (!IS_MASTER)
    s_dumpRequested = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    s_dumpFinished = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (HANDLE hThread = CreateThread(nullptr, 0, &DumpThread, nullptr, 0, nullptr))
        CloseHandle(hThread);
#endif

    m_handler = AddVectoredExceptionHandler(1, &VectoredExceptionHandler);
}

CrashHandler::~CrashHandler()
{
}

void CrashHandler::RemovePreviousDump(std::filesystem::path path)
{
    // Only the dumps written above, by file name. The folder's own path can contain "crash" too.
    std::error_code ec;
    for (std::filesystem::directory_iterator it(path, ec), end; !ec && it != end; it.increment(ec))
    {
        const auto cName = it->path().filename().wstring();
        if (cName.starts_with(L"crash_UTC_") && it->path().extension() == L".dmp")
            DeleteFileW(it->path().c_str());
    }
}
