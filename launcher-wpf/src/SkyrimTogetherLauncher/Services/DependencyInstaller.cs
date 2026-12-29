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
    /// Top-level zip entries that belong next to SkyrimSE.exe (the launcher/server folder).
    /// Everything else in the release zip (meshes, scripts, the ESPs, behavior files) is
    /// actually the contents of the game's Data\ folder, flattened at the zip root.
    /// </summary>
    private static readonly string[] s_gameRootEntries = { "SkyrimTogetherReborn" };

    /// <summary>
    /// Downloads and extracts the official STR release zip, routing entries to where the
    /// game actually expects them: most of the zip is the Data\ folder's contents with no
    /// "Data\" prefix, while SkyrimTogetherReborn\ goes next to SkyrimSE.exe.
    /// </summary>
    public async Task InstallStrAsync(string gameRoot, string releaseZipUrl, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var tempZip = Path.Combine(Path.GetTempPath(), $"str-release-{Guid.NewGuid():N}.zip");
        try
        {
            await DownloadFileAsync(releaseZipUrl, tempZip, progress, cancellationToken);

            using var archive = ZipFile.OpenRead(tempZip);
            var dataDir = Path.Combine(gameRoot, "Data");

            foreach (var entry in archive.Entries)
            {
                // Zip entries are supposed to use '/', but archives built on Windows (e.g. via
                // PowerShell's Compress-Archive) can store '\' instead - normalize both so
                // directory-entry detection and path splitting don't silently break on either.
                var normalized = entry.FullName.Replace('\\', '/');
                if (normalized.Length == 0 || normalized.EndsWith('/'))
                    continue; // directory marker, created implicitly below

                var topLevel = normalized.Split('/', 2)[0];
                var destinationRoot = s_gameRootEntries.Contains(topLevel, StringComparer.OrdinalIgnoreCase)
                    ? gameRoot
                    : dataDir;

                var destinationPath = Path.Combine(destinationRoot, normalized.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
                entry.ExtractToFile(destinationPath, overwrite: true);
            }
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

    private static readonly string[] s_dataSubfolders =
    {
        "meshes", "textures", "scripts", "sound", "interface", "seq", "music", "strings", "video", "skse", "data",
    };

    /// <summary>
    /// Extracts a downloaded mod archive (.zip/.7z/.rar, as distributed by Nexus) into the game's
    /// Data\ folder. Most mod archives already mirror Data\'s own layout at their root; some wrap
    /// everything in one extra "mod name" folder first, which we detect and strip.
    /// </summary>
    public void InstallModArchive(string archivePath, string gameRoot)
    {
        using var archive = ArchiveFactory.Open(archivePath);
        var entries = archive.Entries.Where(e => !e.IsDirectory).ToList();

        var looksWrapped = entries.Count > 0 && entries.All(e =>
        {
            var firstSegment = (e.Key ?? string.Empty).Replace('/', Path.DirectorySeparatorChar)
                .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            return !s_dataSubfolders.Contains(firstSegment, StringComparer.OrdinalIgnoreCase)
                && !firstSegment.EndsWith(".esp", StringComparison.OrdinalIgnoreCase)
                && !firstSegment.EndsWith(".esl", StringComparison.OrdinalIgnoreCase)
                && !firstSegment.EndsWith(".esm", StringComparison.OrdinalIgnoreCase)
                && !firstSegment.EndsWith(".bsa", StringComparison.OrdinalIgnoreCase);
        });

        var dataDir = Path.Combine(gameRoot, "Data");
        foreach (var entry in entries)
        {
            var normalized = (entry.Key ?? string.Empty).Replace('/', Path.DirectorySeparatorChar);
            var segments = normalized.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
                continue;

            if (looksWrapped && segments.Length > 1)
                segments = segments.Skip(1).ToArray();

            var destination = Path.Combine(dataDir, Path.Combine(segments));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.WriteToFile(destination, new ExtractionOptions { Overwrite = true });
        }
    }
}
