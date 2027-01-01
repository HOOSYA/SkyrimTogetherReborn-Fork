namespace SkyrimTogetherLauncher.Models;

/// <summary>
/// One row in the "Диагностика" tab - either a game crash dump or a launcher log file.
/// </summary>
public sealed record DiagnosticFileItem(string DisplayName, string FullPath, DateTime ModifiedUtc)
{
    public string ModifiedDisplay => ModifiedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
}
