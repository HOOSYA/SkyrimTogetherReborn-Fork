using System.IO;
using System.Text.Json;

namespace SkyrimTogetherLauncher.Models;

public sealed class LauncherSettings
{
    public string? GameRoot { get; set; }
    public string VpsHost { get; set; } = "31.77.202.178";
    public int VpsPort { get; set; } = 10578;
    public string? NexusApiKey { get; set; }

    private static string SettingsPath =>
        Path.Combine(AppContext.BaseDirectory, "launcher-settings.json");

    public static LauncherSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<LauncherSettings>(json);
                if (loaded is not null)
                    return loaded;
            }
        }
        catch (IOException) { }
        catch (JsonException) { }

        return new LauncherSettings();
    }

    public void Save()
    {
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(SettingsPath, json);
    }
}
