using System.IO;
using System.IO.Compression;
using System.Net.Http;

namespace SkyrimTogetherLauncher.Services;

public sealed class SelfUpdater
{
    private static readonly HttpClient s_http = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>
    /// Deletes a leftover "*.old.exe" from a previous update, if present. Call once at startup;
    /// the old file can't be removed during the update itself because it's still mapped by the
    /// then-running process.
    /// </summary>
    public static void CleanupPreviousUpdate()
    {
        var oldPath = GetOldExePath();
        if (File.Exists(oldPath))
        {
            try
            {
                File.Delete(oldPath);
            }
            catch (IOException) { }
        }
    }

    /// <summary>
    /// Downloads the new single-file build and swaps it in next to the running exe without
    /// closing the current process: Windows allows renaming a file that's currently executing,
    /// just not overwriting it in place. The new build takes effect on the next launch.
    /// </summary>
    public async Task ApplyUpdateAsync(string downloadUrl, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var currentExePath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Could not determine the running executable's path.");

        var tempZip = Path.Combine(Path.GetTempPath(), $"launcher-update-{Guid.NewGuid():N}.zip");
        var tempExtractDir = Path.Combine(Path.GetTempPath(), $"launcher-update-{Guid.NewGuid():N}");

        try
        {
            await DownloadAsync(downloadUrl, tempZip, progress, cancellationToken);

            Directory.CreateDirectory(tempExtractDir);
            ZipFile.ExtractToDirectory(tempZip, tempExtractDir, overwriteFiles: true);

            var newExePath = Directory.GetFiles(tempExtractDir, "*.exe").FirstOrDefault()
                ?? throw new FileNotFoundException("The downloaded release did not contain an .exe.");

            var oldPath = GetOldExePath();
            if (File.Exists(oldPath))
                File.Delete(oldPath);

            File.Move(currentExePath, oldPath);
            File.Move(newExePath, currentExePath);
        }
        finally
        {
            if (File.Exists(tempZip))
                File.Delete(tempZip);
            if (Directory.Exists(tempExtractDir))
                Directory.Delete(tempExtractDir, recursive: true);
        }
    }

    private static string GetOldExePath()
    {
        var currentExePath = Environment.ProcessPath!;
        return Path.Combine(
            Path.GetDirectoryName(currentExePath)!,
            Path.GetFileNameWithoutExtension(currentExePath) + ".old.exe");
    }

    private static async Task DownloadAsync(string url, string destinationPath, IProgress<double>? progress, CancellationToken cancellationToken)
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
}
