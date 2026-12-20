using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using NigerianNewsGrid.Client.Models;

namespace NewsStandNG_DesktopApp.Services;

public sealed class NewsApiClient : IDisposable
{
    public const string DefaultProductionUrl = "https://api.newsstand.ng";
    private const int PageSize = 48;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    private readonly string _baseUrl =
        Environment.GetEnvironmentVariable("NEWSSTAND_API_BASE_URL") ?? DefaultProductionUrl;

    public string BaseUrl => _baseUrl.TrimEnd('/');

    public async Task<IReadOnlyList<BriefingItem>> GetArticlesAsync(
        string? category,
        string? search,
        CancellationToken cancellationToken)
    {
        var requestUri = BuildArticlesUri(category, search);
        using var response = await _httpClient.GetAsync(requestUri, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(cancellationToken);
            if (detail.Length > 240)
            {
                detail = detail[..240];
            }

            var message = $"News API returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).";
            if (!string.IsNullOrWhiteSpace(detail))
            {
                message += $" {detail}";
            }

            throw new HttpRequestException(message, null, response.StatusCode);
        }

        var articles = await response.Content.ReadFromJsonAsync<List<BriefingItem>>(
            JsonOptions,
            cancellationToken);

        return articles ?? [];
    }

    private Uri BuildArticlesUri(string? category, string? search)
    {
        var baseUrl = BaseUrl;
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(
                "NEWSSTAND_API_BASE_URL must be an absolute HTTP or HTTPS URL.");
        }

        var query = new List<string>
        {
            $"page=1",
            $"pageSize={PageSize}"
        };

        if (!string.IsNullOrWhiteSpace(category) &&
            !category.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            query.Add($"category={Uri.EscapeDataString(category)}");
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            query.Add($"search={Uri.EscapeDataString(search.Trim())}");
        }

        return new Uri(baseUri, $"api/v1/articles?{string.Join("&", query)}");
    }

    public void Dispose() => _httpClient.Dispose();
}
