using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NewsApi.Data;
using NewsApi.Models;

namespace NewsApi.Services;

public partial class RecapService(
    NewsDbContext db,
    ISlugService slugService,
    IConfiguration config,
    IHttpClientFactory httpClientFactory,
    ILogger<RecapService> logger,
    IIndexNowService? indexNow = null,
    ISystemSettingsService? systemSettings = null,
    IAiAuditLogger? auditLogger = null,
    IRecapComicService? comicService = null) : IRecapService
{
    public const string DefaultEditorialDeskAuthor = "News Stand NG Editorial Desk";
    private const int DefaultReviewWindowHours = 4;
    private const int DefaultDailyReviewWindowHours = 1;
    private const int MaxStoriesPerCategory = 5;
    private const int MaxPersonalities = 8;
    private const int MaxStoriesPerCategoryDaily = 2;
    private const int MaxTotalStoriesDaily = 8;
    private const int MaxPersonalitiesDaily = 3;
    private const double LookbackCosineThreshold = 0.78;
    private const int MaxConcurrentGeminiStoryCalls = 3;
    private const int MaxBodyCharsPerSource = 2000;
    private const int MaxTotalSourceContextChars = 6000;

    private static readonly string[] CoreCategories =
    [
        "Politics",
        "Business",
        "Entertainment",
        "International"
    ];

    private static readonly TimeZoneInfo WatTimeZone = ResolveWatTimeZone();

    private static TimeZoneInfo ResolveWatTimeZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("W. Central Africa Standard Time"); }
        catch
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById("Africa/Lagos"); }
            catch { return TimeZoneInfo.CreateCustomTimeZone("WAT", TimeSpan.FromHours(1), "West Africa Time", "West Africa Time"); }
        }
    }

    public static string ComputeWeekKey(DateTime referenceUtc)
    {
        var wat = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(referenceUtc, DateTimeKind.Utc), WatTimeZone);
        var isoYear = ISOWeek.GetYear(wat);
        var isoWeek = ISOWeek.GetWeekOfYear(wat);
        return $"{isoYear}-W{isoWeek:D2}";
    }

    public static string ComputeDailyKey(DateTime referenceUtc)
    {
        var wat = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(referenceUtc, DateTimeKind.Utc), WatTimeZone);
        return wat.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static string ComputePeriodKey(DateTime referenceUtc, string cadence) =>
        RecapCadence.Normalize(cadence) == RecapCadence.Daily
            ? ComputeDailyKey(referenceUtc)
            : ComputeWeekKey(referenceUtc);

    public static bool IsSundayWat(DateTime referenceUtc)
    {
        var wat = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(referenceUtc, DateTimeKind.Utc), WatTimeZone);
        return wat.DayOfWeek == DayOfWeek.Sunday;
    }

    public string BuildRecapSlug(DateTime weekStartUtc, DateTime weekEndUtc)
    {
        var startWat = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(weekStartUtc, DateTimeKind.Utc), WatTimeZone);
        var endWat = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(weekEndUtc, DateTimeKind.Utc), WatTimeZone);

        var startMonth = startWat.ToString("MMM", CultureInfo.InvariantCulture).ToLowerInvariant();
        var endMonth = endWat.ToString("MMM", CultureInfo.InvariantCulture).ToLowerInvariant();

        string raw = startWat.Month == endWat.Month && startWat.Year == endWat.Year
            ? $"nigeria-news-recap-{startMonth}-{startWat.Day}-{endWat.Day}-{endWat.Year}"
            : $"nigeria-news-recap-{startMonth}-{startWat.Day}-{endMonth}-{endWat.Day}-{endWat.Year}";

        return slugService.GenerateSlug(raw, 120);
    }

    public string BuildDailyRecapSlug(DateTime periodEndUtc)
    {
        var endWat = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(periodEndUtc, DateTimeKind.Utc), WatTimeZone);
        var month = endWat.ToString("MMM", CultureInfo.InvariantCulture).ToLowerInvariant();
        var raw = $"nigeria-daily-news-recap-{month}-{endWat.Day}-{endWat.Year}";
        return slugService.GenerateSlug(raw, 120);
    }

    public static string BuildDateRangeLabel(DateTime weekStartUtc, DateTime weekEndUtc)
    {
        var startWat = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(weekStartUtc, DateTimeKind.Utc), WatTimeZone);
        var endWat = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(weekEndUtc, DateTimeKind.Utc), WatTimeZone);

        return startWat.Month == endWat.Month && startWat.Year == endWat.Year
            ? $"{startWat.ToString("MMM", CultureInfo.InvariantCulture)} {startWat.Day}–{endWat.Day}, {endWat.Year}"
            : $"{startWat.ToString("MMM d", CultureInfo.InvariantCulture)} – {endWat.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}";
    }

    public static string BuildDailyDateLabel(DateTime periodEndUtc)
    {
        var endWat = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(periodEndUtc, DateTimeKind.Utc), WatTimeZone);
        return endWat.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
    }

    public async Task<WeeklyRecapResponseDto?> GetLatestRecapAsync(
        string? category = null,
        string? cadence = null,
        CancellationToken ct = default)
    {
        var normalizedCadence = RecapCadence.NormalizeFilter(cadence);
        var query = db.WeeklyRecaps
            .AsNoTracking()
            .Include(r => r.Items)
            .Include(r => r.Personalities)
            .Where(r => r.Status == RecapStatus.Published);

        if (normalizedCadence is not null)
        {
            query = query.Where(r => r.Cadence == normalizedCadence);
        }

        var recap = await query
            .OrderByDescending(r => r.PublishedAtUtc ?? r.WeekEndUtc)
            .FirstOrDefaultAsync(ct);

        return recap is null ? null : MapToDto(recap, category);
    }

    public async Task<WeeklyRecapResponseDto?> GetRecapBySlugAsync(string slug, string? category = null, CancellationToken ct = default)
    {
        var normalized = slug.Trim().ToLowerInvariant();
        var recap = await db.WeeklyRecaps
            .AsNoTracking()
            .Include(r => r.Items)
            .Include(r => r.Personalities)
            .Where(r => r.Status == RecapStatus.Published && (r.Slug == normalized || r.WeekKey.ToLower() == normalized))
            .FirstOrDefaultAsync(ct);

        return recap is null ? null : MapToDto(recap, category);
    }

    public async Task<RecapStoryDetailResponseDto?> GetRecapStoryBySlugAsync(
        string editionSlug,
        string storySlug,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(editionSlug) || string.IsNullOrWhiteSpace(storySlug)) return null;

        var normEdition = editionSlug.Trim().ToLowerInvariant();
        var normStory = storySlug.Trim().ToLowerInvariant();

        var recap = await db.WeeklyRecaps
            .AsNoTracking()
            .Include(r => r.Items)
            .Where(r => r.Status == RecapStatus.Published && (r.Slug == normEdition || r.WeekKey.ToLower() == normEdition))
            .FirstOrDefaultAsync(ct);

        if (recap is null) return null;

        var orderedItems = OrderRecapItems(recap.Items);
        var idx = orderedItems.FindIndex(i =>
            (!string.IsNullOrWhiteSpace(i.Slug) && i.Slug.Equals(normStory, StringComparison.OrdinalIgnoreCase)) ||
            i.Id.Equals(normStory, StringComparison.OrdinalIgnoreCase));

        if (idx < 0) return null;

        var item = orderedItems[idx];
        var prev = idx > 0 ? orderedItems[idx - 1] : null;
        var next = idx < orderedItems.Count - 1 ? orderedItems[idx + 1] : null;

        var relatedTopics = await ResolveRelatedIndexableTopicsAsync(item, ct);

        return new RecapStoryDetailResponseDto(
            EditionId: recap.Id,
            EditionWeekKey: recap.WeekKey,
            EditionSlug: recap.Slug,
            EditionTitle: recap.Title,
            WeekStartUtc: recap.WeekStartUtc,
            WeekEndUtc: recap.WeekEndUtc,
            AuthorName: recap.AuthorName,
            AuthorRole: recap.AuthorRole,
            IsAutoPublished: recap.IsAutoPublished,
            EditionPublishedAtUtc: recap.PublishedAtUtc,
            EditionUpdatedAtUtc: recap.UpdatedAtUtc,
            Story: MapItemToDto(item),
            PreviousStory: prev is null ? null : new RecapStoryNavLinkDto(ResolveItemSlug(prev), prev.Headline, prev.Category),
            NextStory: next is null ? null : new RecapStoryNavLinkDto(ResolveItemSlug(next), next.Headline, next.Category),
            RelatedTopics: relatedTopics,
            Cadence: NormalizeStoredCadence(recap.Cadence));
    }

    private async Task<List<RecapTopicLinkDto>> ResolveRelatedIndexableTopicsAsync(
        WeeklyRecapItem item,
        CancellationToken ct)
    {
        var keywords = item.Keywords
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim().ToLowerInvariant())
            .Distinct()
            .Take(8)
            .ToList();

        var articleIds = new List<string>();
        if (!string.IsNullOrWhiteSpace(item.LeadArticleId))
        {
            articleIds.Add(item.LeadArticleId);
        }

        if (!string.IsNullOrWhiteSpace(item.StoryClusterId))
        {
            var clusterArtIds = await db.StoryClusterArticles
                .AsNoTracking()
                .Where(ca => ca.ClusterId == item.StoryClusterId)
                .Select(ca => ca.ArticleId)
                .Take(10)
                .ToListAsync(ct);
            articleIds.AddRange(clusterArtIds);
        }

        var distinctArticleIds = articleIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var topicMatches = new List<RecapTopicLinkDto>();

        if (distinctArticleIds.Count > 0)
        {
            var fromArticles = await db.ArticleTopics
                .AsNoTracking()
                .Where(at => distinctArticleIds.Contains(at.ArticleId)
                             && at.Topic != null
                             && !string.IsNullOrEmpty(at.Topic.Slug)
                             && at.Topic.ArticleTopics.Count >= Controllers.SeoController.MinTopicArticlesForIndexing)
                .Select(at => new { at.Topic!.Slug, at.Topic.Name })
                .Distinct()
                .Take(6)
                .ToListAsync(ct);

            topicMatches.AddRange(fromArticles.Select(t => new RecapTopicLinkDto(t.Slug, t.Name)));
        }

        if (topicMatches.Count < 4 && keywords.Count > 0)
        {
            var fromKeywords = await db.Topics
                .AsNoTracking()
                .Where(t => !string.IsNullOrEmpty(t.Slug)
                            && t.ArticleTopics.Count >= Controllers.SeoController.MinTopicArticlesForIndexing
                            && keywords.Contains(t.Name.ToLower()))
                .Select(t => new { t.Slug, t.Name })
                .Take(6)
                .ToListAsync(ct);

            foreach (var t in fromKeywords)
            {
                if (!topicMatches.Any(x => x.Slug.Equals(t.Slug, StringComparison.OrdinalIgnoreCase)))
                {
                    topicMatches.Add(new RecapTopicLinkDto(t.Slug, t.Name));
                }
            }
        }

        return topicMatches.Take(6).ToList();
    }

    public async Task<WeeklyRecapResponseDto?> GetRecapByIdAdminAsync(string id, CancellationToken ct = default)
    {
        var recap = await db.WeeklyRecaps
            .AsNoTracking()
            .Include(r => r.Items)
            .Include(r => r.Personalities)
            .FirstOrDefaultAsync(r => r.Id == id, ct);

        return recap is null ? null : MapToDto(recap, null);
    }

    public async Task<RecapEditionsPageDto> GetRecapEditionsAsync(
        int page = 1,
        int pageSize = 12,
        bool includeUnpublished = false,
        string? cadence = null,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);

        var normalizedCadence = RecapCadence.NormalizeFilter(cadence);
        var query = db.WeeklyRecaps.AsNoTracking().AsQueryable();
        if (!includeUnpublished)
        {
            query = query.Where(r => r.Status == RecapStatus.Published);
        }

        if (normalizedCadence is not null)
        {
            query = query.Where(r => r.Cadence == normalizedCadence);
        }

        var totalCount = await query.CountAsync(ct);
        var editions = await query
            .OrderByDescending(r => r.WeekEndUtc)
            .ThenByDescending(r => r.GeneratedAtUtc)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(r => new RecapEditionSummaryDto(
                r.Id,
                r.WeekKey,
                r.Slug,
                r.Title,
                r.MetaDescription,
                r.WeekStartUtc,
                r.WeekEndUtc,
                r.AuthorName,
                r.Status,
                r.MediaStatus,
                r.IsAutoPublished,
                r.AutoPublishAtUtc,
                r.PublishedAtUtc,
                r.UpdatedAtUtc,
                r.Items.Count,
                r.Personalities.Count,
                r.ThumbnailUrl
                    ?? r.Items.OrderBy(i => i.Rank).Select(i => i.ComicImageUrl).FirstOrDefault(u => u != null)
                    ?? r.Items.OrderBy(i => i.Rank).Select(i => i.ImageUrl).FirstOrDefault(u => u != null),
                string.IsNullOrWhiteSpace(r.Cadence) ? RecapCadence.Weekly : r.Cadence))
            .ToListAsync(ct);

        var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
        return new RecapEditionsPageDto(editions, page, pageSize, totalCount, totalPages);
    }

    public async Task<List<RecapSitemapEntryDto>> GetSitemapEntriesAsync(CancellationToken ct = default)
    {
        var recaps = await db.WeeklyRecaps
            .AsNoTracking()
            .Include(r => r.Items)
            .Where(r => r.Status == RecapStatus.Published)
            .OrderByDescending(r => r.PublishedAtUtc ?? r.WeekEndUtc)
            .ToListAsync(ct);

        return recaps.Select(r =>
        {
            var orderedItems = OrderRecapItems(r.Items);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stories = new List<RecapSitemapStoryDto>();

            foreach (var item in orderedItems)
            {
                var storySlug = ResolveItemSlug(item);
                if (string.IsNullOrWhiteSpace(storySlug) || !seen.Add(storySlug)) continue;

                stories.Add(new RecapSitemapStoryDto(
                    Slug: storySlug,
                    Headline: item.Headline,
                    Category: item.Category,
                    PublishedAtUtc: r.PublishedAtUtc ?? item.PublishedAtUtc,
                    ImageUrl: item.ComicImageUrl ?? item.ImageUrl,
                    Caption: item.ComicCaption ?? item.Headline));
            }

            var thumb = r.ThumbnailUrl
                ?? orderedItems.Select(i => i.ComicImageUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u))
                ?? orderedItems.Select(i => i.ImageUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u));

            return new RecapSitemapEntryDto(
                r.Slug,
                r.Title,
                r.PublishedAtUtc ?? r.GeneratedAtUtc,
                r.UpdatedAtUtc,
                stories.Select(s => s.Slug).ToList(),
                thumb,
                stories,
                NormalizeStoredCadence(r.Cadence));
        }).ToList();
    }

    public async Task<List<RecapBacklinkDto>> GetBacklinksAsync(
        string? storyClusterSlug = null,
        string? topicSlug = null,
        string? articleSlug = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(storyClusterSlug)
            && string.IsNullOrWhiteSpace(topicSlug)
            && string.IsNullOrWhiteSpace(articleSlug))
        {
            return [];
        }

        var publishedRecaps = db.WeeklyRecaps
            .AsNoTracking()
            .Include(r => r.Items)
            .Include(r => r.Personalities)
            .Where(r => r.Status == RecapStatus.Published);

        if (!string.IsNullOrWhiteSpace(articleSlug))
        {
            var aSlug = articleSlug.Trim().ToLowerInvariant();
            var article = await db.Articles
                .AsNoTracking()
                .Where(a => a.Slug != null && a.Slug.ToLower() == aSlug)
                .Select(a => new { a.Id, a.Slug })
                .FirstOrDefaultAsync(ct);

            var clusterIds = article is not null
                ? await db.StoryClusterArticles
                    .AsNoTracking()
                    .Where(ca => ca.ArticleId == article.Id)
                    .Select(ca => ca.ClusterId)
                    .ToListAsync(ct)
                : [];

            var recaps = await publishedRecaps
                .Where(r => r.Items.Any(i =>
                    (i.LeadArticleSlug != null && i.LeadArticleSlug.ToLower() == aSlug)
                    || (article != null && i.LeadArticleId == article.Id)
                    || (clusterIds.Count > 0 && i.StoryClusterId != null && clusterIds.Contains(i.StoryClusterId))))
                .OrderByDescending(r => r.WeekEndUtc)
                .Take(3)
                .ToListAsync(ct);

            return recaps.Select(r =>
            {
                var match = OrderRecapItems(r.Items).FirstOrDefault(i =>
                    (i.LeadArticleSlug != null && i.LeadArticleSlug.Equals(aSlug, StringComparison.OrdinalIgnoreCase))
                    || (article != null && string.Equals(i.LeadArticleId, article.Id, StringComparison.OrdinalIgnoreCase))
                    || (clusterIds.Count > 0 && i.StoryClusterId != null && clusterIds.Contains(i.StoryClusterId)));

                return new RecapBacklinkDto(
                    r.Slug,
                    r.Title,
                    r.WeekKey,
                    r.WeekStartUtc,
                    r.WeekEndUtc,
                    match is not null ? ResolveItemSlug(match) : null,
                    match?.Headline,
                    match?.RecapSummary,
                    match?.Category,
                    match?.ComicImageUrl ?? match?.ImageUrl,
                    NormalizeStoredCadence(r.Cadence));
            }).ToList();
        }

        if (!string.IsNullOrWhiteSpace(storyClusterSlug))
        {
            var s = storyClusterSlug.Trim().ToLowerInvariant();
            var recaps = await publishedRecaps
                .Where(r => r.Items.Any(i => i.StoryClusterSlug != null && i.StoryClusterSlug.ToLower() == s))
                .OrderByDescending(r => r.WeekEndUtc)
                .Take(4)
                .ToListAsync(ct);

            return recaps.Select(r =>
            {
                var match = OrderRecapItems(r.Items).FirstOrDefault(i =>
                    i.StoryClusterSlug != null && i.StoryClusterSlug.Equals(s, StringComparison.OrdinalIgnoreCase));

                return new RecapBacklinkDto(
                    r.Slug,
                    r.Title,
                    r.WeekKey,
                    r.WeekStartUtc,
                    r.WeekEndUtc,
                    match is not null ? ResolveItemSlug(match) : null,
                    match?.Headline,
                    match?.RecapSummary,
                    match?.Category,
                    match?.ComicImageUrl ?? match?.ImageUrl,
                    NormalizeStoredCadence(r.Cadence));
            }).ToList();
        }

        var t = topicSlug!.Trim().ToLowerInvariant();
        var topicInfo = await db.Topics
            .AsNoTracking()
            .Where(tp => tp.Slug != null && tp.Slug.ToLower() == t)
            .Select(tp => new { tp.Id, tp.Name })
            .FirstOrDefaultAsync(ct);

        var topicNameLower = topicInfo?.Name?.Trim().ToLowerInvariant();
        var recentRecaps = await publishedRecaps
            .OrderByDescending(r => r.WeekEndUtc)
            .Take(12)
            .ToListAsync(ct);

        var topicBacklinks = new List<RecapBacklinkDto>();
        foreach (var r in recentRecaps)
        {
            var hasPersonality = r.Personalities.Any(p =>
                p.TopicSlug != null && p.TopicSlug.Equals(t, StringComparison.OrdinalIgnoreCase));

            var matchingItem = !string.IsNullOrWhiteSpace(topicNameLower)
                ? OrderRecapItems(r.Items).FirstOrDefault(i =>
                    i.Keywords.Any(k => k.Equals(topicNameLower, StringComparison.OrdinalIgnoreCase))
                    || i.Headline.Contains(topicNameLower, StringComparison.OrdinalIgnoreCase))
                : null;

            if (!hasPersonality && matchingItem is null) continue;

            topicBacklinks.Add(new RecapBacklinkDto(
                r.Slug,
                r.Title,
                r.WeekKey,
                r.WeekStartUtc,
                r.WeekEndUtc,
                matchingItem is not null ? ResolveItemSlug(matchingItem) : null,
                matchingItem?.Headline,
                matchingItem?.RecapSummary,
                matchingItem?.Category,
                matchingItem?.ComicImageUrl ?? matchingItem?.ImageUrl,
                NormalizeStoredCadence(r.Cadence)));

            if (topicBacklinks.Count >= 4) break;
        }

        return topicBacklinks;
    }

    public async Task<bool> HasRecapForPeriodAsync(string periodKey, CancellationToken ct = default)
        => await db.WeeklyRecaps.AsNoTracking().AnyAsync(r => r.WeekKey == periodKey, ct);

    public Task<bool> HasRecapForWeekAsync(string weekKey, CancellationToken ct = default)
        => HasRecapForPeriodAsync(weekKey, ct);

    public async Task<bool> HasAnyRecapAsync(CancellationToken ct = default)
        => await db.WeeklyRecaps.AsNoTracking().AnyAsync(ct);

    public Task<WeeklyRecapResponseDto> GenerateWeeklyRecapAsync(
        GenerateRecapRequest? request = null,
        CancellationToken ct = default)
    {
        var weeklyRequest = request is null
            ? new GenerateRecapRequest(Cadence: RecapCadence.Weekly)
            : request with { Cadence = RecapCadence.Weekly };
        return GenerateRecapAsync(weeklyRequest, ct);
    }

    public async Task<WeeklyRecapResponseDto> GenerateRecapAsync(
        GenerateRecapRequest? request = null,
        CancellationToken ct = default)
    {
        var nowUtc = DateTime.UtcNow;
        var cadence = RecapCadence.Normalize(request?.Cadence);
        var isDaily = cadence == RecapCadence.Daily;

        var periodEndUtc = request?.WeekEndUtc.HasValue == true
            ? DateTime.SpecifyKind(request.WeekEndUtc.Value, DateTimeKind.Utc)
            : nowUtc;

        if (isDaily && IsSundayWat(periodEndUtc) && request?.AllowSundayDailyOverride != true)
        {
            throw new InvalidOperationException(
                "Daily Recaps run Monday through Saturday only. Sundays are reserved for the Weekly News Recap.");
        }

        var periodStartUtc = isDaily ? periodEndUtc.AddHours(-24) : periodEndUtc.AddDays(-7);
        var lookbackStartUtc = isDaily ? periodEndUtc.AddDays(-7) : periodEndUtc.AddDays(-14);

        var periodKey = ComputePeriodKey(periodEndUtc, cadence);
        var existing = await db.WeeklyRecaps
            .Include(r => r.Items)
            .Include(r => r.Personalities)
            .FirstOrDefaultAsync(r => r.WeekKey == periodKey, ct);

        if (existing is not null && request?.ForceRegenerate != true)
        {
            return MapToDto(existing, null);
        }

        // ── Anti-Repetition Context for Daily Recaps (last 2 daily editions) ──
        var recentDailyClusterIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var recentDailyArticleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        DateTime? lastDailyEndUtc = null;

        if (isDaily)
        {
            var priorDailies = await db.WeeklyRecaps
                .AsNoTracking()
                .Include(r => r.Items)
                .Where(r => r.Cadence == RecapCadence.Daily && r.WeekKey != periodKey && r.WeekEndUtc <= periodEndUtc)
                .OrderByDescending(r => r.WeekEndUtc)
                .Take(2)
                .ToListAsync(ct);

            lastDailyEndUtc = priorDailies.FirstOrDefault()?.WeekEndUtc;
            foreach (var prior in priorDailies)
            {
                foreach (var priorItem in prior.Items)
                {
                    if (!string.IsNullOrWhiteSpace(priorItem.StoryClusterId))
                        recentDailyClusterIds.Add(priorItem.StoryClusterId);
                    if (!string.IsNullOrWhiteSpace(priorItem.LeadArticleId))
                        recentDailyArticleIds.Add(priorItem.LeadArticleId);
                }
            }
        }

        // ── Stage 1: Retrieval & Multi-Day/Multi-Week Thread Matching ─────────
        var periodStartOffset = new DateTimeOffset(periodStartUtc, TimeSpan.Zero);
        var engagementByArticle = await db.UserEvents
            .AsNoTracking()
            .Where(e => e.OccurredAt >= periodStartOffset && e.ArticleId != null)
            .GroupBy(e => e.ArticleId!)
            .Select(g => new { ArticleId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ArticleId, x => x.Count, ct);

        var recentArticles = await db.Articles
            .AsNoTracking()
            .Include(a => a.Enrichment)
            .Include(a => a.ArticleTopics).ThenInclude(at => at.Topic)
            .Include(a => a.Embedding)
            .Where(a => a.PublishedAt >= lookbackStartUtc && a.PublishedAt <= periodEndUtc && !a.IsSponsored)
            .OrderByDescending(a => a.PublishedAt)
            .Take(800)
            .ToListAsync(ct);

        var currentPeriodArticles = recentArticles.Where(a => a.PublishedAt >= periodStartUtc).ToList();
        var priorLookbackArticles = recentArticles.Where(a => a.PublishedAt < periodStartUtc).ToList();

        var recentClusters = await db.StoryClusters
            .AsNoTracking()
            .Include(c => c.ClusterArticles)
            .Where(c => c.UpdatedAt >= periodStartUtc && c.CreatedAt <= periodEndUtc)
            .OrderByDescending(c => c.SourceCount)
            .ThenByDescending(c => c.ArticleCount)
            .Take(200)
            .ToListAsync(ct);

        var articlesById = recentArticles.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);

        var candidates = BuildStoryCandidates(
            recentClusters,
            currentPeriodArticles,
            priorLookbackArticles,
            articlesById,
            engagementByArticle,
            periodStartUtc,
            periodEndUtc,
            isDaily,
            recentDailyClusterIds,
            recentDailyArticleIds,
            lastDailyEndUtc);

        var selectedByCategory = isDaily
            ? SelectDailyStoriesByCategory(candidates)
            : SelectStoriesByCategory(candidates);

        // ── Stage 2: Prominent Personalities Extraction ───────────────────────
        var personalityCandidates = ExtractProminentPersonalities(
            currentPeriodArticles,
            recentClusters,
            engagementByArticle,
            maxPersonalities: isDaily ? MaxPersonalitiesDaily : MaxPersonalities);

        // ── Stage 3: Per-Story Gemini Storytelling + Edition Synthesis ────────
        var periodLabel = isDaily
            ? BuildDailyDateLabel(periodEndUtc)
            : BuildDateRangeLabel(periodStartUtc, periodEndUtc);
        var geminiEnabled = await IsRecapGeminiEnabledAsync(ct);
        var apiKey = geminiEnabled ? await ResolveGeminiApiKeyAsync(ct) : null;
        var model = await ResolveGeminiModelAsync(ct);

        var storyNarratives = await SynthesizeAllStoriesWithGeminiAsync(
            periodLabel,
            selectedByCategory,
            apiKey,
            model,
            isDaily,
            ct);

        var editionSynthesis = await SynthesizeEditionIntroAndPersonalitiesAsync(
            periodLabel,
            selectedByCategory,
            storyNarratives,
            personalityCandidates,
            apiKey,
            model,
            isDaily,
            ct);

        // ── Persist News Recap Edition ────────────────────────────────────────
        var reviewWindowHours = isDaily
            ? await GetDailyReviewWindowHoursAsync(ct)
            : await GetReviewWindowHoursAsync(ct);
        var publishNow = request?.PublishImmediately == true || reviewWindowHours == 0;
        var autoPublishAtUtc = publishNow ? (DateTime?)null : nowUtc.AddHours(reviewWindowHours);
        var baseSlug = isDaily
            ? BuildDailyRecapSlug(periodEndUtc)
            : BuildRecapSlug(periodStartUtc, periodEndUtc);
        var slug = existing?.Slug ?? await EnsureUniqueSlugAsync(baseSlug, ct);

        WeeklyRecap recap;
        if (existing is not null)
        {
            db.WeeklyRecapItems.RemoveRange(existing.Items);
            db.WeeklyRecapPersonalities.RemoveRange(existing.Personalities);
            recap = existing;
            recap.Cadence = cadence;
        }
        else
        {
            recap = new WeeklyRecap
            {
                Id = Guid.NewGuid().ToString("N"),
                Cadence = cadence,
                WeekKey = periodKey,
                Slug = slug
            };
            db.WeeklyRecaps.Add(recap);
        }

        recap.Title = TrimToLength(editionSynthesis.Title, 200);
        recap.MetaDescription = TrimToLength(editionSynthesis.MetaDescription, 320);
        recap.WeekStartUtc = periodStartUtc;
        recap.WeekEndUtc = periodEndUtc;
        recap.EditorialIntro = editionSynthesis.EditorialIntro;
        recap.AuthorName = string.IsNullOrWhiteSpace(recap.AuthorName) ? DefaultEditorialDeskAuthor : recap.AuthorName;
        recap.AuthorRole ??= "Editorial Team";
        recap.GeneratedAtUtc = nowUtc;
        recap.UpdatedAtUtc = nowUtc;
        recap.AutoPublishAtUtc = autoPublishAtUtc;
        recap.Status = publishNow ? RecapStatus.Published : RecapStatus.PendingReview;
        if (publishNow)
        {
            recap.PublishedAtUtc ??= nowUtc;
            recap.IsAutoPublished = true;
        }

        var usedStorySlugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<WeeklyRecapItem>();
        foreach (var group in selectedByCategory)
        {
            int rank = 1;
            foreach (var candidate in group.Value)
            {
                var aiStory = storyNarratives.GetValueOrDefault(candidate.Key);
                var finalHeadline = TrimToLength(aiStory?.Headline ?? candidate.Headline, 300);
                var storySlug = EnsureUniqueStorySlug(finalHeadline, usedStorySlugs);

                var item = new WeeklyRecapItem
                {
                    Id = Guid.NewGuid().ToString("N"),
                    WeeklyRecapId = recap.Id,
                    Category = group.Key,
                    Rank = rank++,
                    Headline = finalHeadline,
                    Slug = storySlug,
                    RecapSummary = aiStory?.RecapSummary ?? candidate.FallbackSummary,
                    StoryBody = aiStory?.StoryBody ?? candidate.FallbackStoryBody,
                    Keywords = candidate.Keywords,
                    NarrativeEngine = aiStory?.Engine ?? RecapNarrativeEngine.ExtractiveFallback,
                    IsMultiWeekThread = candidate.IsMultiWeekThread,
                    ThreadStartedAtUtc = candidate.ThreadStartedAtUtc,
                    OriginContext = aiStory?.OriginContext ?? candidate.OriginContext,
                    WeeklyDevelopment = aiStory?.WeeklyDevelopment ?? candidate.WeeklyDevelopment,
                    CurrentOutcome = aiStory?.CurrentOutcome ?? candidate.CurrentOutcome,
                    TimelineSteps = candidate.TimelineSteps,
                    ScriptSegment = aiStory?.ScriptSegment ?? candidate.FallbackScriptSegment,
                    SourceCount = candidate.SourceCount,
                    ArticleCount = candidate.ArticleCount,
                    PrevalenceScore = Math.Round(candidate.PrevalenceScore, 2),
                    StoryClusterId = candidate.StoryClusterId,
                    StoryClusterSlug = candidate.StoryClusterSlug,
                    LeadArticleId = candidate.LeadArticleId,
                    LeadArticleSlug = candidate.LeadArticleSlug,
                    ImageUrl = candidate.ImageUrl,
                    PublishedAtUtc = candidate.PublishedAtUtc
                };
                items.Add(item);
            }
        }

        var personalities = new List<WeeklyRecapPersonality>();
        int pRank = 1;
        foreach (var p in personalityCandidates)
        {
            var aiP = editionSynthesis.PersonalitiesByName.GetValueOrDefault(p.Name.ToLowerInvariant());
            personalities.Add(new WeeklyRecapPersonality
            {
                Id = Guid.NewGuid().ToString("N"),
                WeeklyRecapId = recap.Id,
                TopicId = p.TopicId,
                TopicSlug = p.TopicSlug,
                Name = TrimToLength(p.Name, 150),
                RoleOrTitle = TrimToLength(aiP?.RoleOrTitle ?? p.RoleOrTitle, 160),
                PrimaryCategory = p.PrimaryCategory,
                Rank = pRank++,
                MentionCount = p.MentionCount,
                ClusterCount = p.ClusterCount,
                WhatHappened = aiP?.WhatHappened ?? p.FallbackWhatHappened,
                WhereItWent = aiP?.WhereItWent ?? p.FallbackWhereItWent,
                ScriptSegment = aiP?.ScriptSegment ?? p.FallbackScriptSegment,
                ImageUrl = p.ImageUrl,
                RelatedClusterIds = p.RelatedClusterIds
            });
        }

        recap.Items = items;
        recap.Personalities = personalities;

        // Auto-generate Newspaper Editorial Comics when enabled and Gemini key is configured.
        // Weekly honors Recap:ComicAutoGenerate (all stories); Daily honors Recap:DailyComicMode (LeadOnly | All | None).
        if (comicService is not null && !string.IsNullOrWhiteSpace(apiKey) && await comicService.IsComicAutoGenerateEnabledAsync(ct))
        {
            List<WeeklyRecapItem> comicTargets;
            if (isDaily)
            {
                var dailyComicMode = await GetDailyComicModeAsync(ct);
                comicTargets = dailyComicMode switch
                {
                    RecapComicMode.None => [],
                    RecapComicMode.All => items,
                    _ => items.OrderByDescending(i => i.PrevalenceScore).Take(1).ToList()
                };
            }
            else
            {
                comicTargets = items;
            }

            if (comicTargets.Count > 0)
            {
                using var comicThrottle = new SemaphoreSlim(2, 2);
                var comicTasks = comicTargets.Select(async item =>
                {
                    await comicThrottle.WaitAsync(ct);
                    try
                    {
                        var res = await comicService.GenerateComicForItemAsync(item, ct: ct);
                        item.ComicPrompt = res.ComicPrompt;
                        item.ComicCaption = res.ComicCaption;
                        if (res.Success && !string.IsNullOrWhiteSpace(res.ComicImageUrl))
                        {
                            item.ComicImageUrl = res.ComicImageUrl;
                            item.ComicStatus = RecapComicStatus.Ready;
                        }
                        else
                        {
                            item.ComicStatus = RecapComicStatus.Failed;
                        }
                    }
                    finally
                    {
                        comicThrottle.Release();
                    }
                });
                await Task.WhenAll(comicTasks);
            }
        }

        recap.ThumbnailUrl = items.Select(i => i.ComicImageUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u))
            ?? items.Select(i => i.ImageUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u));
        recap.ScriptText = BuildFullScript(recap.Title, recap.EditorialIntro, items, personalities, isDaily);

        await db.SaveChangesAsync(ct);

        if (recap.Status == RecapStatus.Published)
        {
            await NotifyIndexNowAsync(recap, ct);
        }

        logger.LogInformation(
            "Generated {Cadence} Recap {PeriodKey} ({Slug}) with {ItemCount} stories ({GeminiCount} via Gemini) and {PersonalityCount} personalities. Status={Status}",
            recap.Cadence,
            recap.WeekKey,
            recap.Slug,
            items.Count,
            items.Count(i => i.NarrativeEngine.StartsWith("Gemini", StringComparison.OrdinalIgnoreCase)),
            personalities.Count,
            recap.Status);

        return MapToDto(recap, null);
    }

    public async Task<RecapItemResponseDto?> RewriteStoryWithGeminiAsync(
        string recapId,
        string itemId,
        CancellationToken ct = default)
    {
        var recap = await db.WeeklyRecaps
            .Include(r => r.Items)
            .Include(r => r.Personalities)
            .FirstOrDefaultAsync(r => r.Id == recapId, ct);

        var item = recap?.Items.FirstOrDefault(i => i.Id.Equals(itemId, StringComparison.OrdinalIgnoreCase));
        if (recap is null || item is null) return null;

        var apiKey = await ResolveGeminiApiKeyAsync(ct);
        var model = await ResolveGeminiModelAsync(ct);

        // Gather fresh multi-source articles (including full Article.Content) for this item
        var sourceArticles = new List<Article>();
        if (!string.IsNullOrWhiteSpace(item.StoryClusterId))
        {
            var clusterArticleIds = await db.StoryClusterArticles
                .AsNoTracking()
                .Where(ca => ca.ClusterId == item.StoryClusterId)
                .Select(ca => ca.ArticleId)
                .ToListAsync(ct);

            if (clusterArticleIds.Count > 0)
            {
                sourceArticles = await db.Articles
                    .AsNoTracking()
                    .Include(a => a.Enrichment)
                    .Include(a => a.ArticleTopics).ThenInclude(at => at.Topic)
                    .Where(a => clusterArticleIds.Contains(a.Id))
                    .OrderByDescending(a => a.PublishedAt)
                    .Take(6)
                    .ToListAsync(ct);
            }
        }

        if (sourceArticles.Count == 0 && !string.IsNullOrWhiteSpace(item.LeadArticleId))
        {
            var lead = await db.Articles
                .AsNoTracking()
                .Include(a => a.Enrichment)
                .Include(a => a.ArticleTopics).ThenInclude(at => at.Topic)
                .FirstOrDefaultAsync(a => a.Id == item.LeadArticleId, ct);
            if (lead is not null) sourceArticles.Add(lead);
        }

        var keywords = item.Keywords.Count > 0
            ? item.Keywords
            : ExtractStoryKeywords(sourceArticles, item.Category, item.Headline);

        var sourceContext = sourceArticles.Count > 0
            ? BuildRichSourceContext(sourceArticles, [])
            : $"Headline: {item.Headline}\nSummary: {item.RecapSummary}\nOrigin: {item.OriginContext}\nDevelopment: {item.WeeklyDevelopment}\nOutcome: {item.CurrentOutcome}";

        var candidate = new StoryCandidate(
            Key: $"rewrite:{item.Id}",
            Category: item.Category,
            Headline: item.Headline,
            FallbackSummary: item.RecapSummary,
            FallbackStoryBody: string.IsNullOrWhiteSpace(item.StoryBody) ? item.RecapSummary : item.StoryBody,
            IsMultiWeekThread: item.IsMultiWeekThread,
            ThreadStartedAtUtc: item.ThreadStartedAtUtc ?? item.PublishedAtUtc,
            OriginContext: item.OriginContext,
            WeeklyDevelopment: item.WeeklyDevelopment ?? item.RecapSummary,
            CurrentOutcome: item.CurrentOutcome ?? string.Empty,
            TimelineSteps: item.TimelineSteps,
            FallbackScriptSegment: item.ScriptSegment,
            SourceCount: item.SourceCount,
            ArticleCount: item.ArticleCount,
            PrevalenceScore: item.PrevalenceScore,
            StoryClusterId: item.StoryClusterId,
            StoryClusterSlug: item.StoryClusterSlug,
            LeadArticleId: item.LeadArticleId,
            LeadArticleSlug: item.LeadArticleSlug,
            ImageUrl: item.ImageUrl,
            PublishedAtUtc: item.PublishedAtUtc,
            Sources: sourceArticles.Select(a => a.Source).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).Distinct().ToList(),
            Keywords: keywords,
            RichSourceContext: sourceContext);

        var isDailyRecap = NormalizeStoredCadence(recap.Cadence) == RecapCadence.Daily;
        var periodLabel = isDailyRecap
            ? BuildDailyDateLabel(recap.WeekEndUtc)
            : BuildDateRangeLabel(recap.WeekStartUtc, recap.WeekEndUtc);
        var rewritten = await SynthesizeSingleStoryWithGeminiAsync(periodLabel, candidate, apiKey, model, isDailyRecap, ct);

        item.Headline = TrimToLength(rewritten.Headline ?? item.Headline, 300);
        item.RecapSummary = rewritten.RecapSummary ?? item.RecapSummary;
        item.StoryBody = rewritten.StoryBody ?? item.StoryBody;
        item.OriginContext = rewritten.OriginContext ?? item.OriginContext;
        item.WeeklyDevelopment = rewritten.WeeklyDevelopment ?? item.WeeklyDevelopment;
        item.CurrentOutcome = rewritten.CurrentOutcome ?? item.CurrentOutcome;
        item.ScriptSegment = rewritten.ScriptSegment ?? item.ScriptSegment;
        item.Keywords = keywords;
        item.NarrativeEngine = rewritten.Engine;

        // Preserve canonical slug if edition is already Published; update slug if still Draft/PendingReview
        if (recap.Status != RecapStatus.Published || string.IsNullOrWhiteSpace(item.Slug))
        {
            var otherSlugs = recap.Items
                .Where(i => i.Id != item.Id && !string.IsNullOrWhiteSpace(i.Slug))
                .Select(i => i.Slug)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            item.Slug = EnsureUniqueStorySlug(item.Headline, otherSlugs);
        }

        recap.ScriptText = BuildFullScript(
            recap.Title,
            recap.EditorialIntro,
            recap.Items.ToList(),
            recap.Personalities.ToList(),
            NormalizeStoredCadence(recap.Cadence) == RecapCadence.Daily);
        recap.UpdatedAtUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);

        if (recap.Status == RecapStatus.Published)
        {
            await NotifyIndexNowAsync(recap, ct);
        }

        return MapItemToDto(item);
    }

    public async Task<RecapItemResponseDto?> GenerateStoryComicAsync(
        string recapId,
        string itemId,
        GenerateComicRequest? request = null,
        CancellationToken ct = default)
    {
        var recap = await db.WeeklyRecaps
            .Include(r => r.Items)
            .FirstOrDefaultAsync(r => r.Id == recapId, ct);

        var item = recap?.Items.FirstOrDefault(i => i.Id.Equals(itemId, StringComparison.OrdinalIgnoreCase));
        if (recap is null || item is null) return null;

        if (comicService is null)
        {
            item.ComicStatus = RecapComicStatus.Failed;
            await db.SaveChangesAsync(ct);
            return MapItemToDto(item);
        }

        var promptToUse = !string.IsNullOrWhiteSpace(request?.CustomPrompt)
            ? request.CustomPrompt
            : (request?.ForceRegenerate == true ? null : item.ComicPrompt);

        var res = await comicService.GenerateComicForItemAsync(
            item,
            customPrompt: promptToUse,
            imageModelOverride: request?.ImageModel,
            ct: ct);

        item.ComicPrompt = res.ComicPrompt ?? item.ComicPrompt;
        item.ComicCaption = res.ComicCaption ?? item.ComicCaption;

        if (res.Success && !string.IsNullOrWhiteSpace(res.ComicImageUrl))
        {
            item.ComicImageUrl = res.ComicImageUrl;
            item.ComicStatus = RecapComicStatus.Ready;
            recap.ThumbnailUrl = OrderRecapItems(recap.Items)
                .Select(i => i.ComicImageUrl)
                .FirstOrDefault(u => !string.IsNullOrWhiteSpace(u)) ?? recap.ThumbnailUrl;
        }
        else
        {
            item.ComicStatus = RecapComicStatus.Failed;
        }

        recap.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        if (recap.Status == RecapStatus.Published && item.ComicStatus == RecapComicStatus.Ready)
        {
            await NotifyIndexNowAsync(recap, ct);
        }

        return MapItemToDto(item);
    }

    public async Task<GenerateAllComicsResponseDto?> GenerateAllEditionComicsAsync(
        string recapId,
        bool forceRegenerate = false,
        string? imageModelOverride = null,
        CancellationToken ct = default)
    {
        var recap = await db.WeeklyRecaps
            .Include(r => r.Items)
            .FirstOrDefaultAsync(r => r.Id == recapId, ct);

        if (recap is null) return null;
        if (comicService is null) return new GenerateAllComicsResponseDto(0, recap.Items.Count, 0);

        int generated = 0, failed = 0, skipped = 0;
        var targets = new List<WeeklyRecapItem>();

        foreach (var item in OrderRecapItems(recap.Items))
        {
            if (!forceRegenerate && item.ComicStatus == RecapComicStatus.Ready && !string.IsNullOrWhiteSpace(item.ComicImageUrl))
            {
                skipped++;
            }
            else
            {
                targets.Add(item);
            }
        }

        using var throttle = new SemaphoreSlim(2, 2);
        var tasks = targets.Select(async item =>
        {
            await throttle.WaitAsync(ct);
            try
            {
                var res = await comicService.GenerateComicForItemAsync(
                    item,
                    customPrompt: null,
                    imageModelOverride: imageModelOverride,
                    ct: ct);

                item.ComicPrompt = res.ComicPrompt ?? item.ComicPrompt;
                item.ComicCaption = res.ComicCaption ?? item.ComicCaption;

                if (res.Success && !string.IsNullOrWhiteSpace(res.ComicImageUrl))
                {
                    item.ComicImageUrl = res.ComicImageUrl;
                    item.ComicStatus = RecapComicStatus.Ready;
                    Interlocked.Increment(ref generated);
                }
                else
                {
                    item.ComicStatus = RecapComicStatus.Failed;
                    Interlocked.Increment(ref failed);
                }
            }
            finally
            {
                throttle.Release();
            }
        });

        await Task.WhenAll(tasks);

        var leadComic = OrderRecapItems(recap.Items).Select(i => i.ComicImageUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u));
        if (!string.IsNullOrWhiteSpace(leadComic)) recap.ThumbnailUrl = leadComic;
        recap.UpdatedAtUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);

        if (recap.Status == RecapStatus.Published && generated > 0)
        {
            await NotifyIndexNowAsync(recap, ct);
        }

        return new GenerateAllComicsResponseDto(generated, failed, skipped);
    }

    public async Task<WeeklyRecapResponseDto?> UpdateRecapDraftAsync(
        string id,
        UpdateRecapDraftRequest request,
        CancellationToken ct = default)
    {
        var recap = await db.WeeklyRecaps
            .Include(r => r.Items)
            .Include(r => r.Personalities)
            .FirstOrDefaultAsync(r => r.Id == id, ct);

        if (recap is null) return null;

        if (!string.IsNullOrWhiteSpace(request.Title)) recap.Title = TrimToLength(request.Title.Trim(), 200);
        if (request.MetaDescription is not null) recap.MetaDescription = TrimToLength(request.MetaDescription.Trim(), 320);
        if (!string.IsNullOrWhiteSpace(request.EditorialIntro)) recap.EditorialIntro = request.EditorialIntro.Trim();
        if (request.EditorNote is not null) recap.EditorNote = TrimToLength(request.EditorNote.Trim(), 1000);
        if (!string.IsNullOrWhiteSpace(request.AuthorName)) recap.AuthorName = TrimToLength(request.AuthorName.Trim(), 120);
        if (request.AuthorRole is not null) recap.AuthorRole = TrimToLength(request.AuthorRole.Trim(), 120);

        if (request.Items is { Count: > 0 })
        {
            var itemsById = recap.Items.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var upd in request.Items)
            {
                if (!itemsById.TryGetValue(upd.Id, out var entity)) continue;
                if (upd.Remove)
                {
                    db.WeeklyRecapItems.Remove(entity);
                    recap.Items.Remove(entity);
                    continue;
                }

                entity.Category = NormalizeCategoryBucket(upd.Category);
                entity.Rank = upd.Rank;
                entity.Headline = TrimToLength(upd.Headline.Trim(), 300);
                entity.RecapSummary = upd.RecapSummary.Trim();
                if (upd.StoryBody is not null) entity.StoryBody = upd.StoryBody.Trim();
                entity.IsMultiWeekThread = upd.IsMultiWeekThread;
                entity.OriginContext = upd.OriginContext?.Trim();
                entity.WeeklyDevelopment = upd.WeeklyDevelopment?.Trim();
                entity.CurrentOutcome = upd.CurrentOutcome?.Trim();
                if (upd.ComicPrompt is not null) entity.ComicPrompt = upd.ComicPrompt.Trim();
                if (upd.ComicCaption is not null) entity.ComicCaption = TrimToLength(upd.ComicCaption.Trim(), 300);
                if (string.IsNullOrWhiteSpace(entity.Slug))
                {
                    entity.Slug = slugService.GenerateSlug(entity.Headline, 120);
                }
            }
        }

        if (request.Personalities is { Count: > 0 })
        {
            var pById = recap.Personalities.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var upd in request.Personalities)
            {
                if (!pById.TryGetValue(upd.Id, out var entity)) continue;
                if (upd.Remove)
                {
                    db.WeeklyRecapPersonalities.Remove(entity);
                    recap.Personalities.Remove(entity);
                    continue;
                }

                entity.Rank = upd.Rank;
                entity.Name = TrimToLength(upd.Name.Trim(), 150);
                entity.RoleOrTitle = TrimToLength(upd.RoleOrTitle?.Trim(), 160);
                entity.PrimaryCategory = NormalizeCategoryBucket(upd.PrimaryCategory);
                entity.WhatHappened = upd.WhatHappened.Trim();
                entity.WhereItWent = upd.WhereItWent.Trim();
            }
        }

        recap.ScriptText = BuildFullScript(
            recap.Title,
            recap.EditorialIntro,
            recap.Items.ToList(),
            recap.Personalities.ToList(),
            NormalizeStoredCadence(recap.Cadence) == RecapCadence.Daily);
        recap.UpdatedAtUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);

        if (recap.Status == RecapStatus.Published)
        {
            await NotifyIndexNowAsync(recap, ct);
        }

        return MapToDto(recap, null);
    }

    public async Task<WeeklyRecapResponseDto?> PublishRecapAsync(
        string id,
        PublishRecapRequest? request = null,
        bool isAutoPublish = false,
        CancellationToken ct = default)
    {
        var recap = await db.WeeklyRecaps
            .Include(r => r.Items)
            .Include(r => r.Personalities)
            .FirstOrDefaultAsync(r => r.Id == id, ct);

        if (recap is null) return null;

        var nowUtc = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(request?.AuthorName))
        {
            recap.AuthorName = TrimToLength(request.AuthorName.Trim(), 120);
        }
        else if (isAutoPublish && string.IsNullOrWhiteSpace(recap.AuthorName))
        {
            recap.AuthorName = DefaultEditorialDeskAuthor;
        }

        if (request?.AuthorRole is not null)
        {
            recap.AuthorRole = TrimToLength(request.AuthorRole.Trim(), 120);
        }

        if (request?.EditorNote is not null)
        {
            recap.EditorNote = TrimToLength(request.EditorNote.Trim(), 1000);
        }

        if (!isAutoPublish)
        {
            recap.ReviewedBy = TrimToLength(request?.ReviewedBy ?? recap.AuthorName, 120);
            recap.ReviewedAtUtc = nowUtc;
            recap.IsAutoPublished = false;
        }
        else
        {
            recap.IsAutoPublished = true;
        }

        recap.Status = RecapStatus.Published;
        recap.PublishedAtUtc ??= nowUtc;
        recap.UpdatedAtUtc = nowUtc;
        recap.AutoPublishAtUtc = null;

        await db.SaveChangesAsync(ct);
        await NotifyIndexNowAsync(recap, ct);

        logger.LogInformation(
            "Published WeeklyRecap {WeekKey} ({Slug}). AutoPublished={IsAutoPublished}, Author={Author}",
            recap.WeekKey, recap.Slug, recap.IsAutoPublished, recap.AuthorName);

        return MapToDto(recap, null);
    }

    public async Task<WeeklyRecapResponseDto?> UpdateRecapMediaAsync(
        string id,
        UpdateRecapMediaRequest request,
        CancellationToken ct = default)
    {
        var recap = await db.WeeklyRecaps
            .Include(r => r.Items)
            .Include(r => r.Personalities)
            .FirstOrDefaultAsync(r => r.Id == id, ct);

        if (recap is null) return null;

        if (request.AudioUrl is not null) recap.AudioUrl = TrimToLength(request.AudioUrl.Trim(), 500);
        if (request.AudioDurationSeconds.HasValue) recap.AudioDurationSeconds = request.AudioDurationSeconds;
        if (request.VideoUrl is not null) recap.VideoUrl = TrimToLength(request.VideoUrl.Trim(), 500);
        if (request.ThumbnailUrl is not null) recap.ThumbnailUrl = TrimToLength(request.ThumbnailUrl.Trim(), 500);
        if (!string.IsNullOrWhiteSpace(request.MediaStatus)) recap.MediaStatus = request.MediaStatus.Trim();
        recap.UpdatedAtUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);
        return MapToDto(recap, null);
    }

    public async Task<int> ProcessDueAutoPublishesAsync(CancellationToken ct = default)
    {
        var nowUtc = DateTime.UtcNow;
        var dueIds = await db.WeeklyRecaps
            .AsNoTracking()
            .Where(r => r.Status == RecapStatus.PendingReview
                        && r.AutoPublishAtUtc != null
                        && r.AutoPublishAtUtc <= nowUtc)
            .Select(r => r.Id)
            .ToListAsync(ct);

        int published = 0;
        foreach (var id in dueIds)
        {
            var result = await PublishRecapAsync(id, null, isAutoPublish: true, ct);
            if (result is not null) published++;
        }

        return published;
    }

    // ── Stage 1 Helpers: Story Candidate Building & 14-Day Lookback ──────────

    private List<StoryCandidate> BuildStoryCandidates(
        List<StoryCluster> clusters,
        List<Article> currentPeriodArticles,
        List<Article> priorLookbackArticles,
        Dictionary<string, Article> articlesById,
        Dictionary<string, int> engagementByArticle,
        DateTime periodStartUtc,
        DateTime periodEndUtc,
        bool isDaily,
        HashSet<string> recentDailyClusterIds,
        HashSet<string> recentDailyArticleIds,
        DateTime? lastDailyEndUtc)
    {
        var candidates = new List<StoryCandidate>();
        var coveredArticleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var cluster in clusters)
        {
            var clusterArticles = cluster.ClusterArticles
                .Select(ca => articlesById.GetValueOrDefault(ca.ArticleId))
                .Where(a => a is not null)
                .Cast<Article>()
                .OrderByDescending(a => a.PublishedAt)
                .ToList();

            if (clusterArticles.Count == 0) continue;

            var thisPeriod = clusterArticles.Where(a => a.PublishedAt >= periodStartUtc).ToList();
            if (thisPeriod.Count == 0) continue;

            var appearedInRecentDaily = isDaily && recentDailyClusterIds.Contains(cluster.Id);
            if (appearedInRecentDaily)
            {
                // Anti-repetition delta guard: only resurface a recently featured cluster if it has
                // genuinely new reporting since the last Daily Recap (and not the same lead article).
                var freshSinceLastDaily = thisPeriod.Where(a =>
                    !recentDailyArticleIds.Contains(a.Id)
                    && (!lastDailyEndUtc.HasValue || (a.PublishedAt ?? DateTime.MinValue) > lastDailyEndUtc.Value))
                    .ToList();

                if (freshSinceLastDaily.Count == 0)
                {
                    foreach (var a in thisPeriod) coveredArticleIds.Add(a.Id);
                    continue;
                }

                thisPeriod = freshSinceLastDaily;
            }

            foreach (var a in thisPeriod) coveredArticleIds.Add(a.Id);

            var lead = thisPeriod.First();
            var category = NormalizeCategoryBucket(
                thisPeriod.GroupBy(a => a.Category ?? "General")
                    .OrderByDescending(g => g.Count())
                    .Select(g => g.Key)
                    .FirstOrDefault() ?? "General");

            var engagement = thisPeriod.Sum(a => engagementByArticle.GetValueOrDefault(a.Id));
            var recencyHours = Math.Max(1.0, (periodEndUtc - (lead.PublishedAt ?? periodEndUtc)).TotalHours);
            var recencyBonus = Math.Max(0, 4.0 - (recencyHours / (isDaily ? 8.0 : 48.0)));
            var score = (cluster.SourceCount * 3.0) + (cluster.ArticleCount * 1.5) + (engagement * 0.25) + recencyBonus;

            var priorMatches = FindPriorWeekMatches(clusterArticles, priorLookbackArticles, periodStartUtc);
            candidates.Add(CreateCandidate(
                key: $"cluster:{cluster.Id}",
                category: category,
                headline: cluster.Title,
                cluster: cluster,
                thisPeriodArticles: thisPeriod,
                priorMatches: priorMatches,
                score: score,
                isDaily: isDaily,
                forceContinuingThread: appearedInRecentDaily));
        }

        var unclustered = currentPeriodArticles
            .Where(a => !coveredArticleIds.Contains(a.Id))
            .Where(a => !isDaily || !recentDailyArticleIds.Contains(a.Id))
            .OrderByDescending(a => engagementByArticle.GetValueOrDefault(a.Id))
            .ThenByDescending(a => a.PublishedAt)
            .Take(80);

        foreach (var article in unclustered)
        {
            var category = NormalizeCategoryBucket(article.Category ?? "General");
            var engagement = engagementByArticle.GetValueOrDefault(article.Id);
            var recencyHours = Math.Max(1.0, (periodEndUtc - (article.PublishedAt ?? periodEndUtc)).TotalHours);
            var score = 2.0 + (engagement * 0.25) + Math.Max(0, 3.0 - (recencyHours / (isDaily ? 8.0 : 48.0)));

            var priorMatches = FindPriorWeekMatches([article], priorLookbackArticles, periodStartUtc);
            candidates.Add(CreateCandidate(
                key: $"article:{article.Id}",
                category: category,
                headline: article.Title,
                cluster: null,
                thisPeriodArticles: [article],
                priorMatches: priorMatches,
                score: score,
                isDaily: isDaily,
                forceContinuingThread: false));
        }

        return candidates;
    }

    private List<Article> FindPriorWeekMatches(
        List<Article> storyArticles,
        List<Article> priorWeekArticles,
        DateTime weekStartUtc)
    {
        var matches = new List<Article>();
        var inClusterPrior = storyArticles.Where(a => a.PublishedAt < weekStartUtc).ToList();
        matches.AddRange(inClusterPrior);

        if (priorWeekArticles.Count == 0) return matches.DistinctBy(a => a.Id).OrderBy(a => a.PublishedAt).ToList();

        var storyTopicIds = storyArticles
            .SelectMany(a => a.ArticleTopics)
            .Select(at => at.TopicId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var leadVector = storyArticles
            .Select(a => a.Embedding?.Vector)
            .FirstOrDefault(v => v is { Length: > 0 });

        foreach (var prior in priorWeekArticles)
        {
            if (matches.Any(m => m.Id == prior.Id)) continue;

            if (storyTopicIds.Count > 0 && prior.ArticleTopics.Count > 0)
            {
                int overlap = prior.ArticleTopics.Count(at => storyTopicIds.Contains(at.TopicId));
                if (overlap >= 2)
                {
                    matches.Add(prior);
                    continue;
                }
            }

            if (leadVector is { Length: > 0 })
            {
                var priorVector = prior.Embedding?.Vector;
                if (priorVector is { Length: > 0 } && CosineSimilarity(leadVector, priorVector) >= LookbackCosineThreshold)
                {
                    matches.Add(prior);
                }
            }
        }

        return matches
            .DistinctBy(a => a.Id)
            .OrderBy(a => a.PublishedAt)
            .Take(5)
            .ToList();
    }

    private StoryCandidate CreateCandidate(
        string key,
        string category,
        string headline,
        StoryCluster? cluster,
        List<Article> thisPeriodArticles,
        List<Article> priorMatches,
        double score,
        bool isDaily,
        bool forceContinuingThread)
    {
        var lead = thisPeriodArticles.First();
        var sources = thisPeriodArticles
            .Select(a => a.Source)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var isContinuingThread = forceContinuingThread || priorMatches.Count > 0;
        var threadStarted = priorMatches.Count > 0
            ? priorMatches.Min(a => a.PublishedAt ?? DateTime.UtcNow)
            : thisPeriodArticles.Min(a => a.PublishedAt ?? DateTime.UtcNow);

        var enrichment = thisPeriodArticles.Select(a => a.Enrichment).FirstOrDefault(e => e is not null);
        var fullSummary = enrichment?.FullSummary;

        var originContext = priorMatches.Count > 0
            ? $"This thread first emerged around {(priorMatches.First().PublishedAt ?? threadStarted):MMM d} when {priorMatches.First().Source} reported: {BuildCleanExcerpt(priorMatches.First())}"
            : null;

        var periodDev = !string.IsNullOrWhiteSpace(fullSummary?.ExecutiveOverview)
            ? fullSummary.ExecutiveOverview
            : !string.IsNullOrWhiteSpace(cluster?.Summary)
                ? cluster.Summary!
                : BuildCleanExcerpt(lead);

        var nextHorizon = isDaily ? "the coming days" : "the coming week";
        var currentOutcome = !string.IsNullOrWhiteSpace(fullSummary?.OutlookOrNextSteps)
            ? fullSummary.OutlookOrNextSteps
            : $"Covered across {Math.Max(1, sources.Count)} {(sources.Count == 1 ? "outlet" : "outlets")} ({string.Join(", ", sources.Take(3))}), with developments continuing into {nextHorizon}.";

        var timeline = new List<RecapTimelineStepDto>();
        if (priorMatches.Count > 0)
        {
            var firstPrior = priorMatches.First();
            timeline.Add(new RecapTimelineStepDto(
                (firstPrior.PublishedAt ?? threadStarted).ToString("MMM d", CultureInfo.InvariantCulture),
                TrimToLength(firstPrior.Title, 180),
                firstPrior.Source));
        }

        foreach (var a in thisPeriodArticles.OrderBy(x => x.PublishedAt).Take(3))
        {
            timeline.Add(new RecapTimelineStepDto(
                (a.PublishedAt ?? DateTime.UtcNow).ToString("MMM d", CultureInfo.InvariantCulture),
                TrimToLength(a.Title, 180),
                a.Source));
        }

        var recapSummary = !string.IsNullOrWhiteSpace(originContext)
            ? $"{originContext} {(isDaily ? "Today" : "This week")}: {periodDev}"
            : periodDev;

        var fallbackBodyParts = new List<string> { periodDev };
        if (!string.IsNullOrWhiteSpace(originContext)) fallbackBodyParts.Add(originContext);
        if (fullSummary?.ContextAndBackground is { Count: > 0 })
        {
            fallbackBodyParts.Add(string.Join(" ", fullSummary.ContextAndBackground.Take(2)));
        }
        fallbackBodyParts.Add(currentOutcome);
        var fallbackStoryBody = string.Join("\n\n", fallbackBodyParts.Where(p => !string.IsNullOrWhiteSpace(p)));

        var keywords = ExtractStoryKeywords(thisPeriodArticles.Concat(priorMatches), category, headline);
        var richSourceContext = BuildRichSourceContext(thisPeriodArticles, priorMatches, isDaily);

        return new StoryCandidate(
            Key: key,
            Category: category,
            Headline: headline,
            FallbackSummary: TrimToLength(recapSummary, 900),
            FallbackStoryBody: fallbackStoryBody,
            IsMultiWeekThread: isContinuingThread,
            ThreadStartedAtUtc: threadStarted,
            OriginContext: originContext,
            WeeklyDevelopment: TrimToLength(periodDev, 600),
            CurrentOutcome: TrimToLength(currentOutcome, 500),
            TimelineSteps: timeline,
            FallbackScriptSegment: TrimToLength($"{headline}. {recapSummary} {currentOutcome}", 900),
            SourceCount: cluster?.SourceCount ?? Math.Max(1, sources.Count),
            ArticleCount: cluster?.ArticleCount ?? thisPeriodArticles.Count,
            PrevalenceScore: score,
            StoryClusterId: cluster?.Id,
            StoryClusterSlug: cluster?.Slug,
            LeadArticleId: lead.Id,
            LeadArticleSlug: lead.Slug,
            ImageUrl: cluster?.ImageUrl ?? thisPeriodArticles.Select(a => a.ImageUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u)),
            PublishedAtUtc: lead.PublishedAt ?? DateTime.UtcNow,
            Sources: sources,
            Keywords: keywords,
            RichSourceContext: richSourceContext);
    }

    private static List<string> ExtractStoryKeywords(IEnumerable<Article> articles, string category, string headline)
    {
        var keywords = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string? value)
        {
            var clean = value?.Trim();
            if (string.IsNullOrWhiteSpace(clean) || clean.Length < 2 || clean.Length > 60) return;
            if (seen.Add(clean)) keywords.Add(clean);
        }

        foreach (var a in articles)
        {
            foreach (var t in a.ArticleTopics.Where(at => at.Topic is not null).Select(at => at.Topic!.Name))
            {
                TryAdd(t);
                if (keywords.Count >= 8) break;
            }

            if (keywords.Count < 8 && a.Enrichment?.FullSummary?.KeyFiguresAndEntities is { Count: > 0 } figs)
            {
                foreach (var f in figs)
                {
                    TryAdd(f.Split('(', '-', ':')[0]);
                    if (keywords.Count >= 8) break;
                }
            }
        }

        TryAdd(category);
        TryAdd("Nigeria");

        // Fallback capitalized headline phrases if few topics exist
        if (keywords.Count < 4)
        {
            foreach (var word in headline.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = word.Trim(',', '.', ':', ';', '"', '\'', '—', '-');
                if (trimmed.Length >= 4 && char.IsUpper(trimmed[0]))
                {
                    TryAdd(trimmed);
                    if (keywords.Count >= 8) break;
                }
            }
        }

        return keywords.Take(10).ToList();
    }

    private static string BuildRichSourceContext(List<Article> currentArticles, List<Article> priorMatches, bool isDaily = false)
    {
        var sb = new StringBuilder();

        void AppendArticle(Article a, string windowLabel)
        {
            if (sb.Length >= MaxTotalSourceContextChars) return;

            sb.AppendLine($"[{windowLabel}] Source: {a.Source ?? "Nigerian Media"} | Date: {(a.PublishedAt ?? DateTime.UtcNow):yyyy-MM-dd}");
            sb.AppendLine($"Headline: {a.Title}");

            var excerpt = BuildCleanExcerpt(a);
            if (!string.IsNullOrWhiteSpace(excerpt))
            {
                sb.AppendLine($"Excerpt: {excerpt}");
            }

            if (a.Enrichment is not null)
            {
                var takeaways = a.Enrichment.KeyTakeaways;
                if (takeaways.Count > 0)
                {
                    sb.AppendLine($"Key Takeaways: {string.Join(" | ", takeaways.Take(3))}");
                }
                if (a.Enrichment.FullSummary is { } fs)
                {
                    if (!string.IsNullOrWhiteSpace(fs.ExecutiveOverview))
                        sb.AppendLine($"Overview: {fs.ExecutiveOverview}");
                    if (fs.ContextAndBackground.Count > 0)
                        sb.AppendLine($"Background: {string.Join(" ", fs.ContextAndBackground.Take(2))}");
                }
            }

            // Include full internal scraped body text where available (strictly server-side input to Gemini)
            if (!string.IsNullOrWhiteSpace(a.Content))
            {
                var cleanBody = HtmlRegex().Replace(a.Content, " ");
                cleanBody = WhitespaceRegex().Replace(cleanBody, " ").Trim();
                if (cleanBody.Length > 0)
                {
                    var remaining = Math.Max(0, MaxTotalSourceContextChars - sb.Length - 100);
                    var sliceLen = Math.Min(MaxBodyCharsPerSource, remaining);
                    if (sliceLen > 120)
                    {
                        sb.AppendLine($"Full Reporting Body (internal reference only — rewrite originally, do not copy): {TrimToLength(cleanBody, sliceLen)}");
                    }
                }
            }

            sb.AppendLine();
        }

        foreach (var a in currentArticles.Take(4)) AppendArticle(a, isDaily ? "TODAY (24H)" : "THIS WEEK");
        foreach (var p in priorMatches.Take(2)) AppendArticle(p, isDaily ? "PRIOR CONTEXT (7-DAY LOOKBACK)" : "PRIOR WEEK (14-DAY LOOKBACK)");

        return sb.ToString().Trim();
    }

    private static Dictionary<string, List<StoryCandidate>> SelectStoriesByCategory(List<StoryCandidate> candidates)
    {
        var result = new Dictionary<string, List<StoryCandidate>>(StringComparer.OrdinalIgnoreCase);

        foreach (var cat in CoreCategories)
        {
            var list = candidates
                .Where(c => c.Category.Equals(cat, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => c.PrevalenceScore)
                .Take(MaxStoriesPerCategory)
                .ToList();

            if (list.Count > 0) result[cat] = list;
        }

        var other = candidates
            .Where(c => !CoreCategories.Contains(c.Category, StringComparer.OrdinalIgnoreCase))
            .OrderByDescending(c => c.PrevalenceScore)
            .Take(MaxStoriesPerCategory)
            .ToList();

        if (other.Count > 0) result["Other"] = other;

        return result;
    }

    /// <summary>
    /// Selects a lean, high-signal set of Daily Recap stories: at most 2 per category bucket
    /// and capped globally at 8 top stories so quiet beats are never padded.
    /// </summary>
    private static Dictionary<string, List<StoryCandidate>> SelectDailyStoriesByCategory(List<StoryCandidate> candidates)
    {
        var perBucketPool = new List<StoryCandidate>();

        foreach (var cat in CoreCategories)
        {
            perBucketPool.AddRange(candidates
                .Where(c => c.Category.Equals(cat, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => c.PrevalenceScore)
                .Take(MaxStoriesPerCategoryDaily));
        }

        perBucketPool.AddRange(candidates
            .Where(c => !CoreCategories.Contains(c.Category, StringComparer.OrdinalIgnoreCase))
            .OrderByDescending(c => c.PrevalenceScore)
            .Take(MaxStoriesPerCategoryDaily));

        var topOverall = perBucketPool
            .OrderByDescending(c => c.PrevalenceScore)
            .Take(MaxTotalStoriesDaily)
            .ToList();

        var result = new Dictionary<string, List<StoryCandidate>>(StringComparer.OrdinalIgnoreCase);
        foreach (var cat in CoreCategories.Append("Other"))
        {
            var bucket = topOverall
                .Where(c => cat == "Other"
                    ? !CoreCategories.Contains(c.Category, StringComparer.OrdinalIgnoreCase)
                    : c.Category.Equals(cat, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => c.PrevalenceScore)
                .ToList();

            if (bucket.Count > 0) result[cat] = bucket;
        }

        return result;
    }

    // ── Stage 2 Helpers: Prominent Personalities ─────────────────────────────

    private List<PersonalityCandidate> ExtractProminentPersonalities(
        List<Article> currentPeriodArticles,
        List<StoryCluster> clusters,
        Dictionary<string, int> engagementByArticle,
        int maxPersonalities = MaxPersonalities)
    {
        var articleToCluster = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in clusters)
        {
            foreach (var ca in c.ClusterArticles)
            {
                articleToCluster.TryAdd(ca.ArticleId, c.Id);
            }
        }

        var grouped = new Dictionary<string, PersonalityAccumulator>(StringComparer.OrdinalIgnoreCase);

        foreach (var article in currentPeriodArticles)
        {
            var personTopics = article.ArticleTopics
                .Where(at => at.Topic is not null && at.Topic.Type == TopicType.Person)
                .Select(at => at.Topic!)
                .ToList();

            foreach (var topic in personTopics)
            {
                if (!grouped.TryGetValue(topic.Name, out var acc))
                {
                    acc = new PersonalityAccumulator(topic.Id, topic.Slug, topic.Name);
                    grouped[topic.Name] = acc;
                }

                acc.AddArticle(article, articleToCluster.GetValueOrDefault(article.Id), engagementByArticle.GetValueOrDefault(article.Id));
            }
        }

        if (grouped.Count < Math.Min(5, maxPersonalities))
        {
            foreach (var article in currentPeriodArticles)
            {
                var figures = article.Enrichment?.FullSummary?.KeyFiguresAndEntities;
                if (figures is null) continue;
                foreach (var fig in figures.Where(f => !string.IsNullOrWhiteSpace(f) && f.Length is >= 4 and <= 50))
                {
                    var name = fig.Split('(', '-', ':')[0].Trim();
                    if (name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 2) continue;

                    if (!grouped.TryGetValue(name, out var acc))
                    {
                        acc = new PersonalityAccumulator(null, slugService.GenerateSlug(name, 80), name);
                        grouped[name] = acc;
                    }

                    acc.AddArticle(article, articleToCluster.GetValueOrDefault(article.Id), engagementByArticle.GetValueOrDefault(article.Id));
                }
            }
        }

        return grouped.Values
            .OrderByDescending(a => (a.ClusterIds.Count * 4.0) + (a.Sources.Count * 2.5) + a.Articles.Count + (a.Engagement * 0.2))
            .Take(maxPersonalities)
            .Select(a =>
            {
                var ordered = a.Articles.OrderBy(x => x.PublishedAt).ToList();
                var latest = ordered.Last();
                var primaryCat = NormalizeCategoryBucket(
                    a.Articles.GroupBy(x => x.Category ?? "Politics")
                        .OrderByDescending(g => g.Count())
                        .Select(g => g.Key)
                        .FirstOrDefault() ?? "Politics");

                var whatHappened = $"Featured across {a.Articles.Count} {(a.Articles.Count == 1 ? "report" : "reports")} from {Math.Max(1, a.Sources.Count)} {(a.Sources.Count == 1 ? "outlet" : "outlets")}, led by: {ordered.First().Title}.";
                var whereItWent = ordered.Count > 1
                    ? $"Latest update ({latest.PublishedAt:MMM d}): {BuildCleanExcerpt(latest)}"
                    : BuildCleanExcerpt(latest);

                return new PersonalityCandidate(
                    TopicId: a.TopicId,
                    TopicSlug: a.TopicSlug,
                    Name: a.Name,
                    RoleOrTitle: null,
                    PrimaryCategory: primaryCat,
                    MentionCount: a.Articles.Count,
                    ClusterCount: a.ClusterIds.Count,
                    FallbackWhatHappened: TrimToLength(whatHappened, 500),
                    FallbackWhereItWent: TrimToLength(whereItWent, 500),
                    FallbackScriptSegment: TrimToLength($"{a.Name}: {whatHappened} {whereItWent}", 600),
                    ImageUrl: a.Articles.Select(x => x.ImageUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u)),
                    RelatedClusterIds: a.ClusterIds.Take(6).ToList());
            })
            .ToList();
    }

    // ── Stage 3 Helpers: Per-Story Gemini Storytelling + Search Grounding ────

    private async Task<Dictionary<string, SynthesizedStory>> SynthesizeAllStoriesWithGeminiAsync(
        string periodLabel,
        Dictionary<string, List<StoryCandidate>> selectedByCategory,
        string? apiKey,
        string model,
        bool isDaily,
        CancellationToken ct)
    {
        var allCandidates = selectedByCategory.Values.SelectMany(v => v).ToList();
        var results = new ConcurrentDictionary<string, SynthesizedStory>(StringComparer.OrdinalIgnoreCase);

        if (allCandidates.Count == 0 || string.IsNullOrWhiteSpace(apiKey))
        {
            return new Dictionary<string, SynthesizedStory>(StringComparer.OrdinalIgnoreCase);
        }

        using var throttle = new SemaphoreSlim(MaxConcurrentGeminiStoryCalls, MaxConcurrentGeminiStoryCalls);
        var tasks = allCandidates.Select(async candidate =>
        {
            await throttle.WaitAsync(ct);
            try
            {
                var story = await SynthesizeSingleStoryWithGeminiAsync(periodLabel, candidate, apiKey, model, isDaily, ct);
                results[candidate.Key] = story;
            }
            finally
            {
                throttle.Release();
            }
        });

        await Task.WhenAll(tasks);
        return new Dictionary<string, SynthesizedStory>(results, StringComparer.OrdinalIgnoreCase);
    }

    private async Task<SynthesizedStory> SynthesizeSingleStoryWithGeminiAsync(
        string periodLabel,
        StoryCandidate candidate,
        string? apiKey,
        string model,
        bool isDaily,
        CancellationToken ct)
    {
        var fallback = new SynthesizedStory(
            Headline: candidate.Headline,
            RecapSummary: candidate.FallbackSummary,
            StoryBody: candidate.FallbackStoryBody,
            OriginContext: candidate.OriginContext,
            WeeklyDevelopment: candidate.WeeklyDevelopment,
            CurrentOutcome: candidate.CurrentOutcome,
            ScriptSegment: candidate.FallbackScriptSegment,
            Engine: RecapNarrativeEngine.ExtractiveFallback);

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return fallback;
        }

        var prompt = BuildPerStoryPrompt(periodLabel, candidate, isDaily);

        // Attempt 1: With Google Search Grounding (strictly anchored to story keywords)
        var groundedText = await CallGeminiRawAsync(
            auditId: candidate.Key,
            auditTitle: candidate.Headline,
            prompt: prompt,
            apiKey: apiKey,
            model: model,
            useGoogleSearchGrounding: true,
            temperature: 0.45,
            ct: ct);

        if (!string.IsNullOrWhiteSpace(groundedText))
        {
            var parsed = ParseSingleStoryJson(groundedText, fallback, RecapNarrativeEngine.GeminiGrounded);
            if (parsed is not null) return parsed;
        }

        // Attempt 2: Retry without Google Search tool (graceful fallback if model/tier rejects search grounding)
        var standardText = await CallGeminiRawAsync(
            auditId: candidate.Key,
            auditTitle: candidate.Headline,
            prompt: prompt,
            apiKey: apiKey,
            model: model,
            useGoogleSearchGrounding: false,
            temperature: 0.45,
            ct: ct);

        if (!string.IsNullOrWhiteSpace(standardText))
        {
            var parsed = ParseSingleStoryJson(standardText, fallback, RecapNarrativeEngine.Gemini);
            if (parsed is not null) return parsed;
        }

        return fallback;
    }

    private static string BuildPerStoryPrompt(string periodLabel, StoryCandidate c, bool isDaily = false)
    {
        var sb = new StringBuilder();
        if (isDaily)
        {
            sb.AppendLine("You are a senior newsroom editor at News Stand NG writing a crisp, original Daily News Recap story.");
            sb.AppendLine($"Edition Date: {periodLabel} | Category: {c.Category} | Continuing Multi-Day Thread: {c.IsMultiWeekThread}");
            sb.AppendLine($"STRICT TOPICAL KEYWORDS: {string.Join(", ", c.Keywords)}");
            sb.AppendLine();
            sb.AppendLine("EDITORIAL & GROUNDING RULES:");
            sb.AppendLine("1. Craft a UNIQUE, compelling, search-friendly original headline (55-85 chars). Front-load the main entity or topic. NEVER copy-paste any publisher's headline verbatim.");
            sb.AppendLine("2. Write a crisp `recapSummary` (120-155 chars, complete sentence) suitable for SEO meta descriptions and social cards.");
            sb.AppendLine("3. Write a tight, original daily digest `storyBody` of 220 to 320 words with 1 to 2 concise Markdown `## ` subheadings (paragraphs and headings separated by \\n\\n):");
            sb.AppendLine("   - Opening lead paragraph (no heading): Exactly what changed or broke today, attributing Nigerian outlets naturally inline.");
            sb.AppendLine("   - `## What Changed Today` (or topical heading): Concrete context & stakes — if this is a continuing thread, focus on today's material delta rather than repeating earlier days.");
            sb.AppendLine("   - `## What to Watch Next`: Immediate next step, reaction, or upcoming decision.");
            sb.AppendLine("4. You may use Google Search grounding to verify facts ONLY while strictly adhering to the STRICT TOPICAL KEYWORDS above.");
            sb.AppendLine("5. NEVER pad with filler, NEVER plagiarize or copy sentences verbatim from source reporting, and NEVER fabricate quotes or statistics.");
            sb.AppendLine();
            sb.AppendLine("Return ONLY valid JSON (no markdown fences) matching this exact schema:");
            sb.AppendLine("""
            {
              "headline": "Unique original daily headline (55-85 chars)",
              "recapSummary": "Crisp 120-155 character teaser for SEO meta description and cards.",
              "storyBody": "Opening lead paragraph...\n\n## What Changed Today\n\nContext and delta paragraph...\n\n## What to Watch Next\n\nImmediate outlook paragraph...",
              "originContext": "1 sentence on prior context if continuing thread (or null if breaking today)",
              "weeklyDevelopment": "1-2 sentences on today's key development",
              "currentOutcome": "1 sentence on where things stand tonight",
              "scriptSegment": "Conversational 2-3 sentence daily evening broadcast narration script"
            }
            """);
        }
        else
        {
            sb.AppendLine("You are a senior magazine feature editor at News Stand NG writing an original Weekly News Recap story.");
            sb.AppendLine($"Edition Week: {periodLabel} | Category: {c.Category} | Multi-Week Thread: {c.IsMultiWeekThread}");
            sb.AppendLine($"STRICT TOPICAL KEYWORDS: {string.Join(", ", c.Keywords)}");
            sb.AppendLine();
            sb.AppendLine("EDITORIAL & GROUNDING RULES:");
            sb.AppendLine("1. Craft a UNIQUE, compelling, search-friendly original storytelling headline (55-85 chars). Front-load the main entity or topic. NEVER copy-paste any publisher's headline verbatim.");
            sb.AppendLine("2. Write a crisp `recapSummary` (120-155 chars, complete sentence) suitable for SEO meta descriptions and social cards.");
            sb.AppendLine("3. Write an in-depth, original magazine-style narrative `storyBody` of 450 to 600 words with 2 to 3 concise Markdown `## ` subheadings (paragraphs and headings separated by \\n\\n):");
            sb.AppendLine("   - Opening lead paragraph (no heading): Compelling narrative hook & exactly what shifted this week.");
            sb.AppendLine("   - `## The Backstory` (or specific topical heading): Deeper 14-day continuity & how coverage evolved across Nigerian outlets, attributing sources naturally inline.");
            sb.AppendLine("   - `## Why It Matters`: Concrete economic, political, or everyday stakes for Nigerians.");
            sb.AppendLine("   - `## What to Watch Next`: Where the story stands now, upcoming deadlines, decisions, or catalysts.");
            sb.AppendLine("4. You may use Google Search grounding to verify facts and strengthen context ONLY while strictly adhering to the STRICT TOPICAL KEYWORDS above.");
            sb.AppendLine("5. NEVER pad with generic filler, NEVER plagiarize or copy sentences verbatim from source reporting, and NEVER fabricate quotes or unverified statistics.");
            sb.AppendLine();
            sb.AppendLine("Return ONLY valid JSON (no markdown fences) matching this exact schema:");
            sb.AppendLine("""
            {
              "headline": "Unique original storytelling headline (55-85 chars)",
              "recapSummary": "Crisp 120-155 character executive deck/teaser for SEO meta description and cards.",
              "storyBody": "Opening hook paragraph...\n\n## The Backstory\n\nContext paragraph...\n\n## Why It Matters\n\nStakes paragraph...\n\n## What to Watch Next\n\nOutlook paragraph...",
              "originContext": "1 sentence on how this story started (or null if single-week)",
              "weeklyDevelopment": "1-2 sentences on the key development this week",
              "currentOutcome": "1 sentence on where things stand now",
              "scriptSegment": "Conversational 3-4 sentence broadcast narration script"
            }
            """);
        }
        sb.AppendLine();
        sb.AppendLine("SOURCE REPORTING CONTEXT:");
        sb.AppendLine(c.RichSourceContext);
        return sb.ToString();
    }

    private static SynthesizedStory? ParseSingleStoryJson(string rawText, SynthesizedStory fallback, string engine)
    {
        try
        {
            var cleaned = ExtractJsonObject(rawText);
            if (string.IsNullOrWhiteSpace(cleaned)) return null;

            using var doc = JsonDocument.Parse(cleaned);
            var root = doc.RootElement;

            var headline = GetStringProp(root, "headline");
            var storyBody = GetStringProp(root, "storyBody");
            if (string.IsNullOrWhiteSpace(headline) || string.IsNullOrWhiteSpace(storyBody))
            {
                return null;
            }

            return new SynthesizedStory(
                Headline: headline,
                RecapSummary: GetStringProp(root, "recapSummary") ?? fallback.RecapSummary,
                StoryBody: storyBody.Replace("\\n\\n", "\n\n").Trim(),
                OriginContext: GetStringProp(root, "originContext") ?? fallback.OriginContext,
                WeeklyDevelopment: GetStringProp(root, "weeklyDevelopment") ?? fallback.WeeklyDevelopment,
                CurrentOutcome: GetStringProp(root, "currentOutcome") ?? fallback.CurrentOutcome,
                ScriptSegment: GetStringProp(root, "scriptSegment") ?? fallback.ScriptSegment,
                Engine: engine);
        }
        catch
        {
            return null;
        }
    }

    private async Task<EditionSynthesisResult> SynthesizeEditionIntroAndPersonalitiesAsync(
        string periodLabel,
        Dictionary<string, List<StoryCandidate>> selectedByCategory,
        Dictionary<string, SynthesizedStory> storyNarratives,
        List<PersonalityCandidate> personalities,
        string? apiKey,
        string model,
        bool isDaily,
        CancellationToken ct)
    {
        var fallback = BuildDeterministicEditionSynthesis(periodLabel, selectedByCategory, personalities, isDaily);
        if (string.IsNullOrWhiteSpace(apiKey) || (selectedByCategory.Count == 0 && personalities.Count == 0))
        {
            return fallback;
        }

        var sb = new StringBuilder();
        var editionLabel = isDaily ? "Daily News Recap" : "Weekly News Recap";
        var timeframePhrase = isDaily ? "today" : "this week";
        sb.AppendLine($"You are the senior editor at News Stand NG writing the {editionLabel} edition intro and {(isDaily ? "Key Newsmakers Today" : "Prominent Personalities")} spotlights.");
        sb.AppendLine($"Edition {(isDaily ? "Date" : "Week")}: {periodLabel}");
        sb.AppendLine("Return ONLY valid JSON matching this schema:");
        sb.AppendLine($$"""
        {
          "title": "SEO title <= 60 chars",
          "metaDescription": "120-155 char SEO meta description",
          "editorialIntro": "2-3 sentence original editorial intro weaving the biggest themes {{timeframePhrase}}",
          "personalities": [
            {
              "name": "exact input name",
              "roleOrTitle": "concise public role/title",
              "whatHappened": "1-2 sentences on why they shaped the news {{timeframePhrase}}",
              "whereItWent": "1 sentence on where their story stands",
              "scriptSegment": "short broadcast narration"
            }
          ]
        }
        """);

        sb.AppendLine("\nFEATURED STORY HEADLINES:");
        foreach (var (cat, list) in selectedByCategory)
        {
            foreach (var s in list)
            {
                var h = storyNarratives.GetValueOrDefault(s.Key)?.Headline ?? s.Headline;
                sb.AppendLine($"- [{cat}] {h}");
            }
        }

        sb.AppendLine("\nPERSONALITIES:");
        foreach (var p in personalities)
        {
            sb.AppendLine($"- name={p.Name} | category={p.PrimaryCategory} | mentions={p.MentionCount} | what={p.FallbackWhatHappened} | latest={p.FallbackWhereItWent}");
        }

        var raw = await CallGeminiRawAsync(
            auditId: isDaily ? "daily-recap-edition" : "weekly-recap-edition",
            auditTitle: $"{editionLabel} ({periodLabel})",
            prompt: sb.ToString(),
            apiKey: apiKey,
            model: model,
            useGoogleSearchGrounding: false,
            temperature: 0.35,
            ct: ct);

        if (string.IsNullOrWhiteSpace(raw)) return fallback;

        try
        {
            var cleaned = ExtractJsonObject(raw);
            if (string.IsNullOrWhiteSpace(cleaned)) return fallback;

            using var doc = JsonDocument.Parse(cleaned);
            var root = doc.RootElement;

            var title = GetStringProp(root, "title") ?? fallback.Title;
            var meta = GetStringProp(root, "metaDescription") ?? fallback.MetaDescription;
            var intro = GetStringProp(root, "editorialIntro") ?? fallback.EditorialIntro;

            var pMap = new Dictionary<string, SynthesizedPersonality>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("personalities", out var pEl) && pEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in pEl.EnumerateArray())
                {
                    var name = GetStringProp(el, "name");
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    pMap[name.ToLowerInvariant()] = new SynthesizedPersonality(
                        RoleOrTitle: GetStringProp(el, "roleOrTitle"),
                        WhatHappened: GetStringProp(el, "whatHappened"),
                        WhereItWent: GetStringProp(el, "whereItWent"),
                        ScriptSegment: GetStringProp(el, "scriptSegment"));
                }
            }

            return new EditionSynthesisResult(title, meta, intro, pMap);
        }
        catch
        {
            return fallback;
        }
    }

    private async Task<string?> CallGeminiRawAsync(
        string auditId,
        string auditTitle,
        string prompt,
        string apiKey,
        string model,
        bool useGoogleSearchGrounding,
        double temperature,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (auditLogger is not null)
            {
                await auditLogger.LogGeminiRequestAsync(
                    auditId,
                    auditTitle,
                    useGoogleSearchGrounding ? $"{model}+google_search" : model,
                    TrimToLength(prompt, 300),
                    prompt.Length,
                    temperature,
                    ct);
            }

            var endpoint = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent?key={apiKey}";
            object payload = useGoogleSearchGrounding
                ? new
                {
                    contents = new[] { new { parts = new[] { new { text = prompt } } } },
                    tools = new object[] { new { google_search = new { } } },
                    generationConfig = new { temperature }
                }
                : new
                {
                    contents = new[] { new { parts = new[] { new { text = prompt } } } },
                    generationConfig = new { temperature, responseMimeType = "application/json" }
                };

            using var client = httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(50);
            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await client.PostAsync(endpoint, content, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            sw.Stop();

            if (!resp.IsSuccessStatusCode)
            {
                if (auditLogger is not null)
                {
                    await auditLogger.LogGeminiErrorAsync(auditId, auditTitle, model, sw.ElapsedMilliseconds, (int)resp.StatusCode, resp.ReasonPhrase, TrimToLength(body, 500), null, ct);
                }
                return null;
            }

            using var doc = JsonDocument.Parse(body);
            var text = doc.RootElement
                .GetProperty("candidates")[0]
                .GetProperty("content")
                .GetProperty("parts")[0]
                .GetProperty("text")
                .GetString();

            if (!string.IsNullOrWhiteSpace(text) && auditLogger is not null)
            {
                await auditLogger.LogGeminiSuccessAsync(
                    auditId,
                    auditTitle,
                    useGoogleSearchGrounding ? $"{model}+google_search" : model,
                    sw.ElapsedMilliseconds,
                    1, 0, 0, 90,
                    TrimToLength(text, 200),
                    ct);
            }

            return text;
        }
        catch (Exception ex)
        {
            sw.Stop();
            logger.LogWarning(ex, "Gemini call failed for {AuditId} (grounding={Grounding}).", auditId, useGoogleSearchGrounding);
            if (auditLogger is not null)
            {
                await auditLogger.LogGeminiErrorAsync(auditId, auditTitle, model, sw.ElapsedMilliseconds, null, ex.Message, null, ex, ct);
            }
            return null;
        }
    }

    private static EditionSynthesisResult BuildDeterministicEditionSynthesis(
        string periodLabel,
        Dictionary<string, List<StoryCandidate>> selectedByCategory,
        List<PersonalityCandidate> personalities,
        bool isDaily = false)
    {
        var totalStories = selectedByCategory.Values.Sum(v => v.Count);
        var topCategories = string.Join(", ", selectedByCategory.Keys.Take(4));
        var continuingCount = selectedByCategory.Values.SelectMany(v => v).Count(s => s.IsMultiWeekThread);

        if (isDaily)
        {
            var dailyTitle = $"Nigeria Daily News Recap: {periodLabel}";
            var dailyMeta = TrimToLength(
                $"Today's Nigerian news digest ({periodLabel}): {totalStories} top developments across {topCategories}, plus {personalities.Count} key newsmakers.",
                155);
            var dailyIntro = totalStories > 0
                ? $"Today's News Stand NG Daily Recap ({periodLabel}) rounds up {totalStories} major developments across {topCategories}, including {continuingCount} developing multi-day threads, alongside {personalities.Count} key newsmakers shaping today's headlines."
                : $"Daily editorial recap for {periodLabel} compiled by the News Stand NG Editorial Desk.";

            return new EditionSynthesisResult(dailyTitle, dailyMeta, dailyIntro, []);
        }

        var title = $"Nigeria Weekly News Recap: {periodLabel}";
        var metaDesc = TrimToLength(
            $"Original weekly synthesis of {totalStories} major Nigerian & international story arcs across {topCategories} ({periodLabel}), plus {personalities.Count} prominent personalities.",
            155);

        var intro = totalStories > 0
            ? $"This week's News Stand NG editorial recap ({periodLabel}) tracks {totalStories} major stories across {topCategories}, including {continuingCount} developing multi-week threads traced back up to 14 days, alongside {personalities.Count} key personalities shaping the national conversation."
            : $"Weekly editorial recap for {periodLabel} compiled by the News Stand NG Editorial Desk.";

        return new EditionSynthesisResult(title, metaDesc, intro, []);
    }

    // ── Utilities & Mapping ──────────────────────────────────────────────────

    private static string? ExtractJsonObject(string raw)
    {
        var cleaned = raw.Trim();
        if (cleaned.StartsWith("```"))
        {
            cleaned = Regex.Replace(cleaned, @"^```(?:json)?\s*|\s*```$", "", RegexOptions.Singleline).Trim();
        }
        int start = cleaned.IndexOf('{');
        int end = cleaned.LastIndexOf('}');
        return start >= 0 && end > start ? cleaned[start..(end + 1)] : null;
    }

    private static string? GetStringProp(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String) return null;
        var val = prop.GetString();
        return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
    }

    private string EnsureUniqueStorySlug(string headline, HashSet<string> usedSlugs)
    {
        var baseSlug = slugService.GenerateSlug(headline, 110);
        if (string.IsNullOrWhiteSpace(baseSlug)) baseSlug = "story";
        var candidate = baseSlug;
        int suffix = 2;
        while (!usedSlugs.Add(candidate))
        {
            candidate = $"{baseSlug}-{suffix++}";
        }
        return candidate;
    }

    private static string ResolveItemSlug(WeeklyRecapItem item)
        => !string.IsNullOrWhiteSpace(item.Slug) ? item.Slug : item.Id;

    private static string BuildFullScript(
        string title,
        string intro,
        List<WeeklyRecapItem> items,
        List<WeeklyRecapPersonality> personalities,
        bool isDaily = false)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Welcome to News Stand NG. {title}.");
        sb.AppendLine(intro);
        sb.AppendLine();

        foreach (var grp in items.GroupBy(i => i.Category))
        {
            sb.AppendLine($"In {grp.Key}:");
            foreach (var item in grp.OrderBy(i => i.Rank))
            {
                sb.AppendLine(!string.IsNullOrWhiteSpace(item.ScriptSegment) ? item.ScriptSegment : $"{item.Headline}. {item.RecapSummary}");
            }
            sb.AppendLine();
        }

        if (personalities.Count > 0)
        {
            sb.AppendLine(isDaily ? "Key newsmakers today:" : "Personalities who shaped the week:");
            foreach (var p in personalities.OrderBy(x => x.Rank))
            {
                sb.AppendLine(!string.IsNullOrWhiteSpace(p.ScriptSegment) ? p.ScriptSegment : $"{p.Name}. {p.WhatHappened} {p.WhereItWent}");
            }
        }

        return sb.ToString().Trim();
    }

    private async Task<string> EnsureUniqueSlugAsync(string baseSlug, CancellationToken ct)
    {
        var candidate = baseSlug;
        int suffix = 2;
        while (await db.WeeklyRecaps.AsNoTracking().AnyAsync(r => r.Slug == candidate, ct))
        {
            candidate = $"{baseSlug}-{suffix++}";
        }
        return candidate;
    }

    private async Task NotifyIndexNowAsync(WeeklyRecap recap, CancellationToken ct)
    {
        if (indexNow is null) return;
        try
        {
            var siteUrl = (config["SiteUrl"] ?? config["Seo:SiteUrl"] ?? "https://newsstand.ng").TrimEnd('/');
            var urls = new List<string>
            {
                $"{siteUrl}/recap",
                $"{siteUrl}/recap/{recap.Slug}"
            };

            foreach (var item in recap.Items)
            {
                var s = ResolveItemSlug(item);
                if (!string.IsNullOrWhiteSpace(s))
                {
                    urls.Add($"{siteUrl}/recap/{recap.Slug}/{s}");
                }
            }

            await indexNow.EnqueueUrlsAsync(urls.Distinct(StringComparer.OrdinalIgnoreCase), ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to enqueue WeeklyRecap URLs to IndexNow.");
        }
    }

    private async Task<int> GetReviewWindowHoursAsync(CancellationToken ct)
    {
        if (systemSettings is not null)
        {
            var hours = await systemSettings.GetIntSettingAsync("Recap:ReviewWindowHours", DefaultReviewWindowHours, ct);
            if (hours is >= 0 and <= 72) return hours;
        }
        return DefaultReviewWindowHours;
    }

    private async Task<int> GetDailyReviewWindowHoursAsync(CancellationToken ct)
    {
        if (systemSettings is not null)
        {
            var hours = await systemSettings.GetIntSettingAsync("Recap:DailyReviewWindowHours", DefaultDailyReviewWindowHours, ct);
            if (hours is >= 0 and <= 24) return hours;
        }

        var cfg = config["Recap:DailyReviewWindowHours"] ?? config["Recap__DailyReviewWindowHours"];
        if (int.TryParse(cfg, out var parsed) && parsed is >= 0 and <= 24) return parsed;
        return DefaultDailyReviewWindowHours;
    }

    private async Task<string> GetDailyComicModeAsync(CancellationToken ct)
    {
        if (systemSettings is not null)
        {
            try
            {
                var dyn = await systemSettings.GetSettingAsync("Recap:DailyComicMode", null, ct);
                if (!string.IsNullOrWhiteSpace(dyn)) return RecapComicMode.Normalize(dyn);
            }
            catch { }
        }

        var cfg = config["Recap:DailyComicMode"] ?? config["Recap__DailyComicMode"] ?? Environment.GetEnvironmentVariable("RECAP_DAILY_COMIC_MODE");
        return RecapComicMode.Normalize(cfg);
    }

    private static string NormalizeStoredCadence(string? cadence) =>
        string.IsNullOrWhiteSpace(cadence) ? RecapCadence.Weekly : RecapCadence.Normalize(cadence);

    private async Task<string?> ResolveGeminiApiKeyAsync(CancellationToken ct)
    {
        if (systemSettings is not null)
        {
            try
            {
                var dyn = await systemSettings.GetSettingAsync("Gemini:ApiKey", null, ct);
                if (!string.IsNullOrWhiteSpace(dyn) && !dyn.Contains('•') && !dyn.Contains("***"))
                    return dyn.Trim().Trim('"', '\'');
            }
            catch { }
        }

        var key = config["Gemini:ApiKey"] ?? config["Gemini__ApiKey"] ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        return !string.IsNullOrWhiteSpace(key) && !key.Contains('•') && !key.Contains("***") ? key.Trim().Trim('"', '\'') : null;
    }

    private async Task<bool> IsRecapGeminiEnabledAsync(CancellationToken ct)
    {
        if (systemSettings is not null)
        {
            try
            {
                var dyn = await systemSettings.GetSettingAsync("Recap:GeminiEnabled", null, ct);
                if (!string.IsNullOrWhiteSpace(dyn) && bool.TryParse(dyn, out var parsed)) return parsed;
            }
            catch { }
        }

        var cfg = config["Recap:GeminiEnabled"] ?? config["Recap__GeminiEnabled"] ?? Environment.GetEnvironmentVariable("Recap__GeminiEnabled");
        if (!string.IsNullOrWhiteSpace(cfg) && bool.TryParse(cfg, out var enabled))
        {
            return enabled;
        }

        // Default to true whenever Gemini:ApiKey is configured
        return true;
    }

    private async Task<string> ResolveGeminiModelAsync(CancellationToken ct)
    {
        if (systemSettings is not null)
        {
            try
            {
                var dyn = await systemSettings.GetSettingAsync("Gemini:Model", null, ct);
                if (!string.IsNullOrWhiteSpace(dyn)) return dyn;
            }
            catch { }
        }

        return Environment.GetEnvironmentVariable("GEMINI_MODEL") ?? config["Gemini:Model"] ?? "gemini-2.0-flash";
    }

    private static string NormalizeCategoryBucket(string category)
    {
        var c = category.Trim();
        if (c.Equals("Politics", StringComparison.OrdinalIgnoreCase)) return "Politics";
        if (c.Equals("Business", StringComparison.OrdinalIgnoreCase) || c.Equals("Economy", StringComparison.OrdinalIgnoreCase) || c.Equals("Finance", StringComparison.OrdinalIgnoreCase)) return "Business";
        if (c.Equals("Entertainment", StringComparison.OrdinalIgnoreCase) || c.Equals("Lifestyle", StringComparison.OrdinalIgnoreCase)) return "Entertainment";
        if (c.Equals("International", StringComparison.OrdinalIgnoreCase) || c.Equals("World", StringComparison.OrdinalIgnoreCase)) return "International";
        return "Other";
    }

    private static string BuildCleanExcerpt(Article article)
    {
        var raw = !string.IsNullOrWhiteSpace(article.Excerpt)
            ? article.Excerpt
            : !string.IsNullOrWhiteSpace(article.Summary)
                ? article.Summary
                : article.Title;
        var clean = HtmlRegex().Replace(raw ?? string.Empty, " ");
        clean = WhitespaceRegex().Replace(clean, " ").Trim();
        return TrimToLength(clean, 280);
    }

    private static double CosineSimilarity(float[] a, float[] b)
    {
        int len = Math.Min(a.Length, b.Length);
        if (len == 0) return 0;
        double dot = 0, normA = 0, normB = 0;
        for (int i = 0; i < len; i++)
        {
            dot += a[i] * b[i];
            normA += a[i] * a[i];
            normB += b[i] * b[i];
        }
        return normA > 0 && normB > 0 ? dot / (Math.Sqrt(normA) * Math.Sqrt(normB)) : 0;
    }

    private static string TrimToLength(string? text, int maxLen)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return text.Length <= maxLen ? text : text[..(maxLen - 1)].TrimEnd() + "…";
    }

    private static List<WeeklyRecapItem> OrderRecapItems(IEnumerable<WeeklyRecapItem> items)
    {
        var categoryOrder = new[] { "Politics", "Business", "Entertainment", "International", "Other" };
        return items
            .OrderBy(i =>
            {
                int idx = Array.FindIndex(categoryOrder, c => c.Equals(i.Category, StringComparison.OrdinalIgnoreCase));
                return idx >= 0 ? idx : 99;
            })
            .ThenBy(i => i.Rank)
            .ToList();
    }

    private static RecapItemResponseDto MapItemToDto(WeeklyRecapItem i) => new(
        i.Id,
        ResolveItemSlug(i),
        i.Category,
        i.Rank,
        i.Headline,
        i.RecapSummary,
        string.IsNullOrWhiteSpace(i.StoryBody) ? i.RecapSummary : i.StoryBody,
        i.Keywords,
        i.NarrativeEngine,
        i.IsMultiWeekThread,
        i.ThreadStartedAtUtc,
        i.OriginContext,
        i.WeeklyDevelopment,
        i.CurrentOutcome,
        i.TimelineSteps,
        i.ScriptSegment,
        i.SourceCount,
        i.ArticleCount,
        i.PrevalenceScore,
        i.StoryClusterId,
        i.StoryClusterSlug,
        i.LeadArticleId,
        i.LeadArticleSlug,
        i.ImageUrl,
        i.ComicImageUrl,
        i.ComicPrompt,
        i.ComicCaption,
        i.ComicStatus,
        i.PublishedAtUtc);

    private static WeeklyRecapResponseDto MapToDto(WeeklyRecap recap, string? categoryFilter)
    {
        var itemsQuery = recap.Items.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(categoryFilter) && !categoryFilter.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            var normalizedFilter = NormalizeCategoryBucket(categoryFilter);
            itemsQuery = itemsQuery.Where(i => i.Category.Equals(normalizedFilter, StringComparison.OrdinalIgnoreCase)
                                            || i.Category.Equals(categoryFilter, StringComparison.OrdinalIgnoreCase));
        }

        var categoryOrder = new[] { "Politics", "Business", "Entertainment", "International", "Other" };
        var grouped = itemsQuery
            .GroupBy(i => i.Category, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g =>
            {
                int idx = Array.FindIndex(categoryOrder, c => c.Equals(g.Key, StringComparison.OrdinalIgnoreCase));
                return idx >= 0 ? idx : 99;
            })
            .Select(g => new RecapCategoryGroupDto(
                g.Key,
                g.OrderBy(i => i.Rank).Select(MapItemToDto).ToList()))
            .ToList();

        var personalities = recap.Personalities
            .OrderBy(p => p.Rank)
            .Select(p => new RecapPersonalityResponseDto(
                p.Id,
                p.TopicId,
                p.TopicSlug,
                p.Name,
                p.RoleOrTitle,
                p.PrimaryCategory,
                p.Rank,
                p.MentionCount,
                p.ClusterCount,
                p.WhatHappened,
                p.WhereItWent,
                p.ScriptSegment,
                p.ImageUrl,
                p.RelatedClusterIds))
            .ToList();

        return new WeeklyRecapResponseDto(
            recap.Id,
            recap.WeekKey,
            recap.Slug,
            recap.Title,
            recap.MetaDescription,
            recap.WeekStartUtc,
            recap.WeekEndUtc,
            recap.EditorialIntro,
            recap.EditorNote,
            recap.AuthorName,
            recap.AuthorRole,
            recap.ReviewedBy,
            recap.ReviewedAtUtc,
            recap.AutoPublishAtUtc,
            recap.IsAutoPublished,
            recap.ScriptText,
            recap.AudioUrl,
            recap.AudioDurationSeconds,
            recap.VideoUrl,
            recap.ThumbnailUrl,
            recap.MediaStatus,
            recap.Status,
            recap.GeneratedAtUtc,
            recap.PublishedAtUtc,
            recap.UpdatedAtUtc,
            grouped,
            personalities,
            NormalizeStoredCadence(recap.Cadence));
    }

    [GeneratedRegex(@"<.*?>")]
    private static partial Regex HtmlRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    // ── Internal Records ─────────────────────────────────────────────────────

    private sealed record StoryCandidate(
        string Key,
        string Category,
        string Headline,
        string FallbackSummary,
        string FallbackStoryBody,
        bool IsMultiWeekThread,
        DateTime ThreadStartedAtUtc,
        string? OriginContext,
        string WeeklyDevelopment,
        string CurrentOutcome,
        List<RecapTimelineStepDto> TimelineSteps,
        string FallbackScriptSegment,
        int SourceCount,
        int ArticleCount,
        double PrevalenceScore,
        string? StoryClusterId,
        string? StoryClusterSlug,
        string? LeadArticleId,
        string? LeadArticleSlug,
        string? ImageUrl,
        DateTime PublishedAtUtc,
        List<string> Sources,
        List<string> Keywords,
        string RichSourceContext);

    private sealed record PersonalityCandidate(
        string? TopicId,
        string? TopicSlug,
        string Name,
        string? RoleOrTitle,
        string PrimaryCategory,
        int MentionCount,
        int ClusterCount,
        string FallbackWhatHappened,
        string FallbackWhereItWent,
        string FallbackScriptSegment,
        string? ImageUrl,
        List<string> RelatedClusterIds);

    private sealed class PersonalityAccumulator(string? topicId, string? topicSlug, string name)
    {
        public string? TopicId { get; } = topicId;
        public string? TopicSlug { get; } = topicSlug;
        public string Name { get; } = name;
        public List<Article> Articles { get; } = [];
        public HashSet<string> ClusterIds { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Sources { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int Engagement { get; private set; }

        public void AddArticle(Article article, string? clusterId, int engagement)
        {
            if (Articles.Any(a => a.Id == article.Id)) return;
            Articles.Add(article);
            if (!string.IsNullOrWhiteSpace(clusterId)) ClusterIds.Add(clusterId);
            if (!string.IsNullOrWhiteSpace(article.Source)) Sources.Add(article.Source);
            Engagement += engagement;
        }
    }

    private sealed record SynthesizedStory(
        string? Headline,
        string? RecapSummary,
        string? StoryBody,
        string? OriginContext,
        string? WeeklyDevelopment,
        string? CurrentOutcome,
        string? ScriptSegment,
        string Engine);

    private sealed record SynthesizedPersonality(
        string? RoleOrTitle,
        string? WhatHappened,
        string? WhereItWent,
        string? ScriptSegment);

    private sealed record EditionSynthesisResult(
        string Title,
        string MetaDescription,
        string EditorialIntro,
        Dictionary<string, SynthesizedPersonality> PersonalitiesByName);
}
