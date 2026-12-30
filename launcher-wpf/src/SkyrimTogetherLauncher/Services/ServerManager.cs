using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SkyrimTogetherLauncher.Services;

// One row of the "Сервер" tab's settings editor: Key/Section/Label/IsBool describe a single
// STServer.ini entry, StringValue/BoolValue hold the live edited value depending on IsBool.
public partial class ServerSettingItem : ObservableObject
{
    public required string Section { get; init; }
    public required string Key { get; init; }
    public required string Label { get; init; }
    public bool IsBool { get; init; }

    [ObservableProperty]
    private string stringValue = "";

    [ObservableProperty]
    private bool boolValue;
}

// Groups ServerSettings by their Section label for the editor's UI.
public sealed record ServerSettingGroup(string Name, List<ServerSettingItem> Items);

public sealed class ServerManager
{
    private readonly string _gameRoot;

    public ServerManager(string gameRoot)
    {
        _gameRoot = gameRoot;
    }

    private string ServerDir => Path.Combine(_gameRoot, "SkyrimTogetherReborn");
    private string ServerExe => Path.Combine(ServerDir, "SkyrimTogetherServer.exe");
    private string IniPath => Path.Combine(ServerDir, "config", "STServer.ini");
    private string LogPath => Path.Combine(ServerDir, "logs", "STServerOut.log");

    public bool IsRunning()
    {
        return Process.GetProcessesByName("SkyrimTogetherServer").Length > 0;
    }

    public void Start()
    {
        if (IsRunning())
            return;

        if (!File.Exists(ServerExe))
            throw new FileNotFoundException("SkyrimTogetherServer.exe не найден — сначала установи мод в Настройках.", ServerExe);

        Process.Start(new ProcessStartInfo(ServerExe)
        {
            WorkingDirectory = ServerDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        });
    }

    public void Stop()
    {
        foreach (var process in Process.GetProcessesByName("SkyrimTogetherServer"))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
        }
    }

    public string? ReadIniValue(string key)
    {
        if (!File.Exists(IniPath))
            return null;

        foreach (var line in File.ReadLines(IniPath))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))
                return trimmed[(key.Length + 1)..].Trim();
        }

        return null;
    }

    public void WriteIniValue(string key, string value)
    {
        if (!File.Exists(IniPath))
            return;

        var lines = File.ReadAllLines(IniPath).ToList();
        var pattern = new Regex($@"^\s*{Regex.Escape(key)}\s*=.*$", RegexOptions.IgnoreCase);
        var found = false;

        for (var i = 0; i < lines.Count; i++)
        {
            if (!pattern.IsMatch(lines[i]))
                continue;

            lines[i] = $"{key}={value}";
            found = true;
            break;
        }

        if (!found)
            lines.Add($"{key}={value}");

        File.WriteAllLines(IniPath, lines);
    }

    public string TailLog(int maxLines = 200)
    {
        if (!File.Exists(LogPath))
            return "(лог ещё не создан — сервер не запускался)";

        try
        {
            using var stream = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var allLines = new List<string>();
            string? line;
            while ((line = reader.ReadLine()) is not null)
                allLines.Add(line);

            return string.Join(Environment.NewLine, allLines.TakeLast(maxLines));
        }
        catch (IOException ex)
        {
            return $"(не удалось прочитать лог: {ex.Message})";
        }
    }
}
