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
        Assert.Contains(sitemap, s => s.Stories != null && s.Stories.Any(st => st.Slug == story.Slug && st.Headline == story.Headline));

        // Verify story-level backlink resolution for /news/{articleSlug}
        var backlinks = await service.GetBacklinksAsync(articleSlug: article.Slug);
        Assert.NotNull(backlinks);

        indexNowMock.Verify(
            x => x.EnqueueUrlsAsync(
                It.Is<IEnumerable<string>>(urls => urls.Any(u => u.EndsWith($"/recap/{recap.Slug}/{story.Slug}"))),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task GetBacklinksAsync_ResolvesDirectRecapStoryFromArticleSlugAndClusterSlug()
    {
        using var db = CreateInMemoryDb();
        var article = new Article
        {
            Id = "art-link-1",
            Title = "NNPC Reviews Depot Pricing",
            Slug = "nnpc-reviews-depot-pricing-abc123",
            Category = "Business",
            Url = "https://example.com/nnpc-depot",
            PublishedAt = DateTime.UtcNow.AddDays(-1)
        };
        db.Articles.Add(article);

        db.WeeklyRecaps.Add(new WeeklyRecap
        {
            Id = "recap-bl-1",
            WeekKey = "2026-W51",
            Slug = "nigeria-news-recap-dec-14-20-2026",
            Title = "Nigeria Weekly News Recap",
            Status = RecapStatus.Published,
            PublishedAtUtc = DateTime.UtcNow.AddHours(-5),
            UpdatedAtUtc = DateTime.UtcNow.AddHours(-2),
            Items =
            [
                new WeeklyRecapItem
                {
                    Id = "item-bl-1",
                    WeeklyRecapId = "recap-bl-1",
                    Category = "Business",
                    Rank = 1,
                    Headline = "What NNPC's Depot Shift Means for Pump Prices",
                    Slug = "what-nnpcs-depot-shift-means-for-pump-prices",
                    RecapSummary = "Original breakdown of fuel depot pricing across Nigeria.",
                    StoryClusterSlug = "nnpc-depot-pricing-shift",
                    LeadArticleId = article.Id,
                    LeadArticleSlug = article.Slug,
                    ComicImageUrl = "/api/v1/recap/comics/nnpc.webp"
                }
            ]
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);

        var byArticle = await service.GetBacklinksAsync(articleSlug: article.Slug);
        Assert.Single(byArticle);
        Assert.Equal("what-nnpcs-depot-shift-means-for-pump-prices", byArticle[0].StorySlug);
        Assert.Equal("What NNPC's Depot Shift Means for Pump Prices", byArticle[0].StoryHeadline);
        Assert.Equal("/api/v1/recap/comics/nnpc.webp", byArticle[0].ComicImageUrl);

        var byCluster = await service.GetBacklinksAsync(storyClusterSlug: "nnpc-depot-pricing-shift");
        Assert.Single(byCluster);
        Assert.Equal("what-nnpcs-depot-shift-means-for-pump-prices", byCluster[0].StorySlug);
    }

    [Fact]
    public async Task GenerateRecapAsync_DailyCadence_UsesDailyKeyAndSlug_AndEnforcesLeanCaps()
    {
        using var db = CreateInMemoryDb();
        // Thursday Dec 24, 2026 18:00 WAT = 17:00 UTC
        var thursdayUtc = new DateTime(2026, 12, 24, 17, 0, 0, DateTimeKind.Utc);

        var people = new[]
        {
            new Topic { Id = "p1", Slug = "bola-tinubu", Name = "Bola Tinubu", Type = TopicType.Person },
            new Topic { Id = "p2", Slug = "olayemi-cardoso", Name = "Olayemi Cardoso", Type = TopicType.Person },
            new Topic { Id = "p3", Slug = "aliko-dangote", Name = "Aliko Dangote", Type = TopicType.Person },
            new Topic { Id = "p4", Slug = "ngozi-okonjo", Name = "Ngozi Okonjo", Type = TopicType.Person },
            new Topic { Id = "p5", Slug = "mele-kyari", Name = "Mele Kyari", Type = TopicType.Person }
        };
        db.Topics.AddRange(people);

        var categories = new[] { "Politics", "Business", "Entertainment", "International", "Technology" };
        int idx = 0;
        foreach (var cat in categories)
        {
            for (int n = 1; n <= 3; n++)
            {
                idx++;
                var art = new Article
                {
                    Id = $"daily-art-{idx}",
                    Title = $"{cat} headline #{n} breaks across Lagos and Abuja",
                    Summary = $"Major {cat} update #{n} reported today.",
                    Category = cat,
                    Source = $"Outlet {n}",
                    Url = $"https://example.com/daily/{idx}",
                    PublishedAt = thursdayUtc.AddHours(-n)
                };
                db.Articles.Add(art);
                db.ArticleTopics.Add(new ArticleTopic { ArticleId = art.Id, TopicId = people[idx % people.Length].Id });
            }
        }
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var daily = await service.GenerateRecapAsync(new GenerateRecapRequest(
            WeekEndUtc: thursdayUtc,
            ForceRegenerate: true,
            PublishImmediately: false,
            Cadence: RecapCadence.Daily));

        Assert.Equal(RecapCadence.Daily, daily.Cadence);
        Assert.Equal("2026-12-24", daily.WeekKey);
        Assert.Equal("nigeria-daily-news-recap-dec-24-2026", daily.Slug);
        Assert.Equal(RecapStatus.PendingReview, daily.Status);
        Assert.NotNull(daily.AutoPublishAtUtc);

        var allItems = daily.Categories.SelectMany(c => c.Items).ToList();
        Assert.InRange(allItems.Count, 1, 8);
        Assert.All(daily.Categories, g => Assert.True(g.Items.Count <= 2, $"Category {g.Category} exceeded daily cap of 2."));
        Assert.True(daily.Personalities.Count <= 3);
    }

    [Fact]
    public async Task GenerateRecapAsync_DailyCadence_OnSunday_ThrowsUnlessOverridden()
    {
        using var db = CreateInMemoryDb();
        // Sunday Dec 27, 2026 18:00 WAT = 17:00 UTC
        var sundayUtc = new DateTime(2026, 12, 27, 17, 0, 0, DateTimeKind.Utc);
        db.Articles.Add(new Article
        {
            Id = "sun-art-1",
            Title = "Sunday policy brief released in Abuja",
            Summary = "Quiet Sunday headline.",
            Category = "Politics",
            Source = "Punch",
            Url = "https://example.com/sun-1",
            PublishedAt = sundayUtc.AddHours(-2)
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GenerateRecapAsync(new GenerateRecapRequest(
                WeekEndUtc: sundayUtc,
                Cadence: RecapCadence.Daily)));

        // Explicit admin override still works when requested
        var overridden = await service.GenerateRecapAsync(new GenerateRecapRequest(
            WeekEndUtc: sundayUtc,
            Cadence: RecapCadence.Daily,
            AllowSundayDailyOverride: true));
        Assert.Equal(RecapCadence.Daily, overridden.Cadence);
        Assert.Equal("2026-12-27", overridden.WeekKey);
    }

    [Fact]
    public async Task GenerateRecapAsync_DailyAntiRepetition_SkipsStagnantCluster_IncludesFreshUpdates()
    {
        using var db = CreateInMemoryDb();
        var wednesdayUtc = new DateTime(2026, 12, 23, 17, 0, 0, DateTimeKind.Utc);
        var thursdayUtc = new DateTime(2026, 12, 24, 17, 0, 0, DateTimeKind.Utc);

        var stagnantArticle = new Article
        {
            Id = "stag-art-1",
            Title = "Yesterday stagnant policy headline",
            Summary = "Published yesterday before Wednesday recap.",
            Category = "Politics",
            Source = "Punch",
            Url = "https://example.com/stag-1",
            PublishedAt = wednesdayUtc.AddHours(-1)
        };
        var stagnantCluster = new StoryCluster
        {
            Id = "cluster-stagnant",
            Slug = "stagnant-policy-cluster",
            Title = "Stagnant Policy Story",
            SourceCount = 4,
            ArticleCount = 4,
            CreatedAt = wednesdayUtc.AddHours(-4),
            UpdatedAt = thursdayUtc.AddHours(-2) // metadata touched, no new article since Wednesday recap
        };

        var freshOldArticle = new Article
        {
            Id = "fresh-art-old",
            Title = "Power grid debate starts Wednesday",
            Summary = "Initial report.",
            Category = "Business",
            Source = "BusinessDay",
            Url = "https://example.com/fresh-old",
            PublishedAt = wednesdayUtc.AddHours(-2)
        };
        var freshNewArticle = new Article
        {
            Id = "fresh-art-new",
            Title = "NERC announces new grid tariff adjustment today",
            Summary = "Fresh development on Thursday afternoon.",
            Category = "Business",
            Source = "Premium Times",
            Url = "https://example.com/fresh-new",
            PublishedAt = thursdayUtc.AddHours(-3)
        };
        var activeCluster = new StoryCluster
        {
            Id = "cluster-active",
            Slug = "grid-tariff-update",
            Title = "NERC Grid Tariff Update",
            SourceCount = 3,
            ArticleCount = 2,
            CreatedAt = wednesdayUtc.AddHours(-3),
            UpdatedAt = thursdayUtc.AddHours(-3)
        };

        db.Articles.AddRange(stagnantArticle, freshOldArticle, freshNewArticle);
        db.StoryClusters.AddRange(stagnantCluster, activeCluster);
        db.StoryClusterArticles.AddRange(
            new StoryClusterArticle { ClusterId = stagnantCluster.Id, ArticleId = stagnantArticle.Id },
            new StoryClusterArticle { ClusterId = activeCluster.Id, ArticleId = freshOldArticle.Id },
            new StoryClusterArticle { ClusterId = activeCluster.Id, ArticleId = freshNewArticle.Id });

        // Seed yesterday's Daily Recap featuring both clusters
        db.WeeklyRecaps.Add(new WeeklyRecap
        {
            Id = "daily-wed",
            Cadence = RecapCadence.Daily,
            WeekKey = "2026-12-23",
            Slug = "nigeria-daily-news-recap-dec-23-2026",
            Title = "Nigeria Daily News Recap: Dec 23, 2026",
            WeekStartUtc = wednesdayUtc.AddHours(-24),
            WeekEndUtc = wednesdayUtc,
            Status = RecapStatus.Published,
            PublishedAtUtc = wednesdayUtc,
            Items =
            [
                new WeeklyRecapItem
                {
                    Id = "wed-item-1",
                    WeeklyRecapId = "daily-wed",
                    Category = "Politics",
                    Rank = 1,
                    Headline = "Stagnant Policy Story",
                    Slug = "stagnant-policy-story",
                    RecapSummary = "Summary",
                    StoryClusterId = stagnantCluster.Id,
                    LeadArticleId = stagnantArticle.Id
                },
                new WeeklyRecapItem
                {
                    Id = "wed-item-2",
                    WeeklyRecapId = "daily-wed",
                    Category = "Business",
                    Rank = 1,
                    Headline = "Power Grid Debate",
                    Slug = "power-grid-debate",
                    RecapSummary = "Summary",
                    StoryClusterId = activeCluster.Id,
                    LeadArticleId = freshOldArticle.Id
                }
            ]
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var thursdayDaily = await service.GenerateRecapAsync(new GenerateRecapRequest(
            WeekEndUtc: thursdayUtc,
            ForceRegenerate: true,
            PublishImmediately: true,
            Cadence: RecapCadence.Daily));

        var items = thursdayDaily.Categories.SelectMany(c => c.Items).ToList();
        Assert.DoesNotContain(items, i => i.StoryClusterId == stagnantCluster.Id);
        var activeItem = Assert.Single(items, i => i.StoryClusterId == activeCluster.Id);
        Assert.True(activeItem.IsMultiWeekThread);
        Assert.Equal(freshNewArticle.Id, activeItem.LeadArticleId);
    }

    [Fact]
    public void RecapBackgroundService_EvaluateScheduledCadence_DailyMonSat_WeeklyOnlyOnSunday()
    {
        // Monday 17:00 WAT (before 18:00) -> null
        Assert.Null(RecapBackgroundService.EvaluateScheduledCadence(new DateTime(2026, 12, 21, 17, 0, 0), dailyEnabled: true));
        // Monday 18:00 WAT -> Daily
        Assert.Equal(RecapCadence.Daily, RecapBackgroundService.EvaluateScheduledCadence(new DateTime(2026, 12, 21, 18, 0, 0), dailyEnabled: true));
        // Saturday 19:00 WAT -> Daily
        Assert.Equal(RecapCadence.Daily, RecapBackgroundService.EvaluateScheduledCadence(new DateTime(2026, 12, 26, 19, 0, 0), dailyEnabled: true));
        // Saturday 19:00 WAT when daily disabled -> null
        Assert.Null(RecapBackgroundService.EvaluateScheduledCadence(new DateTime(2026, 12, 26, 19, 0, 0), dailyEnabled: false));
        // Sunday 07:00 WAT (before 08:00) -> null
        Assert.Null(RecapBackgroundService.EvaluateScheduledCadence(new DateTime(2026, 12, 27, 7, 0, 0), dailyEnabled: true));
        // Sunday 08:00 WAT -> Weekly (never Daily)
        Assert.Equal(RecapCadence.Weekly, RecapBackgroundService.EvaluateScheduledCadence(new DateTime(2026, 12, 27, 8, 0, 0), dailyEnabled: true));
        // Sunday 19:00 WAT -> Weekly (still never Daily, even when dailyEnabled is true)
        Assert.Equal(RecapCadence.Weekly, RecapBackgroundService.EvaluateScheduledCadence(new DateTime(2026, 12, 27, 19, 0, 0), dailyEnabled: true));
    }

    [Fact]
    public async Task GetLatestAndEditions_FilterByCadence_AndDailyComicModeLeadOnlyCallsComicOnce()
    {
        using var db = CreateInMemoryDb();
        var thursdayUtc = new DateTime(2026, 12, 24, 17, 0, 0, DateTimeKind.Utc);
        db.Articles.AddRange(
            new Article
            {
                Id = "c-art-1",
                Title = "Lead Politics Story for Comic Test",
                Summary = "Top story",
                Category = "Politics",
                Source = "Punch",
                Url = "https://example.com/c-1",
                PublishedAt = thursdayUtc.AddHours(-1)
            },
            new Article
            {
                Id = "c-art-2",
                Title = "Secondary Business Story for Comic Test",
                Summary = "Second story",
                Category = "Business",
                Source = "BusinessDay",
                Url = "https://example.com/c-2",
                PublishedAt = thursdayUtc.AddHours(-2)
            });
        db.WeeklyRecaps.Add(new WeeklyRecap
        {
            Id = "wk-prior",
            Cadence = RecapCadence.Weekly,
            WeekKey = "2026-W51",
            Slug = "nigeria-news-recap-dec-14-20-2026",
            Title = "Nigeria Weekly News Recap: Dec 14–20, 2026",
            WeekStartUtc = thursdayUtc.AddDays(-10),
            WeekEndUtc = thursdayUtc.AddDays(-4),
            Status = RecapStatus.Published,
            PublishedAtUtc = thursdayUtc.AddDays(-4)
        });
        await db.SaveChangesAsync();

        var comicMock = new Mock<IRecapComicService>();
        comicMock.Setup(c => c.IsComicAutoGenerateEnabledAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        comicMock.Setup(c => c.GenerateComicForItemAsync(
                It.IsAny<WeeklyRecapItem>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ComicGenerationResult(true, "/api/v1/recap/comics/lead.webp", "prompt", "caption", "test-model", false, null));

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Recap:GeminiEnabled"] = "true",
                ["Gemini:ApiKey"] = "test-key",
                ["Recap:DailyComicMode"] = RecapComicMode.LeadOnly,
                ["SiteUrl"] = "https://newsstand.ng"
            })
            .Build();

        // Gemini returns non-200 so stories fall back deterministically while apiKey remains non-empty for comic pipeline
        var stubHandler = new StubGeminiHandler((_, _) => new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        var httpFactoryMock = new Mock<IHttpClientFactory>();
        httpFactoryMock.Setup(f => f.CreateClient(It.IsAny<string>()))
            .Returns(() => new HttpClient(stubHandler, disposeHandler: false));

        var service = new RecapService(
            db,
            new SlugService(),
            config,
            httpFactoryMock.Object,
            NullLogger<RecapService>.Instance,
            comicService: comicMock.Object);

        var daily = await service.GenerateRecapAsync(new GenerateRecapRequest(
            WeekEndUtc: thursdayUtc,
            ForceRegenerate: true,
            PublishImmediately: true,
            Cadence: RecapCadence.Daily));

        Assert.Equal(2, daily.Categories.SelectMany(c => c.Items).Count());
        comicMock.Verify(c => c.GenerateComicForItemAsync(
            It.IsAny<WeeklyRecapItem>(),
            It.IsAny<string?>(),
            It.IsAny<string?>(),
            It.IsAny<CancellationToken>()), Times.Once);

        // Verify cadence filtering on Latest and Editions
        var latestAny = await service.GetLatestRecapAsync();
        Assert.Equal(RecapCadence.Daily, latestAny!.Cadence);

        var latestWeekly = await service.GetLatestRecapAsync(cadence: RecapCadence.Weekly);
        Assert.Equal(RecapCadence.Weekly, latestWeekly!.Cadence);
        Assert.Equal("2026-W51", latestWeekly.WeekKey);

        var dailyEditions = await service.GetRecapEditionsAsync(cadence: RecapCadence.Daily);
        Assert.Single(dailyEditions.Editions);
        Assert.All(dailyEditions.Editions, e => Assert.Equal(RecapCadence.Daily, e.Cadence));

        var weeklyEditions = await service.GetRecapEditionsAsync(cadence: RecapCadence.Weekly);
        Assert.Single(weeklyEditions.Editions);
        Assert.All(weeklyEditions.Editions, e => Assert.Equal(RecapCadence.Weekly, e.Cadence));
    }
}
