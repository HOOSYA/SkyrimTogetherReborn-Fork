using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Windows;
using SharpCompress.Archives;
using SharpCompress.Common;
using SkyrimTogetherLauncher.Services.Fomod;

namespace SkyrimTogetherLauncher.Services;

public sealed class DependencyInstaller
{
    private static readonly HttpClient s_http = new(new HttpClientHandler())
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public const string SkseNexusPageUrl =
        "https://www.nexusmods.com/skyrimspecialedition/mods/30379?tab=files";

    // STR's own launcher (and the client DLL itself, see Code/client/main.cpp) requires this as
    // well as SKSE - without it every SKSE plugin that resolves addresses through it (including
    // our client) refuses to load.
    public const string AddressLibraryNexusPageUrl =
        "https://www.nexusmods.com/skyrimspecialedition/mods/32444?tab=files";

    public static bool IsSkseInstalled(string gameRoot) =>
        File.Exists(Path.Combine(gameRoot, "skse64_loader.exe"));

    public static bool IsAddressLibraryInstalled(string gameRoot)
    {
        var pluginsDir = Path.Combine(gameRoot, "Data", "SKSE", "Plugins");
        return Directory.Exists(pluginsDir) && Directory.EnumerateFiles(pluginsDir, "version-*.bin").Any();
    }

    public static bool IsStrInstalled(string gameRoot) =>
        File.Exists(Path.Combine(gameRoot, "SkyrimTogetherReborn", "SkyrimTogether.exe"));

    public static void OpenSkseDownloadPage()
    {
        Process.Start(new ProcessStartInfo(SkseNexusPageUrl) { UseShellExecute = true });
    }

    public static void OpenAddressLibraryDownloadPage()
    {
        Process.Start(new ProcessStartInfo(AddressLibraryNexusPageUrl) { UseShellExecute = true });
    }

    /// <summary>
    /// Downloads to a ".part" file first and only renames to the final path once complete, so a
    /// retry after a failed/cancelled download can tell a finished file from a half-written one.
    /// If <paramref name="destinationPath"/> already exists with the right size, skips the
    /// network entirely - slow connections shouldn't have to re-download after an unrelated
    /// failure (e.g. the target file being locked) elsewhere in the same install.
    /// </summary>
    public async Task DownloadFileAsync(string url, string destinationPath, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        using var headRequest = new HttpRequestMessage(HttpMethod.Head, url);
        long expectedSize = -1;
        try
        {
            using var headResponse = await s_http.SendAsync(headRequest, cancellationToken);
            if (headResponse.IsSuccessStatusCode)
                expectedSize = headResponse.Content.Headers.ContentLength ?? -1;
        }
        catch (HttpRequestException) { }

        if (expectedSize > 0 && File.Exists(destinationPath) && new FileInfo(destinationPath).Length == expectedSize)
        {
            progress?.Report(1.0);
            return;
        }

        var partPath = destinationPath + ".part";

        using var response = await s_http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? expectedSize;
        await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (var destination = File.Create(partPath))
        {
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

        File.Move(partPath, destinationPath, overwrite: true);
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
        // Named after the URL (not a fresh Guid per call) and only deleted after a successful
        // extraction, so retrying after an unrelated failure (e.g. a locked target file) reuses
        // the already-downloaded bytes instead of re-downloading on a slow connection.
        var cacheKey = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(releaseZipUrl)))[..16];
        var tempZip = Path.Combine(Path.GetTempPath(), $"str-release-{cacheKey}.zip");

        await DownloadFileAsync(releaseZipUrl, tempZip, progress, cancellationToken);

        bool sawGameRootEntry = false;
        try
        {
            using (var archive = ZipFile.OpenRead(tempZip))
            {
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
                    var isGameRootEntry = s_gameRootEntries.Contains(topLevel, StringComparer.OrdinalIgnoreCase);
                    sawGameRootEntry |= isGameRootEntry;
                    var destinationRoot = isGameRootEntry ? gameRoot : dataDir;

                    var destinationPath = Path.Combine(destinationRoot, normalized.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
                    entry.ExtractToFile(destinationPath, overwrite: true);
                }
            }
        }
        catch (InvalidDataException)
        {
            // Corrupt/truncated download (e.g. connection dropped mid-transfer). Delete it so a
            // retry re-downloads fresh instead of reusing the same unusable cached bytes forever.
            File.Delete(tempZip);
            throw;
        }

