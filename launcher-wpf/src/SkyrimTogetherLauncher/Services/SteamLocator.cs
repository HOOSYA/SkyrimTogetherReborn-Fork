using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SkyrimTogetherLauncher.Services;

public static class SteamLocator
{
    private const string SkyrimSeAppId = "489830";
    private const string SkyrimSeFolderName = "Skyrim Special Edition";

    public static string? FindSkyrimSpecialEdition()
    {
        foreach (var library in EnumerateSteamLibraries())
        {
            var candidate = Path.Combine(library, "steamapps", "common", SkyrimSeFolderName);
            if (File.Exists(Path.Combine(candidate, "SkyrimSE.exe")))
                return candidate;
        }

        return null;
    }

    private static IEnumerable<string> EnumerateSteamLibraries()
    {
        var steamPath = GetSteamInstallPath();
        if (steamPath is null)
            yield break;

        yield return steamPath;

        var libraryFoldersVdf = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(libraryFoldersVdf))
            yield break;

        var text = File.ReadAllText(libraryFoldersVdf);
        foreach (Match match in Regex.Matches(text, "\"path\"\\s*\"([^\"]+)\""))
        {
            var rawPath = match.Groups[1].Value.Replace("\\\\", "\\");
            if (Directory.Exists(rawPath))
                yield return rawPath;
        }
    }

    private static string? GetSteamInstallPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            return key?.GetValue("SteamPath") as string
                ?? key?.GetValue("InstallPath") as string;
        }
        catch (System.Security.SecurityException)
        {
            return null;
        }
    }
}
