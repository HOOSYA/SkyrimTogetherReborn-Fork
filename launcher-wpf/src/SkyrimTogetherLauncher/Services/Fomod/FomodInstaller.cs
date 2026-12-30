using System.IO;
using System.Xml.Linq;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace SkyrimTogetherLauncher.Services.Fomod;

/// <summary>
/// Locates and applies a FOMOD package (fomod/ModuleConfig.xml) inside an already-open
/// SharpCompress archive. Source/destination paths in the XML are resolved against the
/// archive's actual entries, accounting for an optional wrapping folder (e.g. "ModName-1.0/"
/// ahead of "fomod/") the same way plain mod archives already do.
/// </summary>
public static class FomodInstaller
{
    /// <summary>
    /// Finds "fomod/ModuleConfig.xml" anywhere in the archive (case-insensitive, since Windows
    /// archive tools don't agree on casing), parses it, and returns it together with the path
    /// prefix every file/folder "source" attribute needs resolving against.
    /// </summary>
    public static (FomodPackage Package, string PackageRootPrefix)? TryLoad(IArchive archive)
    {
        var configEntry = archive.Entries.FirstOrDefault(e =>
        {
            if (e.IsDirectory || e.Key is null)
                return false;
            var segments = NormalizedSegments(e.Key);
            return segments.Length >= 2
                && segments[^1].Equals("moduleconfig.xml", StringComparison.OrdinalIgnoreCase)
                && segments[^2].Equals("fomod", StringComparison.OrdinalIgnoreCase);
        });

        if (configEntry is null)
            return null;

        var configSegments = NormalizedSegments(configEntry.Key!);
        // Everything before ".../fomod/ModuleConfig.xml" is the package root that every
        // source="..." attribute in the XML is relative to.
        var packageRootPrefix = configSegments.Length > 2
            ? string.Join('/', configSegments[..^2]) + "/"
            : string.Empty;

        using var stream = configEntry.OpenEntryStream();
        var document = XDocument.Load(stream);
        var package = FomodParser.Parse(document);
        return (package, packageRootPrefix);
    }

    private static string[] NormalizedSegments(string key) =>
        key.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Extracts the required files plus every selected plugin's files into Data\, resolving
    /// each &lt;file&gt;/&lt;folder&gt; entry against the archive's real paths.
    /// </summary>
    public static void Apply(IArchive archive, string packageRootPrefix, FomodPackage package, IReadOnlyCollection<FomodPlugin> selectedPlugins, string dataDir)
    {
        var allEntries = package.RequiredFiles.Concat(selectedPlugins.SelectMany(p => p.Files));
        foreach (var fileEntry in allEntries)
            ApplyFileEntry(archive, packageRootPrefix, fileEntry, dataDir);
    }

    private static void ApplyFileEntry(IArchive archive, string packageRootPrefix, FomodFileEntry fileEntry, string dataDir)
    {
        var sourcePrefix = (packageRootPrefix + fileEntry.Source).Replace('\\', '/').TrimEnd('/');

        if (fileEntry.IsFolder)
        {
            var searchPrefix = sourcePrefix.Length == 0 ? string.Empty : sourcePrefix + "/";
            foreach (var entry in archive.Entries.Where(e => !e.IsDirectory && e.Key is not null))
            {
                var normalizedKey = entry.Key!.Replace('\\', '/');
                if (searchPrefix.Length > 0 && !normalizedKey.StartsWith(searchPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (searchPrefix.Length == 0 && !normalizedKey.StartsWith(packageRootPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                var relative = normalizedKey[(searchPrefix.Length > 0 ? searchPrefix.Length : packageRootPrefix.Length)..];
                var destination = Path.Combine(dataDir, fileEntry.Destination.Replace('/', Path.DirectorySeparatorChar), relative.Replace('/', Path.DirectorySeparatorChar));
                ExtractTo(entry, destination);
            }
        }
        else
        {
            var entry = archive.Entries.FirstOrDefault(e => !e.IsDirectory && e.Key is not null
                && e.Key!.Replace('\\', '/').Equals(sourcePrefix, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
                return; // Malformed/mismatched FOMOD listing a file the archive doesn't actually have.

            var destination = Path.Combine(dataDir, fileEntry.Destination.Replace('/', Path.DirectorySeparatorChar));
            ExtractTo(entry, destination);
        }
    }

    private static void ExtractTo(IArchiveEntry entry, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        entry.WriteToFile(destination, new ExtractionOptions { Overwrite = true });
    }
}
