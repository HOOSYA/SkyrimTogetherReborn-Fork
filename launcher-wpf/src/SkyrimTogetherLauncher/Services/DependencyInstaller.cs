using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace SkyrimTogetherLauncher.Services;

public sealed class DependencyInstaller
{
    private static readonly HttpClient s_http = new(new HttpClientHandler())
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public const string SkseNexusPageUrl =
        "https://www.nexusmods.com/skyrimspecialedition/mods/30379?tab=files";

    public const string DefaultStrReleaseZipUrl =
        "https://github.com/tiltedphoques/TiltedEvolution/releases/download/v1.8.4/SkyrimTogether-1.8.4-windows-x64.zip";

    public static bool IsSkseInstalled(string gameRoot) =>
        File.Exists(Path.Combine(gameRoot, "skse64_loader.exe"));

    public static bool IsStrInstalled(string gameRoot) =>
        File.Exists(Path.Combine(gameRoot, "SkyrimTogetherReborn", "SkyrimTogether.exe"));

    public static void OpenSkseDownloadPage()
    {
        Process.Start(new ProcessStartInfo(SkseNexusPageUrl) { UseShellExecute = true });
    }

    public async Task DownloadFileAsync(string url, string destinationPath, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        using var response = await s_http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? -1L;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var destination = File.Create(destinationPath);

        var buffer = new byte[81920];
        long totalRead = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            totalRead += read;
            if (totalBytes > 0)
                progress?.Report((double)totalRead / totalBytes);
        }
    }

    /// <summary>
    /// Downloads and extracts the official STR release zip into the game's root folder.
    /// The zip already mirrors the game's folder layout (Data\..., SkyrimTogetherReborn\...).
    /// </summary>
    public async Task InstallStrAsync(string gameRoot, string releaseZipUrl, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var tempZip = Path.Combine(Path.GetTempPath(), $"str-release-{Guid.NewGuid():N}.zip");
        try
        {
            await DownloadFileAsync(releaseZipUrl, tempZip, progress, cancellationToken);
            ZipFile.ExtractToDirectory(tempZip, gameRoot, overwriteFiles: true);
        }
        finally
        {
            if (File.Exists(tempZip))
                File.Delete(tempZip);
        }
    }

    /// <summary>
    /// Extracts a manually-downloaded SKSE archive (.7z or .zip, as distributed by Nexus/silverlock.org)
    /// into the game's root folder. SKSE ships its own folder layout matching the game root.
    /// </summary>
    public void InstallSkseFromArchive(string archivePath, string gameRoot)
    {
        using var archive = ArchiveFactory.Open(archivePath);
        foreach (var entry in archive.Entries.Where(e => !e.IsDirectory))
        {
            // SKSE archives have a single top-level "Skyrim Special Edition\..." or loose-root layout
            // depending on build; strip the first path segment if it isn't a known game subfolder.
            var relativePath = NormalizeSkseEntryPath(entry.Key ?? string.Empty);
            if (relativePath.Length == 0)
                continue;

            var destination = Path.Combine(gameRoot, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.WriteToFile(destination, new ExtractionOptions { Overwrite = true });
        }
    }

    private static string NormalizeSkseEntryPath(string entryKey)
    {
        var normalized = entryKey.Replace('/', Path.DirectorySeparatorChar);
        var segments = normalized.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return string.Empty;

        var knownRoots = new[] { "Data", "SKSE", "skse64_loader.exe", "skse64_steam_loader.dll" };
        if (segments.Length > 1 && !knownRoots.Any(k => segments[0].Equals(k, StringComparison.OrdinalIgnoreCase)))
            segments = segments.Skip(1).ToArray();

        return Path.Combine(segments);
    }
}
