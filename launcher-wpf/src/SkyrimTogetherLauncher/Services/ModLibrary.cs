using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SkyrimTogetherLauncher.Services;

/// <summary>
/// One plugin (.esp/.esl/.esm) found in Data\, independent of whether the launcher itself put it
/// there - a mod extracted by hand, by Mod Organizer, or by an older launcher build that predates
/// Plugins.txt activation shows up here too.
/// </summary>
public partial class InstalledPlugin : ObservableObject
{
    public string FileName { get; }
    public DateTime ModifiedUtc { get; }
    public string ModifiedDisplay => ModifiedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");

    [ObservableProperty]
    private bool isEnabled;

    public InstalledPlugin(string fileName, bool isEnabled, DateTime modifiedUtc)
    {
        FileName = fileName;
        this.isEnabled = isEnabled;
        ModifiedUtc = modifiedUtc;
    }
}

/// <summary>
/// Reads the installed-mods list straight from Data\ and Plugins.txt rather than tracking installs
/// ourselves, so it reports correctly even for mods placed there outside the launcher entirely.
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

    public static List<InstalledPlugin> ScanInstalledMods(string gameRoot)
    {
        var dataDir = Path.Combine(gameRoot, "Data");
        if (!Directory.Exists(dataDir))
            return [];

        var activeNames = ReadActivePluginNames();
        var ccNames = ReadCreationClubPluginNames(gameRoot);

        return Directory.EnumerateFiles(dataDir, "*.*", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(name => name is not null && IsPluginFile(name)
                && !s_baseGamePlugins.Contains(name) && !ccNames.Contains(name))
            .Select(name => new InstalledPlugin(
                name!,
                activeNames.Contains(name!),
                File.GetLastWriteTimeUtc(Path.Combine(dataDir, name!))))
            .OrderByDescending(p => p.ModifiedUtc)
            .ToList();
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
