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
    private const int DefaultReviewWindowHours = 12;
    private const int MaxStoriesPerCategory = 5;
    private const int MaxPersonalities = 8;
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

    public static string BuildDateRangeLabel(DateTime weekStartUtc, DateTime weekEndUtc)
    {
        var startWat = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(weekStartUtc, DateTimeKind.Utc), WatTimeZone);
        var endWat = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(weekEndUtc, DateTimeKind.Utc), WatTimeZone);

        return startWat.Month == endWat.Month && startWat.Year == endWat.Year
            ? $"{startWat.ToString("MMM", CultureInfo.InvariantCulture)} {startWat.Day}–{endWat.Day}, {endWat.Year}"
            : $"{startWat.ToString("MMM d", CultureInfo.InvariantCulture)} – {endWat.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}";
    }

    public async Task<WeeklyRecapResponseDto?> GetLatestRecapAsync(string? category = null, CancellationToken ct = default)
    {
        var recap = await db.WeeklyRecaps
            .AsNoTracking()
            .Include(r => r.Items)
            .Include(r => r.Personalities)
            .Where(r => r.Status == RecapStatus.Published)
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
            NextStory: next is null ? null : new RecapStoryNavLinkDto(ResolveItemSlug(next), next.Headline, next.Category));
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
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);

        var query = db.WeeklyRecaps.AsNoTracking().AsQueryable();
        if (!includeUnpublished)
        {
            query = query.Where(r => r.Status == RecapStatus.Published);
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
                    ?? r.Items.OrderBy(i => i.Rank).Select(i => i.ImageUrl).FirstOrDefault(u => u != null)))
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

        return recaps.Select(r => new RecapSitemapEntryDto(
            r.Slug,
            r.Title,
            r.PublishedAtUtc ?? r.GeneratedAtUtc,
            r.UpdatedAtUtc,
            OrderRecapItems(r.Items)
                .Select(ResolveItemSlug)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList())).ToList();
    }

    public async Task<List<RecapBacklinkDto>> GetBacklinksAsync(
        string? storyClusterSlug = null,
        string? topicSlug = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(storyClusterSlug) && string.IsNullOrWhiteSpace(topicSlug))
        {
            return [];
        }

        var query = db.WeeklyRecaps
            .AsNoTracking()
            .Where(r => r.Status == RecapStatus.Published);

        if (!string.IsNullOrWhiteSpace(storyClusterSlug))
        {
            var s = storyClusterSlug.Trim().ToLowerInvariant();
            query = query.Where(r => r.Items.Any(i => i.StoryClusterSlug != null && i.StoryClusterSlug.ToLower() == s));
        }
        else if (!string.IsNullOrWhiteSpace(topicSlug))
        {
            var t = topicSlug.Trim().ToLowerInvariant();
            query = query.Where(r => r.Personalities.Any(p => p.TopicSlug != null && p.TopicSlug.ToLower() == t));
        }

        return await query
            .OrderByDescending(r => r.WeekEndUtc)
            .Take(4)
            .Select(r => new RecapBacklinkDto(r.Slug, r.Title, r.WeekKey, r.WeekStartUtc, r.WeekEndUtc))
            .ToListAsync(ct);
    }

    public async Task<bool> HasRecapForWeekAsync(string weekKey, CancellationToken ct = default)
        => await db.WeeklyRecaps.AsNoTracking().AnyAsync(r => r.WeekKey == weekKey, ct);

    public async Task<bool> HasAnyRecapAsync(CancellationToken ct = default)
        => await db.WeeklyRecaps.AsNoTracking().AnyAsync(ct);

    public async Task<WeeklyRecapResponseDto> GenerateWeeklyRecapAsync(
        GenerateRecapRequest? request = null,
        CancellationToken ct = default)
    {
        var nowUtc = DateTime.UtcNow;
        var weekEndUtc = request?.WeekEndUtc.HasValue == true
            ? DateTime.SpecifyKind(request.WeekEndUtc.Value, DateTimeKind.Utc)
            : nowUtc;
        var weekStartUtc = weekEndUtc.AddDays(-7);
        var lookbackStartUtc = weekEndUtc.AddDays(-14);

        var weekKey = ComputeWeekKey(weekEndUtc);
        var existing = await db.WeeklyRecaps
            .Include(r => r.Items)
            .Include(r => r.Personalities)
            .FirstOrDefaultAsync(r => r.WeekKey == weekKey, ct);

        if (existing is not null && request?.ForceRegenerate != true)
        {
            return MapToDto(existing, null);
        }

        // ── Stage 1: Retrieval & 14-Day Thread Matching ───────────────────────
        var weekStartOffset = new DateTimeOffset(weekStartUtc, TimeSpan.Zero);
        var engagementByArticle = await db.UserEvents
            .AsNoTracking()
            .Where(e => e.OccurredAt >= weekStartOffset && e.ArticleId != null)
            .GroupBy(e => e.ArticleId!)
            .Select(g => new { ArticleId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ArticleId, x => x.Count, ct);

        var recentArticles = await db.Articles
            .AsNoTracking()
            .Include(a => a.Enrichment)
            .Include(a => a.ArticleTopics).ThenInclude(at => at.Topic)
            .Include(a => a.Embedding)
            .Where(a => a.PublishedAt >= lookbackStartUtc && a.PublishedAt <= weekEndUtc && !a.IsSponsored)
            .OrderByDescending(a => a.PublishedAt)
            .Take(800)
            .ToListAsync(ct);

        var currentWeekArticles = recentArticles.Where(a => a.PublishedAt >= weekStartUtc).ToList();
        var priorWeekArticles = recentArticles.Where(a => a.PublishedAt < weekStartUtc).ToList();

        var recentClusters = await db.StoryClusters
            .AsNoTracking()
            .Include(c => c.ClusterArticles)
            .Where(c => c.UpdatedAt >= weekStartUtc && c.CreatedAt <= weekEndUtc)
            .OrderByDescending(c => c.SourceCount)
            .ThenByDescending(c => c.ArticleCount)
            .Take(200)
            .ToListAsync(ct);

        var articlesById = recentArticles.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);

        var candidates = BuildStoryCandidates(
            recentClusters,
            currentWeekArticles,
            priorWeekArticles,
            articlesById,
            engagementByArticle,
            weekStartUtc,
            weekEndUtc);

        var selectedByCategory = SelectStoriesByCategory(candidates);

        // ── Stage 2: Prominent Personalities Extraction ───────────────────────
        var personalityCandidates = ExtractProminentPersonalities(
            currentWeekArticles,
            recentClusters,
            engagementByArticle);

        // ── Stage 3: Per-Story Gemini Storytelling + Edition Synthesis ────────
        var dateRangeLabel = BuildDateRangeLabel(weekStartUtc, weekEndUtc);
        var geminiEnabled = await IsRecapGeminiEnabledAsync(ct);
        var apiKey = geminiEnabled ? await ResolveGeminiApiKeyAsync(ct) : null;
        var model = await ResolveGeminiModelAsync(ct);

        var storyNarratives = await SynthesizeAllStoriesWithGeminiAsync(
            dateRangeLabel,
            selectedByCategory,
            apiKey,
            model,
            ct);

        var editionSynthesis = await SynthesizeEditionIntroAndPersonalitiesAsync(
            dateRangeLabel,
            selectedByCategory,
            storyNarratives,
            personalityCandidates,
            apiKey,
            model,
            ct);

        // ── Persist WeeklyRecap ───────────────────────────────────────────────
        var reviewWindowHours = await GetReviewWindowHoursAsync(ct);
        var autoPublishAtUtc = nowUtc.AddHours(reviewWindowHours);
        var slug = existing?.Slug ?? await EnsureUniqueSlugAsync(BuildRecapSlug(weekStartUtc, weekEndUtc), ct);

        WeeklyRecap recap;
        if (existing is not null)
        {
            db.WeeklyRecapItems.RemoveRange(existing.Items);
            db.WeeklyRecapPersonalities.RemoveRange(existing.Personalities);
            recap = existing;
        }
        else
        {
            recap = new WeeklyRecap
            {
                Id = Guid.NewGuid().ToString("N"),
                WeekKey = weekKey,
                Slug = slug
            };
            db.WeeklyRecaps.Add(recap);
        }

        recap.Title = TrimToLength(editionSynthesis.Title, 200);
        recap.MetaDescription = TrimToLength(editionSynthesis.MetaDescription, 320);
        recap.WeekStartUtc = weekStartUtc;
        recap.WeekEndUtc = weekEndUtc;
        recap.EditorialIntro = editionSynthesis.EditorialIntro;
        recap.AuthorName = string.IsNullOrWhiteSpace(recap.AuthorName) ? DefaultEditorialDeskAuthor : recap.AuthorName;
        recap.AuthorRole ??= "Editorial Team";
        recap.GeneratedAtUtc = nowUtc;
        recap.UpdatedAtUtc = nowUtc;
        recap.AutoPublishAtUtc = request?.PublishImmediately == true ? null : autoPublishAtUtc;
        recap.Status = request?.PublishImmediately == true ? RecapStatus.Published : RecapStatus.PendingReview;
        if (request?.PublishImmediately == true)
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

        // Auto-generate Newspaper Editorial Comics for the edition when enabled and Gemini key is configured
        if (comicService is not null && !string.IsNullOrWhiteSpace(apiKey) && await comicService.IsComicAutoGenerateEnabledAsync(ct))
        {
            using var comicThrottle = new SemaphoreSlim(2, 2);
            var comicTasks = items.Select(async item =>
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

        recap.ThumbnailUrl = items.Select(i => i.ComicImageUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u))
            ?? items.Select(i => i.ImageUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u));
        recap.ScriptText = BuildFullScript(recap.Title, recap.EditorialIntro, items, personalities);

        await db.SaveChangesAsync(ct);

        if (recap.Status == RecapStatus.Published)
        {
            await NotifyIndexNowAsync(recap, ct);
        }

        logger.LogInformation(
            "Generated WeeklyRecap {WeekKey} ({Slug}) with {ItemCount} stories ({GeminiCount} via Gemini) and {PersonalityCount} personalities. Status={Status}",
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

        var dateRangeLabel = BuildDateRangeLabel(recap.WeekStartUtc, recap.WeekEndUtc);
        var rewritten = await SynthesizeSingleStoryWithGeminiAsync(dateRangeLabel, candidate, apiKey, model, ct);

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

        recap.ScriptText = BuildFullScript(recap.Title, recap.EditorialIntro, recap.Items.ToList(), recap.Personalities.ToList());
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

        recap.ScriptText = BuildFullScript(recap.Title, recap.EditorialIntro, recap.Items.ToList(), recap.Personalities.ToList());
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
        List<Article> currentWeekArticles,
        List<Article> priorWeekArticles,
        Dictionary<string, Article> articlesById,
        Dictionary<string, int> engagementByArticle,
        DateTime weekStartUtc,
        DateTime weekEndUtc)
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

            var thisWeek = clusterArticles.Where(a => a.PublishedAt >= weekStartUtc).ToList();
            if (thisWeek.Count == 0) continue;

            foreach (var a in thisWeek) coveredArticleIds.Add(a.Id);

            var lead = thisWeek.First();
            var category = NormalizeCategoryBucket(
                thisWeek.GroupBy(a => a.Category ?? "General")
                    .OrderByDescending(g => g.Count())
                    .Select(g => g.Key)
                    .FirstOrDefault() ?? "General");

            var engagement = thisWeek.Sum(a => engagementByArticle.GetValueOrDefault(a.Id));
            var recencyHours = Math.Max(1.0, (weekEndUtc - (lead.PublishedAt ?? weekEndUtc)).TotalHours);
            var recencyBonus = Math.Max(0, 4.0 - (recencyHours / 48.0));
            var score = (cluster.SourceCount * 3.0) + (cluster.ArticleCount * 1.5) + (engagement * 0.25) + recencyBonus;

            var priorMatches = FindPriorWeekMatches(clusterArticles, priorWeekArticles, weekStartUtc);
            candidates.Add(CreateCandidate(
                key: $"cluster:{cluster.Id}",
                category: category,
                headline: cluster.Title,
                cluster: cluster,
                thisWeekArticles: thisWeek,
                priorMatches: priorMatches,
                score: score));
        }

        var unclustered = currentWeekArticles
            .Where(a => !coveredArticleIds.Contains(a.Id))
            .OrderByDescending(a => engagementByArticle.GetValueOrDefault(a.Id))
            .ThenByDescending(a => a.PublishedAt)
            .Take(80);

        foreach (var article in unclustered)
        {
            var category = NormalizeCategoryBucket(article.Category ?? "General");
            var engagement = engagementByArticle.GetValueOrDefault(article.Id);
            var recencyHours = Math.Max(1.0, (weekEndUtc - (article.PublishedAt ?? weekEndUtc)).TotalHours);
            var score = 2.0 + (engagement * 0.25) + Math.Max(0, 3.0 - (recencyHours / 48.0));

            var priorMatches = FindPriorWeekMatches([article], priorWeekArticles, weekStartUtc);
            candidates.Add(CreateCandidate(
                key: $"article:{article.Id}",
                category: category,
                headline: article.Title,
                cluster: null,
                thisWeekArticles: [article],
                priorMatches: priorMatches,
                score: score));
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
        List<Article> thisWeekArticles,
        List<Article> priorMatches,
        double score)
    {
        var lead = thisWeekArticles.First();
        var sources = thisWeekArticles
            .Select(a => a.Source)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var isMultiWeek = priorMatches.Count > 0;
        var threadStarted = isMultiWeek
            ? priorMatches.Min(a => a.PublishedAt ?? DateTime.UtcNow)
            : thisWeekArticles.Min(a => a.PublishedAt ?? DateTime.UtcNow);

        var enrichment = thisWeekArticles.Select(a => a.Enrichment).FirstOrDefault(e => e is not null);
        var fullSummary = enrichment?.FullSummary;

        var originContext = isMultiWeek
            ? $"This thread first emerged around {(priorMatches.First().PublishedAt ?? threadStarted):MMM d} when {priorMatches.First().Source} reported: {BuildCleanExcerpt(priorMatches.First())}"
            : null;

        var weeklyDev = !string.IsNullOrWhiteSpace(fullSummary?.ExecutiveOverview)
            ? fullSummary.ExecutiveOverview
            : !string.IsNullOrWhiteSpace(cluster?.Summary)
                ? cluster.Summary!
                : BuildCleanExcerpt(lead);

        var currentOutcome = !string.IsNullOrWhiteSpace(fullSummary?.OutlookOrNextSteps)
            ? fullSummary.OutlookOrNextSteps
            : $"Covered across {Math.Max(1, sources.Count)} {(sources.Count == 1 ? "outlet" : "outlets")} ({string.Join(", ", sources.Take(3))}), with developments continuing into the coming week.";

        var timeline = new List<RecapTimelineStepDto>();
        if (isMultiWeek)
        {
            var firstPrior = priorMatches.First();
            timeline.Add(new RecapTimelineStepDto(
                (firstPrior.PublishedAt ?? threadStarted).ToString("MMM d", CultureInfo.InvariantCulture),
                TrimToLength(firstPrior.Title, 180),
                firstPrior.Source));
        }

        foreach (var a in thisWeekArticles.OrderBy(x => x.PublishedAt).Take(3))
        {
            timeline.Add(new RecapTimelineStepDto(
                (a.PublishedAt ?? DateTime.UtcNow).ToString("MMM d", CultureInfo.InvariantCulture),
                TrimToLength(a.Title, 180),
                a.Source));
        }

        var recapSummary = isMultiWeek
            ? $"{originContext} This week: {weeklyDev}"
            : weeklyDev;

        var fallbackBodyParts = new List<string> { weeklyDev };
        if (!string.IsNullOrWhiteSpace(originContext)) fallbackBodyParts.Add(originContext);
        if (fullSummary?.ContextAndBackground is { Count: > 0 })
        {
            fallbackBodyParts.Add(string.Join(" ", fullSummary.ContextAndBackground.Take(2)));
        }
        fallbackBodyParts.Add(currentOutcome);
        var fallbackStoryBody = string.Join("\n\n", fallbackBodyParts.Where(p => !string.IsNullOrWhiteSpace(p)));

        var keywords = ExtractStoryKeywords(thisWeekArticles.Concat(priorMatches), category, headline);
        var richSourceContext = BuildRichSourceContext(thisWeekArticles, priorMatches);

        return new StoryCandidate(
            Key: key,
            Category: category,
            Headline: headline,
            FallbackSummary: TrimToLength(recapSummary, 900),
            FallbackStoryBody: fallbackStoryBody,
            IsMultiWeekThread: isMultiWeek,
            ThreadStartedAtUtc: threadStarted,
            OriginContext: originContext,
            WeeklyDevelopment: TrimToLength(weeklyDev, 600),
            CurrentOutcome: TrimToLength(currentOutcome, 500),
            TimelineSteps: timeline,
            FallbackScriptSegment: TrimToLength($"{headline}. {recapSummary} {currentOutcome}", 900),
            SourceCount: cluster?.SourceCount ?? Math.Max(1, sources.Count),
            ArticleCount: cluster?.ArticleCount ?? thisWeekArticles.Count,
            PrevalenceScore: score,
            StoryClusterId: cluster?.Id,
            StoryClusterSlug: cluster?.Slug,
            LeadArticleId: lead.Id,
            LeadArticleSlug: lead.Slug,
            ImageUrl: cluster?.ImageUrl ?? thisWeekArticles.Select(a => a.ImageUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u)),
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

    private static string BuildRichSourceContext(List<Article> thisWeekArticles, List<Article> priorMatches)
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

        foreach (var a in thisWeekArticles.Take(4)) AppendArticle(a, "THIS WEEK");
        foreach (var p in priorMatches.Take(2)) AppendArticle(p, "PRIOR WEEK (14-DAY LOOKBACK)");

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

    // ── Stage 2 Helpers: Prominent Personalities ─────────────────────────────

    private List<PersonalityCandidate> ExtractProminentPersonalities(
        List<Article> currentWeekArticles,
        List<StoryCluster> clusters,
        Dictionary<string, int> engagementByArticle)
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

        foreach (var article in currentWeekArticles)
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

        if (grouped.Count < 5)
        {
            foreach (var article in currentWeekArticles)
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
            .Take(MaxPersonalities)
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
        string dateRangeLabel,
        Dictionary<string, List<StoryCandidate>> selectedByCategory,
        string? apiKey,
        string model,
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
                var story = await SynthesizeSingleStoryWithGeminiAsync(dateRangeLabel, candidate, apiKey, model, ct);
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
        string dateRangeLabel,
        StoryCandidate candidate,
        string? apiKey,
        string model,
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

        var prompt = BuildPerStoryPrompt(dateRangeLabel, candidate);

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

    private static string BuildPerStoryPrompt(string dateRangeLabel, StoryCandidate c)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are a senior magazine feature editor at News Stand NG writing an original Weekly News Recap story.");
        sb.AppendLine($"Edition Week: {dateRangeLabel} | Category: {c.Category} | Multi-Week Thread: {c.IsMultiWeekThread}");
        sb.AppendLine($"STRICT TOPICAL KEYWORDS: {string.Join(", ", c.Keywords)}");
        sb.AppendLine();
        sb.AppendLine("EDITORIAL & GROUNDING RULES:");
        sb.AppendLine("1. Craft a UNIQUE, compelling, original storytelling headline (60-95 chars). NEVER copy-paste any publisher's headline verbatim.");
        sb.AppendLine("2. Write a rich, original magazine-style narrative `storyBody` of 3 to 4 paragraphs (~200-300 words total, paragraphs separated by \\n\\n):");
        sb.AppendLine("   - Paragraph 1: Engaging narrative hook & what shifted this week.");
        sb.AppendLine("   - Paragraph 2: Deeper context & 14-day backstory (how the story developed across outlets).");
        sb.AppendLine("   - Paragraph 3: Human, economic, or national stakes for Nigerians, with natural inline attribution to the reporting outlets.");
        sb.AppendLine("   - Paragraph 4: Where it stands now and what to watch next.");
        sb.AppendLine("3. You may use Google Search grounding to verify facts and strengthen context ONLY while strictly adhering to the STRICT TOPICAL KEYWORDS above.");
        sb.AppendLine("4. NEVER plagiarize or copy sentences verbatim from the source reporting. NEVER fabricate quotes or unverified statistics.");
        sb.AppendLine();
        sb.AppendLine("Return ONLY valid JSON (no markdown fences) matching this exact schema:");
        sb.AppendLine("""
        {
          "headline": "Unique original storytelling headline",
          "recapSummary": "Crisp 2-sentence executive deck/teaser for cards",
          "storyBody": "Paragraph 1...\n\nParagraph 2...\n\nParagraph 3...\n\nParagraph 4...",
          "originContext": "1 sentence on how this story started (or null if single-week)",
          "weeklyDevelopment": "1-2 sentences on the key development this week",
          "currentOutcome": "1 sentence on where things stand now",
          "scriptSegment": "Conversational 3-4 sentence broadcast narration script"
        }
        """);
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
        string dateRangeLabel,
        Dictionary<string, List<StoryCandidate>> selectedByCategory,
        Dictionary<string, SynthesizedStory> storyNarratives,
        List<PersonalityCandidate> personalities,
        string? apiKey,
        string model,
        CancellationToken ct)
    {
        var fallback = BuildDeterministicEditionSynthesis(dateRangeLabel, selectedByCategory, personalities);
        if (string.IsNullOrWhiteSpace(apiKey) || (selectedByCategory.Count == 0 && personalities.Count == 0))
        {
            return fallback;
        }

        var sb = new StringBuilder();
        sb.AppendLine("You are the senior editor at News Stand NG writing the Weekly News Recap edition intro and Prominent Personalities spotlights.");
        sb.AppendLine($"Edition Week: {dateRangeLabel}");
        sb.AppendLine("Return ONLY valid JSON matching this schema:");
        sb.AppendLine("""
        {
          "title": "SEO title <= 60 chars",
          "metaDescription": "120-155 char SEO meta description",
          "editorialIntro": "2-3 sentence original editorial intro weaving the week's biggest themes",
          "personalities": [
            {
              "name": "exact input name",
              "roleOrTitle": "concise public role/title",
              "whatHappened": "1-2 sentences on why they shaped the news this week",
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
            auditId: "weekly-recap-edition",
            auditTitle: $"Weekly Recap Edition ({dateRangeLabel})",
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
        string dateRangeLabel,
        Dictionary<string, List<StoryCandidate>> selectedByCategory,
        List<PersonalityCandidate> personalities)
    {
        var totalStories = selectedByCategory.Values.Sum(v => v.Count);
        var topCategories = string.Join(", ", selectedByCategory.Keys.Take(4));
        var multiWeekCount = selectedByCategory.Values.SelectMany(v => v).Count(s => s.IsMultiWeekThread);

        var title = $"Nigeria Weekly News Recap: {dateRangeLabel}";
        var metaDesc = TrimToLength(
            $"Original weekly synthesis of {totalStories} major Nigerian & international story arcs across {topCategories} ({dateRangeLabel}), plus {personalities.Count} prominent personalities.",
            155);

        var intro = totalStories > 0
            ? $"This week's News Stand NG editorial recap ({dateRangeLabel}) tracks {totalStories} major stories across {topCategories}, including {multiWeekCount} developing multi-week threads traced back up to 14 days, alongside {personalities.Count} key personalities shaping the national conversation."
            : $"Weekly editorial recap for {dateRangeLabel} compiled by the News Stand NG Editorial Desk.";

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
        List<WeeklyRecapPersonality> personalities)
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
            sb.AppendLine("Personalities who shaped the week:");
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
            if (hours is >= 1 and <= 72) return hours;
        }
        return DefaultReviewWindowHours;
    }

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
            personalities);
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
