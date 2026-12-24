using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NewsApi.Controllers;
using NewsApi.Data;
using NewsApi.Models;
using Xunit;

namespace NewsApi.Tests;

public class SeoSitemapEndpointTests
{
    private NewsDbContext CreateInMemoryDb(string name)
    {
        var options = new DbContextOptionsBuilder<NewsDbContext>()
            .UseInMemoryDatabase(databaseName: name)
            .Options;
        return new NewsDbContext(options);
    }

    [Fact]
    public async Task GetSitemapEntries_NewsType_FiltersToRolling48Hours_AndExcludesSponsored()
    {
        var db = CreateInMemoryDb(Guid.NewGuid().ToString());

        var recentNews = new Article
        {
            Id = "art_fresh",
            Title = "Recent Breaking News",
            Slug = "recent-breaking-news-111111",
            PublishedAt = DateTime.UtcNow.AddHours(-10),
            IsSponsored = false
        };

        var staleNews = new Article
        {
            Id = "art_stale",
            Title = "Old News Story From Last Week",
            Slug = "old-news-story-222222",
            PublishedAt = DateTime.UtcNow.AddHours(-72),
            IsSponsored = false
        };

        var sponsoredNews = new Article
        {
            Id = "art_sponsored",
            Title = "Commercial Paid Campaign",
            Slug = "commercial-paid-campaign-333333",
            PublishedAt = DateTime.UtcNow.AddHours(-5),
            IsSponsored = true
        };

        db.Articles.AddRange(recentNews, staleNews, sponsoredNews);
        await db.SaveChangesAsync();

        var controller = new SeoController(db, NullLogger<SeoController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await controller.GetSitemapEntries(type: "news");

        var okResult = Assert.IsType<OkObjectResult>(result);
        var response = Assert.IsType<SitemapEntriesResponse>(okResult.Value);

        Assert.Equal("news", response.Type);
        Assert.Single(response.Entries);
        Assert.Equal($"/news/{recentNews.Slug}", response.Entries[0].Loc);
        Assert.Equal("News Stand NG", response.Entries[0].PublicationName);
        Assert.Equal("en", response.Entries[0].PublicationLanguage);
    }

    [Fact]
    public async Task GetSitemapEntries_CategoriesType_ReturnsCanonicalCategories()
    {
        var db = CreateInMemoryDb(Guid.NewGuid().ToString());
        var controller = new SeoController(db, NullLogger<SeoController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await controller.GetSitemapEntries(type: "categories");

        var okResult = Assert.IsType<OkObjectResult>(result);
        var response = Assert.IsType<SitemapEntriesResponse>(okResult.Value);

        Assert.Equal(7, response.TotalCount);
        Assert.Contains(response.Entries, e => e.Loc == "/category/politics");
        Assert.Contains(response.Entries, e => e.Loc == "/category/business");
        Assert.Contains(response.Entries, e => e.Loc == "/category/technology");
    }

    [Fact]
    public async Task GetSitemapEntries_InvalidType_ReturnsBadRequest()
    {
        var db = CreateInMemoryDb(Guid.NewGuid().ToString());
        var controller = new SeoController(db, NullLogger<SeoController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await controller.GetSitemapEntries(type: "unsupported-type");

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        var error = Assert.IsType<ErrorResponseDto>(badRequest.Value);
        Assert.Equal("INVALID_TYPE", error.Error.Code);
    }

    [Fact]
    public async Task GetSitemapEntries_NewsType_PrioritizesFreshOriginalRecapStoriesAheadOfAggregatedArticles()
    {
        var db = CreateInMemoryDb(Guid.NewGuid().ToString());

        db.Articles.Add(new Article
        {
            Id = "art_fresh_1",
            Title = "Aggregated Breaking Story",
            Slug = "aggregated-breaking-story-111111",
            PublishedAt = DateTime.UtcNow.AddHours(-2),
            IsSponsored = false
        });

        db.WeeklyRecaps.Add(new WeeklyRecap
        {
            Id = "recap-fresh-1",
            WeekKey = "2026-W51",
            Slug = "nigeria-news-recap-dec-14-20-2026",
            Title = "Nigeria Weekly News Recap",
            Status = RecapStatus.Published,
            PublishedAtUtc = DateTime.UtcNow.AddHours(-3),
            UpdatedAtUtc = DateTime.UtcNow.AddHours(-1),
            Items =
            [
                new WeeklyRecapItem
                {
                    Id = "recap-item-1",
                    WeeklyRecapId = "recap-fresh-1",
                    Category = "Politics",
                    Rank = 1,
                    Headline = "Inside the Senate's Tax Reform Showdown",
                    Slug = "inside-the-senates-tax-reform-showdown",
                    PublishedAtUtc = DateTime.UtcNow.AddHours(-3)
                }
            ]
        });

        await db.SaveChangesAsync();

        var controller = new SeoController(db, NullLogger<SeoController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await controller.GetSitemapEntries(type: "news");
        var okResult = Assert.IsType<OkObjectResult>(result);
        var response = Assert.IsType<SitemapEntriesResponse>(okResult.Value);

        Assert.Equal(2, response.TotalCount);
        Assert.Equal("/recap/nigeria-news-recap-dec-14-20-2026/inside-the-senates-tax-reform-showdown", response.Entries[0].Loc);
        Assert.Equal(1.0, response.Entries[0].Priority);
        Assert.Equal("/news/aggregated-breaking-story-111111", response.Entries[1].Loc);
    }
}
