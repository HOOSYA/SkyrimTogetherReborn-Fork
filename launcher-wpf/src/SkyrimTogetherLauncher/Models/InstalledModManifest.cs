using System.IO;
using System.Text.Json;

namespace SkyrimTogetherLauncher.Models;

/// <summary>
/// One archive the launcher has installed, with every file it wrote under Data\ (relative,
/// forward-slash). Needed because plenty of mods (animation replacers, retextures, DAR/OAR
/// packs) ship no .esp/.esl/.esm at all - without this record there would be nothing on disk
/// tying those loose files back to a mod name, and they'd be invisible to the installed-mods list.
/// </summary>
public sealed class InstalledModEntry
{
    public string Name { get; set; } = "";
    public DateTime InstalledAtUtc { get; set; }
    public List<string> Files { get; set; } = [];
}

public sealed class InstalledModManifest
{
    public List<InstalledModEntry> Mods { get; set; } = [];

    private static string ManifestPath =>
        Path.Combine(AppContext.BaseDirectory, "installed-mods.json");

    public static InstalledModManifest Load()
    {
        try
        {
            if (File.Exists(ManifestPath))
            {
                var json = File.ReadAllText(ManifestPath);
                var loaded = JsonSerializer.Deserialize<InstalledModManifest>(json);
                if (loaded is not null)
                    return loaded;
            }
        }
        catch (IOException) { }
        catch (JsonException) { }

        return new InstalledModManifest();
    }

    public void Save()
    {
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(ManifestPath, json);
    }

    /// <summary>Re-installing/updating a mod replaces its previous file-list entry rather than duplicating it.</summary>
    public void AddOrUpdate(string name, IEnumerable<string> files)
    {
        Mods.RemoveAll(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        Mods.Add(new InstalledModEntry { Name = name, InstalledAtUtc = DateTime.UtcNow, Files = files.ToList() });
        Save();
    }
}
