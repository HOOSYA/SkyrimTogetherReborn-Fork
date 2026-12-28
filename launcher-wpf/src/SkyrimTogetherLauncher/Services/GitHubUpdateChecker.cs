using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace SkyrimTogetherLauncher.Services;

public sealed record ReleaseInfo(string TagName, string HtmlUrl, DateTimeOffset PublishedAt);

public sealed class GitHubUpdateChecker
{
    private readonly HttpClient _http;

    public GitHubUpdateChecker()
    {
        _http = new HttpClient();
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SkyrimTogetherLauncher", "0.1.0"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public async Task<ReleaseInfo?> GetLatestReleaseAsync(string ownerRepo, CancellationToken cancellationToken)
    {
        var url = $"https://api.github.com/repos/{ownerRepo}/releases/latest";
        using var response = await _http.GetAsync(url, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return null;

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = doc.RootElement;

        return new ReleaseInfo(
            root.GetProperty("tag_name").GetString() ?? "",
            root.GetProperty("html_url").GetString() ?? "",
            root.GetProperty("published_at").GetDateTimeOffset());
    }

    public static bool IsNewer(string currentVersion, string latestTag)
    {
        var latest = latestTag.TrimStart('v');
        return Version.TryParse(currentVersion, out var current)
            && Version.TryParse(latest, out var remote)
            && remote > current;
    }
}
