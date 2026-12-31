using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using SkyrimTogetherLauncher.Models;

namespace SkyrimTogetherLauncher.Services;

/// <summary>
/// One entry in the installed-mods list. Mods with a plugin (.esp/.esl/.esm) can be toggled via
/// Plugins.txt; mods installed as loose files only (animation replacers, retextures, DAR/OAR
/// packs) have no such switch - Skyrim loads them unconditionally - so the checkbox is shown
/// checked and disabled for those instead of hidden, to keep one consistent list layout.
/// </summary>
public partial class InstalledModItem : ObservableObject
{
    public string DisplayName { get; }
    public bool HasPlugin { get; }
    public string? PluginFileName { get; }
    public DateTime ModifiedUtc { get; }
    public string ModifiedDisplay => ModifiedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");

    [ObservableProperty]
    private bool isEnabled;

    public InstalledModItem(string displayName, bool hasPlugin, string? pluginFileName, bool isEnabled, DateTime modifiedUtc)
    {
        DisplayName = displayName;
        HasPlugin = hasPlugin;
        PluginFileName = pluginFileName;
        this.isEnabled = isEnabled;
        ModifiedUtc = modifiedUtc;
    }
}

/// <summary>
/// Builds the installed-mods list from two sources: the launcher's own install manifest (which
/// also covers mods with no plugin file at all) and a direct scan of Data\ + Plugins.txt (which
/// still catches plugins placed there by hand or by a launcher build that predates the manifest).
/// </summary>
public static class ModLibrary
{
    private static readonly string[] s_pluginExtensions = { ".esp", ".esl", ".esm" };

    // Vanilla/official DLC masters - always present, not something the user "installed" as a mod.
    private static readonly HashSet<string> s_baseGamePlugins = new(StringComparer.OrdinalIgnoreCase)
    {
        "Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm",
    };

    public static bool IsPluginFile(string fileName) =>
        s_pluginExtensions.Any(ext => fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

    public static string GetPluginsTxtPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Skyrim Special Edition", "Plugins.txt");

    public static List<InstalledModItem> ScanInstalledMods(string gameRoot)
    {
        var dataDir = Path.Combine(gameRoot, "Data");
        if (!Directory.Exists(dataDir))
            return [];

        var activeNames = ReadActivePluginNames();
        var ccNames = ReadCreationClubPluginNames(gameRoot);
        var manifest = InstalledModManifest.Load();

        var result = new List<InstalledModItem>();
        var coveredPlugins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in manifest.Mods)
        {
            // A plugin living directly under Data\ (not in a subfolder) is what Skyrim actually
            // loads - if this mod shipped one, represent the whole entry by it.
            var pluginFile = entry.Files
                .Select(f => f.Replace('\\', '/'))
                .FirstOrDefault(f => !f.Contains('/') && IsPluginFile(f));

            if (pluginFile is not null)
            {
                var fullPath = Path.Combine(dataDir, pluginFile);
                if (!File.Exists(fullPath))
                    continue; // removed/renamed since install - stale manifest entry

                coveredPlugins.Add(pluginFile);
                result.Add(new InstalledModItem(
                    entry.Name, hasPlugin: true, pluginFile,
                    activeNames.Contains(pluginFile), File.GetLastWriteTimeUtc(fullPath)));
            }
            else
            {
                var stillPresent = entry.Files.Any(f => File.Exists(Path.Combine(dataDir, f.Replace('/', Path.DirectorySeparatorChar))));
                if (!stillPresent)
                    continue; // uninstalled/cleaned up by hand since

                result.Add(new InstalledModItem(entry.Name, hasPlugin: false, null, isEnabled: true, entry.InstalledAtUtc));
            }
        }

        // Plugins present on disk but not covered by any manifest entry - installed by hand, by
        // Mod Organizer, or by a launcher build that predates install tracking.
        foreach (var name in Directory.EnumerateFiles(dataDir, "*.*", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(name => name is not null && IsPluginFile(name)
                && !s_baseGamePlugins.Contains(name) && !ccNames.Contains(name) && !coveredPlugins.Contains(name)))
        {
            result.Add(new InstalledModItem(
                name!, hasPlugin: true, name,
                activeNames.Contains(name!), File.GetLastWriteTimeUtc(Path.Combine(dataDir, name!))));
        }

        return result.OrderByDescending(m => m.ModifiedUtc).ToList();
    }

    /// <summary>
    /// Skyrim.ccc (in the game root, next to SkyrimSE.exe) is Bethesda's own list of paid
    /// Creation Club plugin filenames - the same list the game uses to tell CC content apart
    /// from regular mods. Using it instead of a hand-maintained pattern means new CC releases
    /// never need a launcher update to stay filtered out.
    /// </summary>
    private static HashSet<string> ReadCreationClubPluginNames(string gameRoot)
    {
        var path = Path.Combine(gameRoot, "Skyrim.ccc");
        if (!File.Exists(path))
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        return File.ReadAllLines(path)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static HashSet<string> ReadActivePluginNames()
    {
        var path = GetPluginsTxtPath();
        if (!File.Exists(path))
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        return File.ReadAllLines(path)
            .Where(l => l.StartsWith('*'))
            .Select(l => l.TrimStart('*').Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Upserts the "*" activation marker for each name in Plugins.txt, adding a line for any
    /// plugin that was never listed there at all (e.g. extracted by hand).
    /// </summary>
    public static void SetPluginsEnabled(IEnumerable<string> fileNames, bool enabled)
    {
        var names = fileNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count == 0)
            return;

        var path = GetPluginsTxtPath();
        var lines = File.Exists(path)
            ? File.ReadAllLines(path).ToList()
            :
            [
                "# This file is used by Skyrim to keep track of your downloaded content.",
                "# Please do not modify this file.",
            ];

        foreach (var name in names)
        {
            var existingIndex = lines.FindIndex(l => l.TrimStart('*').Equals(name, StringComparison.OrdinalIgnoreCase));
            if (existingIndex >= 0)
                lines[existingIndex] = (enabled ? "*" : "") + name;
            else if (enabled)
                lines.Add("*" + name);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, lines);
    }
}