        if (!sawGameRootEntry)
        {
            File.Delete(tempZip);
            throw new InvalidDataException("Архив не содержит папку SkyrimTogetherReborn — скачан не тот файл или релиз собран неправильно.");
        }

        File.Delete(tempZip);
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

    private static readonly string[] s_pluginExtensions = { ".esp", ".esl", ".esm" };

    private static bool IsPluginFile(string fileName) =>
        s_pluginExtensions.Any(ext => fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

    private static string GetPluginsTxtPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Skyrim Special Edition", "Plugins.txt");

    /// <summary>
    /// Extracting a mod's files is not enough for Skyrim to actually load it - the plugin also
    /// has to be listed as active in Plugins.txt (the game's own load-order file). Nothing here
    /// touched that file before, so a mod installed through the launcher would sit in Data\
    /// with its .esp/.esl/.esm never loaded - every file present, but no effect in-game, which
    /// looks exactly like a failed install.
    /// </summary>
    private static void ActivatePlugins(IEnumerable<string> pluginFileNames)
    {
        var names = pluginFileNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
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
            {
                if (!lines[existingIndex].StartsWith('*'))
                    lines[existingIndex] = "*" + lines[existingIndex];
            }
            else
            {
                lines.Add("*" + name);
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, lines);
    }

    /// <summary>
    /// Extracts a downloaded mod archive (.zip/.7z/.rar, as distributed by Nexus) into the game's
    /// Data\ folder. If the archive is a FOMOD package (has a fomod/ModuleConfig.xml), walks the
    /// user through its install steps instead - see <see cref="InstallFomodArchive"/>. Otherwise,
    /// most mod archives already mirror Data\'s own layout at their root; some wrap everything in
    /// one extra "mod name" folder first, which we detect and strip.
    /// </summary>
    /// <returns>False if the user cancelled a FOMOD's install dialog; true otherwise.</returns>
    public bool InstallModArchive(string archivePath, string gameRoot)
    {
        using var archive = ArchiveFactory.Open(archivePath);

        var fomod = FomodInstaller.TryLoad(archive);
        if (fomod is { } loaded)
            return InstallFomodArchive(archive, loaded.Package, loaded.PackageRootPrefix, gameRoot);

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
        var installedPlugins = new List<string>();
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

            if (segments.Length == 1 && IsPluginFile(segments[0]))
                installedPlugins.Add(segments[0]);
        }

        ActivatePlugins(installedPlugins);
        return true;
    }

    /// <summary>
    /// Applies a FOMOD package: shows the step-by-step choice dialog only if the package actually
    /// has a real choice anywhere, otherwise silently applies each group's default selection
    /// (Required/Recommended plugins). Warns if the installed files need SKSE/Address Library and
    /// either isn't present yet.
    /// </summary>
    private bool InstallFomodArchive(IArchive archive, FomodPackage package, string packageRootPrefix, string gameRoot)
    {
        List<FomodPlugin> selectedPlugins;
        if (package.HasAnyRealChoice)
        {
            var window = new FomodInstallWindow(package) { Owner = Application.Current.MainWindow };
            if (window.ShowDialog() != true)
                return false;
            selectedPlugins = window.SelectedPlugins;
        }
        else
        {
            selectedPlugins = package.InstallSteps
                .SelectMany(step => step.Groups)
                .SelectMany(FomodSelectionDefaults.GetDefaultSelection)
                .ToList();
        }

        var dataDir = Path.Combine(gameRoot, "Data");
        FomodInstaller.Apply(archive, packageRootPrefix, package, selectedPlugins, dataDir);

        var installedFiles = package.RequiredFiles.Concat(selectedPlugins.SelectMany(p => p.Files))
            .Where(f => !f.IsFolder)
            .ToList();

        ActivatePlugins(installedFiles
            .Select(f => Path.GetFileName(f.Destination.Replace('\\', '/')))
            .Where(IsPluginFile));

        var installsSksePlugin = installedFiles
            .Any(f => f.Destination.Replace('\\', '/').Contains("SKSE/Plugins/", StringComparison.OrdinalIgnoreCase)
                && f.Destination.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
        if (installsSksePlugin && (!IsSkseInstalled(gameRoot) || !IsAddressLibraryInstalled(gameRoot)))
        {
            MessageBox.Show(
                $"«{package.ModuleName}» устанавливает плагин SKSE, а SKSE и/или Address Library for SKSE Plugins у тебя ещё не стоят — без них этот мод не заработает. Поставь их во вкладке «Зависимости».",
                "Нужна ещё одна зависимость",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        return true;
    }
}
