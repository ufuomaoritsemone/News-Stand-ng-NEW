using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using NewsApi.Data;
using NewsApi.Models;
using NewsApi.Services;
using Xunit;

namespace NewsApi.Tests;

public class SponsoredArticlesTests
{
    private static NewsDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<NewsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new NewsDbContext(options);
    }

    [Fact]
    public async Task GetSponsoredArticles_PlatformMobile_ReturnsAllAndMobileCaseInsensitive_AndExcludesWeb()
    {
        using var db = CreateDb();
        var cache = new MemoryCache(new MemoryCacheOptions());
        var slugService = new SlugService();
        var briefingService = new BriefingService(db, cache, NullLogger<BriefingService>.Instance, slugService);
        var ingestionService = new ArticleIngestionService(db, slugService, briefingService, NullLogger<ArticleIngestionService>.Instance);

        var now = DateTime.UtcNow;
        db.Articles.AddRange(
            new Article { Id = "sp-all", Title = "All Platforms Campaign", Slug = "all-platforms", IsSponsored = true, SponsorName = "Brand A", TargetPlatform = "All", PlacementZone = "MainPage_InFeed", PublishedAt = now.AddHours(-2) },
            new Article { Id = "sp-all-lower", Title = "Lowercase All Campaign", Slug = "all-lower", IsSponsored = true, SponsorName = "Brand B", TargetPlatform = "all", PlacementZone = "MainPage_InFeed", PublishedAt = now.AddHours(-1) },
            new Article { Id = "sp-mobile", Title = "Mobile Only Campaign", Slug = "mobile-only", IsSponsored = true, SponsorName = "Brand C", TargetPlatform = "Mobile", PlacementZone = "MainPage_HeroSpotlight", PublishedAt = now },
            new Article { Id = "sp-empty-platform", Title = "Empty Platform Campaign", Slug = "empty-plat", IsSponsored = true, SponsorName = "Brand D", TargetPlatform = "", PlacementZone = "MainPage_PartnerShelf", PublishedAt = now.AddHours(-3) },
            new Article { Id = "sp-web", Title = "Web Only Campaign", Slug = "web-only", IsSponsored = true, SponsorName = "Brand E", TargetPlatform = "Web", PlacementZone = "MainPage_InFeed", PublishedAt = now }
        );
        await db.SaveChangesAsync();

        var results = await ingestionService.GetSponsoredArticlesAsync(platform: "Mobile", activeOnly: true);

        Assert.Equal(4, results.Count);
        Assert.Contains(results, r => r.Id == "sp-all");
        Assert.Contains(results, r => r.Id == "sp-all-lower");
        Assert.Contains(results, r => r.Id == "sp-mobile");
        Assert.Contains(results, r => r.Id == "sp-empty-platform");
        Assert.DoesNotContain(results, r => r.Id == "sp-web");
    }

    [Fact]
    public async Task GetSponsoredArticles_ActiveOnlyTrue_ExcludesExpired_AndOrdersByPinnedAndPriority()
    {
        using var db = CreateDb();
        var cache = new MemoryCache(new MemoryCacheOptions());
        var slugService = new SlugService();
        var briefingService = new BriefingService(db, cache, NullLogger<BriefingService>.Instance, slugService);
        var ingestionService = new ArticleIngestionService(db, slugService, briefingService, NullLogger<ArticleIngestionService>.Instance);

        var now = DateTime.UtcNow;
        db.Articles.AddRange(
            new Article { Id = "sp-expired", Title = "Expired Hero", Slug = "expired-hero", IsSponsored = true, SponsorName = "Old", TargetPlatform = "All", PlacementZone = "MainPage_HeroSpotlight", CampaignExpiresAt = now.AddHours(-1), IsPinned = true, PriorityWeight = 10, PublishedAt = now },
            new Article { Id = "sp-low", Title = "Normal Priority", Slug = "low-prio", IsSponsored = true, SponsorName = "Low", TargetPlatform = "All", PlacementZone = "MainPage_HeroSpotlight", CampaignExpiresAt = now.AddDays(7), IsPinned = false, PriorityWeight = 1, PublishedAt = now },
            new Article { Id = "sp-high", Title = "High Priority", Slug = "high-prio", IsSponsored = true, SponsorName = "High", TargetPlatform = "All", PlacementZone = "MainPage_HeroSpotlight", CampaignExpiresAt = now.AddDays(7), IsPinned = false, PriorityWeight = 10, PublishedAt = now.AddDays(-2) },
            new Article { Id = "sp-pinned", Title = "Pinned Hero", Slug = "pinned-hero", IsSponsored = true, SponsorName = "Pinned", TargetPlatform = "All", PlacementZone = "MainPage_HeroSpotlight", CampaignExpiresAt = null, IsPinned = true, PriorityWeight = 1, PublishedAt = now.AddDays(-5) }
        );
        await db.SaveChangesAsync();

        var activeResults = await ingestionService.GetSponsoredArticlesAsync(platform: "Mobile", zone: "MainPage_HeroSpotlight", activeOnly: true);
        var allResults = await ingestionService.GetSponsoredArticlesAsync(platform: null, zone: null, activeOnly: false);

        Assert.Equal(3, activeResults.Count);
        Assert.DoesNotContain(activeResults, r => r.Id == "sp-expired");
        Assert.Equal("sp-pinned", activeResults[0].Id);
        Assert.Equal("sp-high", activeResults[1].Id);
        Assert.Equal("sp-low", activeResults[2].Id);

        // Admin dashboard path (activeOnly: false) still sees expired campaigns
        Assert.Equal(4, allResults.Count);
    }

    [Fact]
    public async Task GetBriefings_IncludesUnpinnedAllPlatformInFeedSponsor_EvenWhenCategoryHasManyNewerOrganicArticles()
    {
        using var db = CreateDb();
        var cache = new MemoryCache(new MemoryCacheOptions());
        var slugService = new SlugService();
        var briefingService = new BriefingService(db, cache, NullLogger<BriefingService>.Instance, slugService);

        var now = DateTime.UtcNow;

        // Add 10 distinct newer organic Business articles (more than topPerCategory = 5)
        string[] distinctHeadlines =
        [
            "Dangote Refinery Expands Petrol Distribution Across Northern Corridors",
            "Central Bank Adjusts Treasury Bill Auction Yields for Institutional Investors",
            "Lagos Port Authority Digitizes Cargo Clearance Customs Workflow",
            "Nigerian Aviation Operators Request Jet Fuel Import Duty Relief",
            "Fintech Startup Launches Cross-Border Remittance Rails in Abuja",
            "Cocoa Export Revenues Surge Across Ondo and Cross River Farms",
            "Telecom Regulators Approve Fibre Optic Expansion Along Coastal Highways",
            "Commercial Banks Unveil Green Solar Credit Facilities for Manufacturers",
            "Rail Freight Volumes Rise Between Apapa Terminal and Ibadan Dry Port",
            "Capital Market Commission Releases Revised Retail Bond Rules"
        ];

        for (int i = 0; i < distinctHeadlines.Length; i++)
        {
            db.Articles.Add(new Article
            {
                Id = $"org-biz-{i + 1}",
                Title = distinctHeadlines[i],
                Summary = $"Coverage of {distinctHeadlines[i]}.",
                Source = "BusinessDay",
                Category = "Business",
                Slug = $"org-biz-{i + 1}",
                PublishedAt = now.AddMinutes(-(i + 1)),
                IsSponsored = false
            });
        }

        // Add an UNPINNED All-platform MainPage_InFeed sponsored post published 5 days ago (outside 3-day cutoff!)
        db.Articles.Add(new Article
        {
            Id = "sp-all-unpinned",
            Title = "Partner Growth Fund for Nigerian SMEs",
            Summary = "Direct sponsored partner press release.",
            Source = "Partner Brand (Sponsored)",
            Category = "Business",
            Slug = "partner-growth-fund",
            PublishedAt = now.AddDays(-5),
            IsSponsored = true,
            IsPinned = false,
            SponsorName = "Partner Brand",
            TargetPlatform = "All",
            PlacementZone = "MainPage_InFeed",
            TargetPosition = 3,
            PriorityWeight = 5,
            CampaignExpiresAt = now.AddDays(10)
        });

        // Add a Web-only sponsor and an InArticle sponsor that must NOT leak into briefing organic slots
        db.Articles.Add(new Article
        {
            Id = "sp-web-only",
            Title = "Web Only Sponsor",
            Category = "Business",
            Slug = "web-only-sp",
            PublishedAt = now,
            IsSponsored = true,
            IsPinned = true,
            TargetPlatform = "Web",
            PlacementZone = "MainPage_InFeed",
            CampaignExpiresAt = now.AddDays(10)
        });
        db.Articles.Add(new Article
        {
            Id = "sp-inarticle",
            Title = "In Article Sponsor",
            Category = "Business",
            Slug = "inarticle-sp",
            PublishedAt = now,
            IsSponsored = true,
            IsPinned = true,
            TargetPlatform = "All",
            PlacementZone = "InArticle_Header",
            CampaignExpiresAt = now.AddDays(10)
        });

        await db.SaveChangesAsync();

        var result = await briefingService.GetBriefingsAsync(topPerCategory: 5);
        var businessGroup = result.Categories.Single(c => c.Category.Equals("Business", StringComparison.OrdinalIgnoreCase));

        Assert.Contains(businessGroup.Top, i => i.Id == "sp-all-unpinned" && i.IsSponsored && i.TargetPosition == 3 && i.CampaignExpiresAt != null);
        Assert.DoesNotContain(businessGroup.Top, i => i.Id == "sp-web-only");
        Assert.DoesNotContain(businessGroup.Top, i => i.Id == "sp-inarticle");
        // Organic stories still retain all 5 slots
        Assert.Equal(5, businessGroup.Top.Count(i => !i.IsSponsored));
    }

    [Fact]
    public void MapToArticleDto_PreservesTargetPositionAndPriorityWeight()
    {
        var slugService = new SlugService();
        var article = new Article
        {
            Id = "sp-map-1",
            Title = "Mapped Sponsor",
            Slug = "mapped-sponsor",
            IsSponsored = true,
            SponsorName = "Acme NG",
            TargetPlatform = "All",
            PlacementZone = "MainPage_InFeed",
            TargetPosition = 5,
            PriorityWeight = 10,
            CampaignExpiresAt = DateTime.UtcNow.AddDays(7)
        };

        var dto = ArticleIngestionService.MapToArticleDto(article, slugService, includeContent: false);

        Assert.Equal(5, dto.TargetPosition);
        Assert.Equal(10, dto.PriorityWeight);
        Assert.Equal("All", dto.TargetPlatform);
        Assert.Equal("MainPage_InFeed", dto.PlacementZone);
    }
}
