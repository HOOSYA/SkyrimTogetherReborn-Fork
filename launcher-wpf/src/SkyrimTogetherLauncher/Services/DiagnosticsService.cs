using System.Diagnostics;
using System.IO;
using SkyrimTogetherLauncher.Models;

namespace SkyrimTogetherLauncher.Services;

/// <summary>
/// Crash/error log collection for the "Диагностика" tab, so a badly-installed mod that crashes
/// the game (or a bug in the launcher itself) leaves something the user can actually attach to a
/// bug report instead of just "it closed".
/// </summary>
public static class DiagnosticsService
{
    public static string LauncherLogDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkyrimTogetherLauncher", "logs");

    /// <summary>
    /// One file per calendar day, appended to - repeated errors during the same session don't
    /// multiply the number of files to attach to a report, but an old session's log doesn't grow
    /// forever either. Best-effort: logging a crash must never itself throw.
    /// </summary>
    public static void LogException(Exception ex, string context)
    {
        try
        {
            Directory.CreateDirectory(LauncherLogDirectory);
            var path = Path.Combine(LauncherLogDirectory, $"launcher-{DateTime.Now:yyyy-MM-dd}.log");
            File.AppendAllText(path,
                $"[{DateTime.Now:HH:mm:ss}] {context}{Environment.NewLine}{ex}{Environment.NewLine}{new string('-', 60)}{Environment.NewLine}");
        }
        catch (Exception logEx) when (logEx is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static List<DiagnosticFileItem> GetLauncherLogFiles()
    {
        if (!Directory.Exists(LauncherLogDirectory))
            return [];

        return Directory.EnumerateFiles(LauncherLogDirectory, "launcher-*.log")
            .Select(p => new DiagnosticFileItem(Path.GetFileName(p), p, File.GetLastWriteTimeUtc(p)))
            .OrderByDescending(f => f.ModifiedUtc)
            .ToList();
    }

    /// <summary>
    /// The client DLL (Code/client/CrashHandler.cpp, WriteDump) resolves its dump folder via
    /// GetModuleFileNameA(NULL, ...) - the *host* process's exe path, i.e. SkyrimSE.exe, since the
    /// client loads as an SKSE plugin inside the game process rather than running its own exe.
    /// That means dumps land directly in gameRoot (next to SkyrimSE.exe), named
    /// "crash_UTC_&lt;timestamp&gt;.dmp", with only the single most recent one kept (the native
    /// code deletes older ones before writing a new dump). This is a best-effort assumption from
    /// reading that file, not something verified by running an actual crash - if a future client
    /// build changes where it writes dumps, update this path to match.
    /// </summary>
    public static List<DiagnosticFileItem> GetCrashDumps(string? gameRoot)
    {
        if (string.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot))
            return [];

        return Directory.EnumerateFiles(gameRoot, "crash_*.dmp")
            .Select(p => new DiagnosticFileItem(Path.GetFileName(p), p, File.GetLastWriteTimeUtc(p)))
            .OrderByDescending(f => f.ModifiedUtc)
            .ToList();
    }

    public static void OpenFolder(string path)
    {
        if (!Directory.Exists(path))
            return;

        var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
        psi.ArgumentList.Add(path);
        Process.Start(psi);
    }
}
