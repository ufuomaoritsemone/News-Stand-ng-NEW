using System.Net;
using System.Text;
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
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace NewsApi.Tests;

public class RecapComicServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"recap-comics-test-{Guid.NewGuid():N}");

    public RecapComicServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch { }
    }

    private static string CreateValidBase64Png(int width = 320, int height = 180)
    {
        using var img = new Image<Rgba32>(width, height, new Rgba32(244, 236, 216, 255));
        using var ms = new MemoryStream();
        img.SaveAsPng(ms);
        return Convert.ToBase64String(ms.ToArray());
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, string, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<string> CapturedUrls { get; } = [];
        public List<string> CapturedBodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is not null ? await request.Content.ReadAsStringAsync(cancellationToken) : string.Empty;
            CapturedUrls.Add(request.RequestUri?.ToString() ?? string.Empty);
            CapturedBodies.Add(body);
            return responder(request, body);
        }
    }

    private RecapComicService CreateComicService(StubHttpHandler handler, string? defaultImageModel = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Gemini:ApiKey"] = "test-gemini-key",
                ["Gemini:Model"] = "gemini-3.1-flash-lite",
                ["Recap:ImageModel"] = defaultImageModel ?? RecapComicService.DefaultImageModel,
                ["Recap:ComicStoragePath"] = _tempDir,
                ["Recap:ComicAutoGenerate"] = "true"
            })
            .Build();

        var httpFactory = new Mock<IHttpClientFactory>();
        httpFactory.Setup(f => f.CreateClient(It.IsAny<string>()))
            .Returns(() => new HttpClient(handler, disposeHandler: false));

        return new RecapComicService(
            config,
            httpFactory.Object,
            new SlugService(),
            NullLogger<RecapComicService>.Instance);
    }

    [Fact]
    public async Task GenerateComicForItem_Writes1200x675Webp_ServesViaController_AndBlocksPathTraversal()
    {
        var base64Png = CreateValidBase64Png();
        var artDirectorJson = """
        {
          "candidates": [{
            "content": {
              "parts": [{
                "text": "{\"caricaturePrompt\":\"Nigerian editorial cartoon of lawmakers balancing scales\",\"symbolicPrompt\":\"Symbolic scales over Abuja skyline\",\"caption\":\"Lawmakers weigh the stakes of Nigeria's new fiscal bill.\"}"
              }]
            }
          }]
        }
        """;
        var imageJson = $$"""
        {
          "candidates": [{
            "content": {
              "parts": [{
                "inlineData": { "mimeType": "image/png", "data": "{{base64Png}}" }
              }]
            }
          }]
        }
        """;

        var handler = new StubHttpHandler((req, _) =>
        {
            var isImageCall = req.RequestUri!.ToString().Contains(RecapComicService.DefaultImageModel);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(isImageCall ? imageJson : artDirectorJson, Encoding.UTF8, "application/json")
            };
        });

        var comicService = CreateComicService(handler);
        var item = new WeeklyRecapItem
        {
            Id = "item-tax",
            Slug = "senate-tax-compromise",
            Category = "Politics",
            Headline = "Senate Reaches VAT Compromise on Tax Reform",
            RecapSummary = "Lawmakers negotiated a new revenue-sharing formula."
        };

        var result = await comicService.GenerateComicForItemAsync(item);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.UsedSymbolicFallback);
        Assert.Equal(RecapComicService.DefaultImageModel, result.ModelUsed);
        Assert.StartsWith("/api/v1/recap/comics/senate-tax-compromise-", result.ComicImageUrl);
        Assert.EndsWith(".webp", result.ComicImageUrl);
        Assert.Equal("Lawmakers weigh the stakes of Nigeria's new fiscal bill.", result.ComicCaption);

        // Verify saved WebP dimensions are exact 1200x675
        var fileName = result.ComicImageUrl!["/api/v1/recap/comics/".Length..];
        Assert.True(comicService.TryResolveComicFilePath(fileName, out var fullPath));
        using (var saved = await Image.LoadAsync(fullPath))
        {
            Assert.Equal(1200, saved.Width);
            Assert.Equal(675, saved.Height);
        }

        // Verify RecapController serves WebP with immutable cache header and rejects traversal
        var recapServiceMock = new Mock<IRecapService>();
        var cacheStoreMock = new Mock<IOutputCacheStore>();
        var controller = new RecapController(recapServiceMock.Object, cacheStoreMock.Object, comicService)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var fileAction = controller.GetComicImage(fileName);
        var physicalFile = Assert.IsType<PhysicalFileResult>(fileAction);
        Assert.Equal("image/webp", physicalFile.ContentType);
        Assert.Contains("immutable", controller.Response.Headers.CacheControl.ToString());

        Assert.IsType<NotFoundResult>(controller.GetComicImage("..\\secret.webp"));
        Assert.IsType<NotFoundResult>(controller.GetComicImage("not-a-webp.png"));
    }

    [Fact]
    public async Task GenerateComicForItem_SafetyBlockedTier1_FallsBackToSymbolicTier2_AndHonorsModelOverride()
    {
        var base64Png = CreateValidBase64Png();
        var customModel = "gemini-3-pro-image-preview";
        int imageCallCount = 0;

        var imageJson = $$"""
        {
          "candidates": [{
            "content": {
              "parts": [{
                "inlineData": { "mimeType": "image/png", "data": "{{base64Png}}" }
              }]
            }
          }]
        }
        """;

        var handler = new StubHttpHandler((req, _) =>
        {
            if (req.RequestUri!.ToString().Contains(customModel))
            {
                imageCallCount++;
                // Tier 1 returns safety block (no inlineData); Tier 2 succeeds
                if (imageCallCount == 1)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"candidates":[{"finishReason":"IMAGE_SAFETY"}]}""", Encoding.UTF8, "application/json")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(imageJson, Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"candidates":[{"content":{"parts":[{"text":"{\"caricaturePrompt\":\"Caricature scene\",\"symbolicPrompt\":\"Symbolic Naira vault on tightrope\",\"caption\":\"Balancing inflation and growth.\"}"}]}}]}""",
                    Encoding.UTF8, "application/json")
            };
        });

        var comicService = CreateComicService(handler);
        var item = new WeeklyRecapItem
        {
            Id = "item-cbn",
            Slug = "cbn-rate-pause",
            Category = "Business",
            Headline = "CBN Holds Rates Amid Inflation Watch"
        };

        var result = await comicService.GenerateComicForItemAsync(item, imageModelOverride: customModel);

        Assert.True(result.Success);
        Assert.True(result.UsedSymbolicFallback);
        Assert.Equal(customModel, result.ModelUsed);
        Assert.Equal(2, imageCallCount);
        Assert.Contains("Symbolic Naira vault", result.ComicPrompt);
    }

    [Fact]
    public async Task RecapService_GenerateStoryComicAsync_PersistsComicAndCleansUpPreviousFile()
    {
        var base64Png = CreateValidBase64Png();
        var imageJson = $$"""
        {
          "candidates": [{
            "content": {
              "parts": [{
                "inlineData": { "mimeType": "image/png", "data": "{{base64Png}}" }
              }]
            }
          }]
        }
        """;

        var handler = new StubHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(imageJson, Encoding.UTF8, "application/json")
        });

        var comicService = CreateComicService(handler);

        var options = new DbContextOptionsBuilder<NewsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var db = new NewsDbContext(options);

        var recap = new WeeklyRecap
        {
            Id = "recap-1",
            WeekKey = "2026-W51",
            Slug = "nigeria-news-recap-dec-14-20-2026",
            Title = "Nigeria Weekly News Recap",
            Status = RecapStatus.PendingReview
        };
        var item = new WeeklyRecapItem
        {
            Id = "item-1",
            WeeklyRecapId = recap.Id,
            Slug = "lagos-rail-expansion",
            Category = "Business",
            Rank = 1,
            Headline = "Lagos Blue Line Expansion Reaches New Milestone",
            RecapSummary = "Commuters see shorter transit times."
        };
        recap.Items.Add(item);
        db.WeeklyRecaps.Add(recap);
        await db.SaveChangesAsync();

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Recap:GeminiEnabled"] = "false" })
            .Build();
        var httpFactory = new Mock<IHttpClientFactory>();
        httpFactory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(new HttpClient());

        var recapService = new RecapService(
            db,
            new SlugService(),
            config,
            httpFactory.Object,
            NullLogger<RecapService>.Instance,
            comicService: comicService);

        var first = await recapService.GenerateStoryComicAsync(recap.Id, item.Id, new GenerateComicRequest(CustomPrompt: "Blue train crossing Lagos lagoon cartoon"));
        Assert.NotNull(first);
        Assert.Equal(RecapComicStatus.Ready, first!.ComicStatus);
        var firstFile = first.ComicImageUrl!["/api/v1/recap/comics/".Length..];
        Assert.True(comicService.TryResolveComicFilePath(firstFile, out var firstPath));

        // Regenerate with new prompt — previous file should be cleaned up
        var second = await recapService.GenerateStoryComicAsync(recap.Id, item.Id, new GenerateComicRequest(CustomPrompt: "Updated Lagos transit cartoon"));
        Assert.NotNull(second);
        Assert.NotEqual(first.ComicImageUrl, second!.ComicImageUrl);
        Assert.False(File.Exists(firstPath));
    }
}
