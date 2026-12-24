using System.Net;
using System.Text;
using System.Text.Json;
using NigerianNewsGrid.Client;
using NigerianNewsGrid.Client.Models;
using Xunit;

namespace NewsApiClientTests;

public class RecapClientTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    [Fact]
    public async Task GetLatestRecapAsync_DeserializesWeeklyRecapDtoCorrectly()
    {
        var sample = new WeeklyRecapDto(
            Id: "recap-1",
            WeekKey: "2026-W50",
            Slug: "nigeria-news-recap-dec-7-13-2026",
            Title: "Nigeria Weekly News Recap: Dec 7–13, 2026",
            MetaDescription: "Original weekly synthesis of Nigeria's top stories.",
            WeekStartUtc: new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc),
            WeekEndUtc: new DateTime(2026, 12, 13, 17, 0, 0, DateTimeKind.Utc),
            EditorialIntro: "A decisive week for fiscal policy and energy markets.",
            EditorNote: null,
            AuthorName: "News Stand NG Editorial Desk",
            AuthorRole: "Editorial Team",
            ReviewedBy: null,
            ReviewedAtUtc: null,
            AutoPublishAtUtc: null,
            IsAutoPublished: false,
            ScriptText: "Welcome to News Stand NG.",
            AudioUrl: "https://cdn.newsstand.ng/audio/w50.mp3",
            AudioDurationSeconds: 180,
            VideoUrl: null,
            ThumbnailUrl: null,
            MediaStatus: "Ready",
            Status: "Published",
            GeneratedAtUtc: DateTime.UtcNow,
            PublishedAtUtc: DateTime.UtcNow,
            UpdatedAtUtc: DateTime.UtcNow,
            Categories:
            [
                new RecapCategoryGroupDto("Politics",
                [
                    new RecapItemDto(
                        "item-1", "tax-reform-bill-advances", "Politics", 1, "Tax Reform Bill Advances",
                        "Summary", "Paragraph 1 narrative.\n\nParagraph 2 context.", ["Tax Reform", "Politics"], "Gemini-Grounded",
                        true, DateTime.UtcNow.AddDays(-10),
                        "Started last week", "Passed second reading", "Heads to committee",
                        [new RecapTimelineStepDto("Dec 10", "Passed second reading", "Punch")],
                        "Script", 4, 6, 18.5, "cluster-1", "tax-reform-bill", "art-1", "tax-bill-1", null, DateTime.UtcNow,
                        ComicImageUrl: "/api/v1/recap/comics/tax-reform-bill-abc123.webp",
                        ComicPrompt: "Classic Nigerian editorial cartoon of scales",
                        ComicCaption: "Weighing the states' share.",
                        ComicStatus: "Ready")
                ])
            ],
            Personalities:
            [
                new RecapPersonalityDto(
                    "p-1", "t-1", "bola-tinubu", "Bola Tinubu", "President", "Politics",
                    1, 12, 4, "Led fiscal consultations.", "Bill advances to committee.", "Script", null, ["cluster-1"])
            ]);

        var json = JsonSerializer.Serialize(sample, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        var client = new NigerianNewsGrid.Client.NewsApiClient(new HttpClient(new StubHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            })))
        {
            BaseUrl = "https://api.newsstand.ng"
        };

        var result = await client.GetLatestRecapAsync("Politics");

        Assert.NotNull(result);
        Assert.Equal("2026-W50", result!.WeekKey);
        Assert.Equal("nigeria-news-recap-dec-7-13-2026", result.Slug);
        Assert.Single(result.Categories);
        Assert.True(result.Categories[0].Items[0].IsMultiWeekThread);
        Assert.Equal("/api/v1/recap/comics/tax-reform-bill-abc123.webp", result.Categories[0].Items[0].DisplayImageUrl);
        Assert.Equal("Ready", result.Categories[0].Items[0].ComicStatus);
        Assert.Single(result.Personalities);
        Assert.Equal("Bola Tinubu", result.Personalities[0].Name);
    }

    [Fact]
    public async Task GetRecapEditionsAsync_DeserializesArchivePageCorrectly()
    {
        var page = new RecapEditionsPageDto(
            Editions:
            [
                new RecapEditionSummaryDto(
                    "recap-1", "2026-W50", "nigeria-news-recap-dec-7-13-2026",
                    "Nigeria Weekly News Recap", "Desc",
                    DateTime.UtcNow.AddDays(-7), DateTime.UtcNow,
                    "News Stand NG Editorial Desk", "Published", "None",
                    false, null, DateTime.UtcNow, DateTime.UtcNow, 12, 6, null)
            ],
            Page: 1,
            PageSize: 12,
            TotalCount: 1,
            TotalPages: 1);

        var json = JsonSerializer.Serialize(page, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        var client = new NigerianNewsGrid.Client.NewsApiClient(new HttpClient(new StubHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            })))
        {
            BaseUrl = "https://api.newsstand.ng"
        };

        var result = await client.GetRecapEditionsAsync(1, 12);

        Assert.NotNull(result);
        Assert.Single(result!.Editions);
        Assert.Equal("nigeria-news-recap-dec-7-13-2026", result.Editions[0].Slug);
        Assert.Equal("Weekly", result.Editions[0].Cadence);
        Assert.False(result.Editions[0].IsDaily);
    }

    [Fact]
    public async Task GetLatestAndEditions_PassCadenceQueryParam_AndDeserializeDailyCadence()
    {
        var requestedUris = new List<string>();
        var dailySample = new WeeklyRecapDto(
            Id: "recap-daily-1",
            WeekKey: "2026-12-24",
            Slug: "nigeria-daily-news-recap-dec-24-2026",
            Title: "Nigeria Daily News Recap: Dec 24, 2026",
            MetaDescription: "Today's Nigerian news digest.",
            WeekStartUtc: new DateTime(2026, 12, 23, 17, 0, 0, DateTimeKind.Utc),
            WeekEndUtc: new DateTime(2026, 12, 24, 17, 0, 0, DateTimeKind.Utc),
            EditorialIntro: "Top developments across Nigeria today.",
            EditorNote: null,
            AuthorName: "News Stand NG Editorial Desk",
            AuthorRole: "Editorial Team",
            ReviewedBy: null,
            ReviewedAtUtc: null,
            AutoPublishAtUtc: null,
            IsAutoPublished: true,
            ScriptText: "Welcome to News Stand NG.",
            AudioUrl: null,
            AudioDurationSeconds: null,
            VideoUrl: null,
            ThumbnailUrl: null,
            MediaStatus: "None",
            Status: "Published",
            GeneratedAtUtc: DateTime.UtcNow,
            PublishedAtUtc: DateTime.UtcNow,
            UpdatedAtUtc: DateTime.UtcNow,
            Categories: [],
            Personalities: [],
            Cadence: "Daily");

        var editionsSample = new RecapEditionsPageDto(
            Editions:
            [
                new RecapEditionSummaryDto(
                    "recap-daily-1", "2026-12-24", "nigeria-daily-news-recap-dec-24-2026",
                    "Nigeria Daily News Recap: Dec 24, 2026", "Desc",
                    dailySample.WeekStartUtc, dailySample.WeekEndUtc,
                    "News Stand NG Editorial Desk", "Published", "None",
                    true, null, DateTime.UtcNow, DateTime.UtcNow, 6, 3, null, Cadence: "Daily")
            ],
            Page: 1,
            PageSize: 10,
            TotalCount: 1,
            TotalPages: 1);

        var opts = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var client = new NigerianNewsGrid.Client.NewsApiClient(new HttpClient(new StubHandler(req =>
        {
            var uriStr = req.RequestUri!.ToString();
            requestedUris.Add(uriStr);
            var payload = uriStr.Contains("/editions")
                ? JsonSerializer.Serialize(editionsSample, opts)
                : JsonSerializer.Serialize(dailySample, opts);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        })))
        {
            BaseUrl = "https://api.newsstand.ng"
        };

        var latest = await client.GetLatestRecapAsync(cadence: "Daily");
        var page = await client.GetRecapEditionsAsync(page: 1, pageSize: 10, cadence: "Daily");

        Assert.NotNull(latest);
        Assert.Equal("Daily", latest!.Cadence);
        Assert.True(latest.IsDaily);
        Assert.Equal("DAILY RECAP", latest.CadenceBadge);

        Assert.NotNull(page);
        Assert.Single(page!.Editions);
        Assert.True(page.Editions[0].IsDaily);
        Assert.Equal("Daily · 2026-12-24", page.Editions[0].ChipLabel);

        Assert.Contains(requestedUris, u => u.Contains("api/v1/recap/latest?cadence=Daily"));
        Assert.Contains(requestedUris, u => u.Contains("api/v1/recap/editions?page=1&pageSize=10&cadence=Daily"));
    }
}
