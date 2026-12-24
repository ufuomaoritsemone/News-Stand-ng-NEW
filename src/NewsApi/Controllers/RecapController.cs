using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using NewsApi.Models;
using NewsApi.Services;

namespace NewsApi.Controllers;

[ApiController]
[Route("api/v1/recap")]
public class RecapController(
    IRecapService recapService,
    IOutputCacheStore cacheStore,
    IRecapComicService? comicService = null) : ControllerBase
{
    [HttpGet("latest")]
    [OutputCache(PolicyName = "PublicRecap")]
    public async Task<ActionResult<WeeklyRecapResponseDto>> GetLatest(
        [FromQuery] string? category = null,
        [FromQuery] string? cadence = null,
        CancellationToken ct = default)
    {
        var recap = await recapService.GetLatestRecapAsync(category, cadence, ct);
        if (recap is null) return NotFound(new { message = "No published news recap available yet." });

        ApplyEtag(recap);
        return Ok(recap);
    }

    [HttpGet("editions")]
    [OutputCache(PolicyName = "PublicRecap")]
    public async Task<ActionResult<RecapEditionsPageDto>> GetEditions(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 12,
        [FromQuery] string? cadence = null,
        CancellationToken ct = default)
    {
        var result = await recapService.GetRecapEditionsAsync(page, pageSize, includeUnpublished: false, cadence, ct);
        return Ok(result);
    }

    [HttpGet("sitemap")]
    [OutputCache(PolicyName = "PublicRecap")]
    public async Task<ActionResult<List<RecapSitemapEntryDto>>> GetSitemapEntries(CancellationToken ct = default)
    {
        var entries = await recapService.GetSitemapEntriesAsync(ct);
        return Ok(entries);
    }

    [HttpGet("backlinks")]
    [OutputCache(PolicyName = "PublicRecap")]
    public async Task<ActionResult<List<RecapBacklinkDto>>> GetBacklinks(
        [FromQuery] string? storyClusterSlug = null,
        [FromQuery] string? topicSlug = null,
        [FromQuery] string? articleSlug = null,
        CancellationToken ct = default)
    {
        var links = await recapService.GetBacklinksAsync(storyClusterSlug, topicSlug, articleSlug, ct);
        return Ok(links);
    }

    [HttpGet("comics/{fileName}")]
    [ResponseCache(Duration = 31536000, Location = ResponseCacheLocation.Any)]
    public IActionResult GetComicImage(string fileName)
    {
        if (comicService is null || !comicService.TryResolveComicFilePath(fileName, out var fullPath))
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        return PhysicalFile(fullPath, "image/webp");
    }

    [HttpGet("{slug}/stories/{storySlug}")]
    [OutputCache(PolicyName = "PublicRecap")]
    public async Task<ActionResult<RecapStoryDetailResponseDto>> GetStoryBySlug(
        string slug,
        string storySlug,
        CancellationToken ct = default)
    {
        var detail = await recapService.GetRecapStoryBySlugAsync(slug, storySlug, ct);
        if (detail is null) return NotFound(new { message = $"Recap story '{storySlug}' was not found in edition '{slug}'." });

        Response.Headers.ETag = $"\"recap-story-{detail.Story.Id}-{detail.EditionUpdatedAtUtc.Ticks}\"";
        return Ok(detail);
    }

    [HttpGet("{slug}")]
    [OutputCache(PolicyName = "PublicRecap")]
    public async Task<ActionResult<WeeklyRecapResponseDto>> GetBySlug(
        string slug,
        [FromQuery] string? category = null,
        CancellationToken ct = default)
    {
        var recap = await recapService.GetRecapBySlugAsync(slug, category, ct);
        if (recap is null) return NotFound(new { message = $"Weekly recap '{slug}' was not found." });

        ApplyEtag(recap);
        return Ok(recap);
    }

    // ── Admin & Internal Endpoints (Protected by ApiKeyMiddleware) ───────────

    [HttpGet("admin/list")]
    public async Task<ActionResult<RecapEditionsPageDto>> GetAdminEditions(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? cadence = null,
        CancellationToken ct = default)
    {
        var result = await recapService.GetRecapEditionsAsync(page, pageSize, includeUnpublished: true, cadence, ct);
        return Ok(result);
    }

    [HttpGet("admin/{id}")]
    public async Task<ActionResult<WeeklyRecapResponseDto>> GetAdminById(
        string id,
        CancellationToken ct = default)
    {
        var recap = await recapService.GetRecapByIdAdminAsync(id, ct);
        return recap is null ? NotFound() : Ok(recap);
    }

    [HttpPost("generate")]
    public async Task<ActionResult<WeeklyRecapResponseDto>> Generate(
        [FromBody] GenerateRecapRequest? request = null,
        CancellationToken ct = default)
    {
        try
        {
            var recap = await recapService.GenerateRecapAsync(request, ct);
            if (recap.Status == RecapStatus.Published)
            {
                await cacheStore.EvictByTagAsync("recap", ct);
            }
            return Ok(recap);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPut("admin/{id}")]
    public async Task<ActionResult<WeeklyRecapResponseDto>> UpdateDraft(
        string id,
        [FromBody] UpdateRecapDraftRequest request,
        CancellationToken ct = default)
    {
        var updated = await recapService.UpdateRecapDraftAsync(id, request, ct);
        if (updated is null) return NotFound();

        await cacheStore.EvictByTagAsync("recap", ct);
        return Ok(updated);
    }

    [HttpPost("admin/{id}/items/{itemId}/rewrite")]
    public async Task<ActionResult<RecapItemResponseDto>> RewriteStoryWithGemini(
        string id,
        string itemId,
        CancellationToken ct = default)
    {
        var updated = await recapService.RewriteStoryWithGeminiAsync(id, itemId, ct);
        if (updated is null) return NotFound();

        await cacheStore.EvictByTagAsync("recap", ct);
        return Ok(updated);
    }

    [HttpPost("admin/{id}/items/{itemId}/comic")]
    public async Task<ActionResult<RecapItemResponseDto>> GenerateStoryComic(
        string id,
        string itemId,
        [FromBody] GenerateComicRequest? request = null,
        CancellationToken ct = default)
    {
        var updated = await recapService.GenerateStoryComicAsync(id, itemId, request, ct);
        if (updated is null) return NotFound();

        await cacheStore.EvictByTagAsync("recap", ct);
        return Ok(updated);
    }

    [HttpPost("admin/{id}/comics/generate-all")]
    public async Task<ActionResult<GenerateAllComicsResponseDto>> GenerateAllEditionComics(
        string id,
        [FromQuery] bool forceRegenerate = false,
        [FromQuery] string? imageModel = null,
        CancellationToken ct = default)
    {
        var result = await recapService.GenerateAllEditionComicsAsync(id, forceRegenerate, imageModel, ct);
        if (result is null) return NotFound();

        await cacheStore.EvictByTagAsync("recap", ct);
        return Ok(result);
    }

    [HttpPost("admin/{id}/publish")]
    public async Task<ActionResult<WeeklyRecapResponseDto>> Publish(
        string id,
        [FromBody] PublishRecapRequest? request = null,
        CancellationToken ct = default)
    {
        var published = await recapService.PublishRecapAsync(id, request, isAutoPublish: false, ct);
        if (published is null) return NotFound();

        await cacheStore.EvictByTagAsync("recap", ct);
        return Ok(published);
    }

    [HttpPatch("{id}/media")]
    public async Task<ActionResult<WeeklyRecapResponseDto>> UpdateMedia(
        string id,
        [FromBody] UpdateRecapMediaRequest request,
        CancellationToken ct = default)
    {
        var updated = await recapService.UpdateRecapMediaAsync(id, request, ct);
        if (updated is null) return NotFound();

        await cacheStore.EvictByTagAsync("recap", ct);
        return Ok(updated);
    }

    private void ApplyEtag(WeeklyRecapResponseDto recap)
    {
        var etag = $"\"recap-{recap.Id}-{recap.UpdatedAtUtc.Ticks}\"";
        Response.Headers.ETag = etag;
    }
}
