using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace SkyrimTogetherLauncher.Services;

public sealed record NexusMod(
    [property: JsonPropertyName("mod_id")] int ModId,
    [property: JsonPropertyName("name")] string? Name);

public sealed record NexusDownloadLink(
    [property: JsonPropertyName("URI")] string Uri);

public sealed record NexusUser(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("is_premium")] bool IsPremium);

public sealed class NexusApiException(string message) : Exception(message);

public sealed class NexusApiClient
{
    private const string GameDomain = "skyrimspecialedition";
    private const string BaseUrl = "https://api.nexusmods.com/v1";

    private readonly HttpClient _http = new();

    public string? ApiKey { get; set; }

    private HttpRequestMessage CreateRequest(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrWhiteSpace(ApiKey))
            request.Headers.Add("apikey", ApiKey);
        return request;
    }

    public async Task<NexusUser> ValidateKeyAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.SendAsync(CreateRequest($"{BaseUrl}/users/validate.json"), cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new NexusApiException("Неверный API-ключ или нет доступа к Nexus.");

        var user = await response.Content.ReadFromJsonAsync<NexusUser>(cancellationToken: cancellationToken);
        return user ?? throw new NexusApiException("Не удалось разобрать ответ Nexus.");
    }

    public async Task<NexusMod> GetModAsync(int modId, CancellationToken cancellationToken)
    {
        using var response = await _http.SendAsync(
            CreateRequest($"{BaseUrl}/games/{GameDomain}/mods/{modId}.json"), cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new NexusApiException($"Мод с id {modId} не найден ({(int)response.StatusCode}).");

        var mod = await response.Content.ReadFromJsonAsync<NexusMod>(cancellationToken: cancellationToken);
        return mod ?? throw new NexusApiException("Не удалось разобрать ответ Nexus.");
    }

    /// <summary>
    /// With just an API key this only succeeds for Premium accounts. Free accounts must instead
    /// supply the short-lived key/expires pair Nexus hands out through the nxm:// "Mod Manager
    /// Download" flow (App.xaml.cs registers us as the nxm handler and forwards that link here).
    /// </summary>
    public async Task<string> GetDownloadLinkAsync(int modId, long fileId, string? nxmKey, long? nxmExpires, CancellationToken cancellationToken)
    {
        var url = $"{BaseUrl}/games/{GameDomain}/mods/{modId}/files/{fileId}/download_link.json";
        if (!string.IsNullOrEmpty(nxmKey) && nxmExpires is not null)
            url += $"?key={Uri.EscapeDataString(nxmKey)}&expires={nxmExpires}";

        using var response = await _http.SendAsync(CreateRequest(url), cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new NexusApiException(nxmKey is null
                ? "Прямое скачивание недоступно (нужен Premium) — скачай вручную со страницы мода."
                : "Ссылка на скачивание устарела или недействительна — начни загрузку заново на сайте Nexus.");

        var links = await response.Content.ReadFromJsonAsync<List<NexusDownloadLink>>(cancellationToken: cancellationToken);
        var link = links?.FirstOrDefault() ?? throw new NexusApiException("Nexus не прислал ссылку на скачивание.");
        return link.Uri;
    }
}
