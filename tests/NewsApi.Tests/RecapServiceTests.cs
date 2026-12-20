using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NewsApi.Controllers;
using NewsApi.Data;
using NewsApi.Models;
using NewsApi.Services;
using Xunit;

namespace NewsApi.Tests;

public class RecapServiceTests
{
    private static NewsDbContext CreateInMemoryDb()
    {
        var options = new DbContextOptionsBuilder<NewsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new NewsDbContext(options);
    }

    private static RecapService CreateService(
        NewsDbContext db,
        Mock<IIndexNowService>? indexNowMock = null,
        HttpMessageHandler? geminiHandler = null,
        string? geminiApiKey = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Recap:GeminiEnabled"] = geminiApiKey is not null ? "true" : "false",
            ["SiteUrl"] = "https://newsstand.ng"
        };
        if (geminiApiKey is not null) settings["Gemini:ApiKey"] = geminiApiKey;

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        var httpFactoryMock = new Mock<IHttpClientFactory>();
        httpFactoryMock.Setup(f => f.CreateClient(It.IsAny<string>()))
            .Returns(() => geminiHandler is not null ? new HttpClient(geminiHandler, disposeHandler: false) : new HttpClient());

        return new RecapService(
            db,
            new SlugService(),
            config,
            httpFactoryMock.Object,
            NullLogger<RecapService>.Instance,
            indexNowMock?.Object);
    }

    private sealed class StubGeminiHandler(Func<HttpRequestMessage, string, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<string> CapturedBodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is not null ? await request.Content.ReadAsStringAsync(cancellationToken) : string.Empty;
            CapturedBodies.Add(body);
            return responder(request, body);
        }
    }

    [Fact]
    public async Task GenerateWeeklyRecap_Detects14DayThread_ExtractsPersonalities_AndUsesKeywordRichSlug()
    {
        using var db = CreateInMemoryDb();
        var weekEndUtc = new DateTime(2026, 12, 13, 17, 0, 0, DateTimeKind.Utc);

        var personTopic = new Topic { Id = "t-tinubu", Slug = "bola-tinubu", Name = "Bola Tinubu", Type = TopicType.Person };
        var themeTopic = new Topic { Id = "t-tax", Slug = "tax-reform", Name = "Tax Reform", Type = TopicType.Theme };
        db.Topics.AddRange(personTopic, themeTopic);

        // Prior week article (Day 10 lookback)
        var priorArticle = new Article
        {
            Id = "art-prior-1",
            Title = "Senate introduces sweeping Tax Reform Bill after presidency briefing",
            Summary = "Lawmakers began reviewing the proposed fiscal overhaul last week.",
            Category = "Politics",
            Source = "Punch Newspaper",
            Url = "https://punchng.com/tax-bill-prior",
            PublishedAt = weekEndUtc.AddDays(-10)
        };

        // Current week articles
        var currentArticle1 = new Article
        {
            Id = "art-curr-1",
            Title = "Bola Tinubu meets governors as Tax Reform Bill passes second reading",
            Summary = "Governors and federal lawmakers reached a compromise on VAT sharing.",
            Category = "Politics",
            Source = "Premium Times",
            Url = "https://premiumtimesng.com/tax-bill-curr-1",
            PublishedAt = weekEndUtc.AddDays(-2)
        };
        var currentArticle2 = new Article
        {
            Id = "art-curr-2",
            Title = "CBN holds interest rate steady amid easing inflation figures",
            Summary = "The Central Bank Monetary Policy Committee maintained the benchmark rate.",
            Category = "Business",
            Source = "BusinessDay",
            Url = "https://businessday.ng/cbn-rate-hold",
            PublishedAt = weekEndUtc.AddDays(-1)
        };

        db.Articles.AddRange(priorArticle, currentArticle1, currentArticle2);
        db.ArticleTopics.AddRange(
            new ArticleTopic { ArticleId = priorArticle.Id, TopicId = personTopic.Id },
            new ArticleTopic { ArticleId = priorArticle.Id, TopicId = themeTopic.Id },
            new ArticleTopic { ArticleId = currentArticle1.Id, TopicId = personTopic.Id },
            new ArticleTopic { ArticleId = currentArticle1.Id, TopicId = themeTopic.Id });

        var cluster = new StoryCluster
        {
            Id = "cluster-tax",
            Slug = "nigeria-tax-reform-bill-senate",
            Title = "Nigeria Tax Reform Bill Advances After Governors' Compromise",
            Summary = "Multi-source coverage of the fiscal reform negotiations.",
            SourceCount = 3,
            ArticleCount = 4,
            CreatedAt = weekEndUtc.AddDays(-3),
            UpdatedAt = weekEndUtc.AddDays(-1)
        };
        db.StoryClusters.Add(cluster);
        db.StoryClusterArticles.Add(new StoryClusterArticle { ClusterId = cluster.Id, ArticleId = currentArticle1.Id });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var recap = await service.GenerateWeeklyRecapAsync(new GenerateRecapRequest(WeekEndUtc: weekEndUtc));

        Assert.Equal(RecapStatus.PendingReview, recap.Status);
        Assert.Equal("nigeria-news-recap-dec-6-13-2026", recap.Slug);
        Assert.NotNull(recap.AutoPublishAtUtc);
        Assert.Equal(RecapService.DefaultEditorialDeskAuthor, recap.AuthorName);
        Assert.Contains(recap.Categories, c => c.Category == "Politics");
        Assert.Contains(recap.Categories, c => c.Category == "Business");

        var politicsItem = recap.Categories.First(c => c.Category == "Politics").Items.First();
        Assert.True(politicsItem.IsMultiWeekThread);
        Assert.False(string.IsNullOrWhiteSpace(politicsItem.OriginContext));
        Assert.Equal("nigeria-tax-reform-bill-senate", politicsItem.StoryClusterSlug);

        Assert.Contains(recap.Personalities, p => p.Name == "Bola Tinubu" && p.TopicSlug == "bola-tinubu");
        Assert.False(string.IsNullOrWhiteSpace(recap.ScriptText));
    }

    [Fact]
    public async Task EditorialReviewAndPublish_UpdatesByline_TransitionsToPublished_AndPingsIndexNow()
    {
        using var db = CreateInMemoryDb();
        var indexNowMock = new Mock<IIndexNowService>();
        var service = CreateService(db, indexNowMock);

        var draft = await service.GenerateWeeklyRecapAsync(new GenerateRecapRequest(
            WeekEndUtc: new DateTime(2026, 12, 13, 17, 0, 0, DateTimeKind.Utc)));

        // Unpublished draft should NOT be returned by public GetLatestRecapAsync
        Assert.Null(await service.GetLatestRecapAsync());

        // Editor updates byline & intro
        var updated = await service.UpdateRecapDraftAsync(draft.Id, new UpdateRecapDraftRequest(
            Title: "Nigeria This Week: Fiscal Reforms & Market Shifts",
            AuthorName: "Ufuoma E.",
            AuthorRole: "Managing Editor",
            EditorNote: "Edited and verified against primary legislative transcripts."));

        Assert.NotNull(updated);
        Assert.Equal("Ufuoma E.", updated!.AuthorName);
        Assert.Equal("Managing Editor", updated.AuthorRole);

        // Editor publishes
        var published = await service.PublishRecapAsync(draft.Id, new PublishRecapRequest(
            ReviewedBy: "Ufuoma E.",
            AuthorName: "Ufuoma E.",
            AuthorRole: "Managing Editor"));

        Assert.NotNull(published);
        Assert.Equal(RecapStatus.Published, published!.Status);
        Assert.False(published.IsAutoPublished);
        Assert.Equal("Ufuoma E.", published.ReviewedBy);
        Assert.NotNull(published.PublishedAtUtc);

        // Public API now returns it
        var live = await service.GetLatestRecapAsync();
        Assert.NotNull(live);
        Assert.Equal(published.Slug, live!.Slug);

        indexNowMock.Verify(
            x => x.EnqueueUrlsAsync(It.Is<IEnumerable<string>>(urls => urls.Any(u => u.EndsWith($"/recap/{published.Slug}"))), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessDueAutoPublishes_PublishesExpiredPendingReviewWithEditorialDeskByline()
    {
        using var db = CreateInMemoryDb();
        var indexNowMock = new Mock<IIndexNowService>();
        var service = CreateService(db, indexNowMock);

        var draft = await service.GenerateWeeklyRecapAsync();
        var entity = await db.WeeklyRecaps.FirstAsync(r => r.Id == draft.Id);
        entity.AutoPublishAtUtc = DateTime.UtcNow.AddMinutes(-5);
        await db.SaveChangesAsync();

        var count = await service.ProcessDueAutoPublishesAsync();
        Assert.Equal(1, count);

        var live = await service.GetLatestRecapAsync();
        Assert.NotNull(live);
        Assert.Equal(RecapStatus.Published, live!.Status);
        Assert.True(live.IsAutoPublished);
        Assert.Equal(RecapService.DefaultEditorialDeskAuthor, live.AuthorName);
    }

    [Fact]
    public async Task UpdateMediaAndControllerEndpoints_WorkEndToEnd()
    {
        using var db = CreateInMemoryDb();
        var service = CreateService(db);
        var cacheStore = new Mock<IOutputCacheStore>();

        var recap = await service.GenerateWeeklyRecapAsync(new GenerateRecapRequest(PublishImmediately: true));

        var controller = new RecapController(service, cacheStore.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var latestAction = await controller.GetLatest();
        var okResult = Assert.IsType<OkObjectResult>(latestAction.Result);
        var dto = Assert.IsType<WeeklyRecapResponseDto>(okResult.Value);
        Assert.Equal(recap.Slug, dto.Slug);
        Assert.False(string.IsNullOrWhiteSpace(controller.Response.Headers.ETag));

        var mediaAction = await controller.UpdateMedia(recap.Id, new UpdateRecapMediaRequest(
            AudioUrl: "https://cdn.newsstand.ng/audio/recap-w50.mp3",
            AudioDurationSeconds: 245,
            MediaStatus: RecapMediaStatus.Ready));
        var mediaOk = Assert.IsType<OkObjectResult>(mediaAction.Result);
        var mediaDto = Assert.IsType<WeeklyRecapResponseDto>(mediaOk.Value);
        Assert.Equal(RecapMediaStatus.Ready, mediaDto.MediaStatus);
        Assert.Equal(245, mediaDto.AudioDurationSeconds);
    }

    [Fact]
    public async Task PerStoryGeminiStorytelling_SendsFullBodyAndKeywordsWithGoogleSearchGrounding_AndServesStandaloneStoryEndpoint()
    {
        using var db = CreateInMemoryDb();
        var indexNowMock = new Mock<IIndexNowService>();
        var weekEndUtc = new DateTime(2026, 12, 13, 17, 0, 0, DateTimeKind.Utc);

        var topic = new Topic { Id = "t-cbn", Slug = "central-bank-of-nigeria", Name = "Central Bank of Nigeria", Type = TopicType.Organization };
        db.Topics.Add(topic);

        var article = new Article
        {
            Id = "art-cbn-1",
            Title = "CBN holds benchmark rate at 27.5%",
            Summary = "MPC keeps policy rate unchanged.",
            Content = "Full reporting body: The Central Bank of Nigeria Monetary Policy Committee voted unanimously in Abuja to hold the benchmark interest rate steady while monitoring naira liquidity and food inflation pressures.",
            Category = "Business",
            Source = "BusinessDay",
            Url = "https://businessday.ng/cbn-rate-decision",
            PublishedAt = weekEndUtc.AddDays(-1)
        };
        db.Articles.Add(article);
        db.ArticleTopics.Add(new ArticleTopic { ArticleId = article.Id, TopicId = topic.Id });
        await db.SaveChangesAsync();

        var geminiJson = """
        {
          "candidates": [{
            "content": {
              "parts": [{
                "text": "{\"headline\":\"Why the Central Bank Hit Pause on Rates as Naira Pressures Shift\",\"recapSummary\":\"The CBN held its benchmark rate steady in Abuja while signalling tighter watch on food inflation.\",\"storyBody\":\"For months, Nigerian borrowers braced for another rate hike. This week in Abuja, the Central Bank of Nigeria opted for patience instead.\\n\\nAccording to BusinessDay, the Monetary Policy Committee voted unanimously to keep the benchmark rate unchanged as naira liquidity showed tentative signs of stabilizing.\\n\\nFor households and small businesses, the pause offers brief breathing room even as food prices remain elevated across major markets.\\n\\nAttention now turns to next month's inflation print to see whether the Central Bank's wait-and-see gamble pays off.\",\"originContext\":null,\"weeklyDevelopment\":\"MPC voted unanimously to hold rates steady.\",\"currentOutcome\":\"Markets await next month's inflation data.\",\"scriptSegment\":\"In business news, the Central Bank of Nigeria held interest rates steady this week.\"}"
              }]
            }
          }]
        }
        """;

        var handler = new StubGeminiHandler((_, body) =>
            new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(geminiJson, System.Text.Encoding.UTF8, "application/json")
            });

        var service = CreateService(db, indexNowMock, handler, geminiApiKey: "test-gemini-key");
        var recap = await service.GenerateWeeklyRecapAsync(new GenerateRecapRequest(WeekEndUtc: weekEndUtc, PublishImmediately: true));

        // Verify Gemini received full body text, strict topical keywords, and google_search grounding tool
        Assert.Contains(handler.CapturedBodies, b =>
            b.Contains("google_search") &&
            b.Contains("Central Bank of Nigeria") &&
            b.Contains("voted unanimously in Abuja"));

        var story = recap.Categories.First(c => c.Category == "Business").Items.First();
        Assert.Equal("Why the Central Bank Hit Pause on Rates as Naira Pressures Shift", story.Headline);
        Assert.Equal("why-the-central-bank-hit-pause-on-rates-as-naira-pressures-shift", story.Slug);
        Assert.Equal(RecapNarrativeEngine.GeminiGrounded, story.NarrativeEngine);
        Assert.Contains("For months, Nigerian borrowers braced", story.StoryBody);
        Assert.Contains("Central Bank of Nigeria", story.Keywords);

        // Verify standalone story endpoint & sitemap story slugs & IndexNow submission
        var detail = await service.GetRecapStoryBySlugAsync(recap.Slug, story.Slug);
        Assert.NotNull(detail);
        Assert.Equal(story.Headline, detail!.Story.Headline);

        var sitemap = await service.GetSitemapEntriesAsync();
        Assert.Contains(sitemap, s => s.Slug == recap.Slug && s.StorySlugs.Contains(story.Slug));

        indexNowMock.Verify(
            x => x.EnqueueUrlsAsync(
                It.Is<IEnumerable<string>>(urls => urls.Any(u => u.EndsWith($"/recap/{recap.Slug}/{story.Slug}"))),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
