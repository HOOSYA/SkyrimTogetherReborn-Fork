using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace SkyrimTogetherLauncher.Services;

public sealed record ReleaseInfo(string TagName, string HtmlUrl, DateTimeOffset PublishedAt, IReadOnlyList<ReleaseAsset> Assets);

public sealed record ReleaseAsset(string Name, string DownloadUrl);

public sealed class GitHubUpdateChecker
{
    private readonly HttpClient _http;

    public GitHubUpdateChecker()
    {
        _http = new HttpClient();
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SkyrimTogetherLauncher", "0.1.0"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    /// <summary>
    /// The repo publishes releases for more than just the launcher (eventually), so we
    /// filter by tag prefix instead of trusting GitHub's single "latest release" endpoint.
    /// </summary>
    public async Task<ReleaseInfo?> GetLatestReleaseByTagPrefixAsync(string ownerRepo, string tagPrefix, CancellationToken cancellationToken)
    {
        var url = $"https://api.github.com/repos/{ownerRepo}/releases?per_page=20";
        using var response = await _http.GetAsync(url, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return null;

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        foreach (var element in doc.RootElement.EnumerateArray())
        {
            var tag = element.GetProperty("tag_name").GetString() ?? "";
            if (!tag.StartsWith(tagPrefix, StringComparison.OrdinalIgnoreCase))
                continue;

            var assets = element.GetProperty("assets").EnumerateArray()
                .Select(a => new ReleaseAsset(
                    a.GetProperty("name").GetString() ?? "",
                    a.GetProperty("browser_download_url").GetString() ?? ""))
                .ToList();

            return new ReleaseInfo(
                tag,
                element.GetProperty("html_url").GetString() ?? "",
                element.GetProperty("published_at").GetDateTimeOffset(),
                assets);
        }

        return null;
    }

    public static bool IsNewer(string currentVersion, string latestTag, string tagPrefix)
    {
        var latest = latestTag.StartsWith(tagPrefix, StringComparison.OrdinalIgnoreCase)
            ? latestTag[tagPrefix.Length..]
            : latestTag;

        return Version.TryParse(currentVersion, out var current)
            && Version.TryParse(latest, out var remote)
            && remote > current;
    }
}
