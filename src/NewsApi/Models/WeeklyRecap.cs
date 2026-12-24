using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;

namespace NewsApi.Models;

public static class RecapStatus
{
    public const string Draft = "Draft";
    public const string PendingReview = "PendingReview";
    public const string Published = "Published";
    public const string Archived = "Archived";
}

public static class RecapMediaStatus
{
    public const string None = "None";
    public const string Queued = "Queued";
    public const string Processing = "Processing";
    public const string Ready = "Ready";
    public const string Failed = "Failed";
}

public static class RecapNarrativeEngine
{
    public const string GeminiGrounded = "Gemini-Grounded";
    public const string Gemini = "Gemini";
    public const string ExtractiveFallback = "Extractive-Fallback";
}

public static class RecapCadence
{
    public const string Daily = "Daily";
    public const string Weekly = "Weekly";

    public static string Normalize(string? value) =>
        string.Equals(value?.Trim(), Daily, StringComparison.OrdinalIgnoreCase)
            ? Daily
            : Weekly;

    public static string? NormalizeFilter(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (trimmed.Equals("All", StringComparison.OrdinalIgnoreCase)) return null;
        if (trimmed.Equals(Daily, StringComparison.OrdinalIgnoreCase)) return Daily;
        if (trimmed.Equals(Weekly, StringComparison.OrdinalIgnoreCase)) return Weekly;
        return null;
    }
}

public static class RecapComicMode
{
    public const string LeadOnly = "LeadOnly";
    public const string All = "All";
    public const string None = "None";

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return LeadOnly;
        var trimmed = value.Trim();
        if (trimmed.Equals(All, StringComparison.OrdinalIgnoreCase)) return All;
        if (trimmed.Equals(None, StringComparison.OrdinalIgnoreCase)) return None;
        return LeadOnly;
    }
}

public static class RecapComicStatus
{
    public const string None = "None";
    public const string Generating = "Generating";
    public const string Ready = "Ready";
    public const string Failed = "Failed";
}

/// <summary>
/// Editorial News Recap edition ("Daily" Mon–Sat digest or "Weekly" Sunday flagship synthesis)
/// combining multi-source story continuity and prominent personalities, with human-in-the-loop review
/// and future-ready audio/video fields.
/// </summary>
public class WeeklyRecap
{
    [Key]
    [MaxLength(64)]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Edition cadence: "Daily" (Mon–Sat) or "Weekly" (Sunday flagship).</summary>
    [Required]
    [MaxLength(20)]
    public string Cadence { get; set; } = RecapCadence.Weekly;

    /// <summary>Unique period key ("2026-W50" for Weekly; "2026-12-24" for Daily) used for deduplication and lookups.</summary>
    [Required]
    [MaxLength(20)]
    public string WeekKey { get; set; } = string.Empty;

    /// <summary>Immutable keyword-rich canonical URL slug (e.g. "nigeria-news-recap-dec-7-13-2026" or "nigeria-daily-news-recap-dec-24-2026").</summary>
    [Required]
    [MaxLength(160)]
    public string Slug { get; set; } = string.Empty;

    [Required]
    [MaxLength(200)]
    public string Title { get; set; } = string.Empty;

    [MaxLength(320)]
    public string? MetaDescription { get; set; }

    public DateTime WeekStartUtc { get; set; }
    public DateTime WeekEndUtc { get; set; }

    public string EditorialIntro { get; set; } = string.Empty;

    [MaxLength(1000)]
    public string? EditorNote { get; set; }

    [Required]
    [MaxLength(120)]
    public string AuthorName { get; set; } = "News Stand NG Editorial Desk";

    [MaxLength(120)]
    public string? AuthorRole { get; set; } = "Editorial Team";

    [MaxLength(120)]
    public string? ReviewedBy { get; set; }

    public DateTime? ReviewedAtUtc { get; set; }

    /// <summary>Scheduled UTC time when an unreviewed PendingReview draft auto-publishes (default Monday 6:00 AM WAT).</summary>
    public DateTime? AutoPublishAtUtc { get; set; }

    public bool IsAutoPublished { get; set; }

    /// <summary>Full narration-ready script for future AI audio/video synthesis.</summary>
    public string ScriptText { get; set; } = string.Empty;

    [MaxLength(500)]
    public string? AudioUrl { get; set; }

    public int? AudioDurationSeconds { get; set; }

    [MaxLength(500)]
    public string? VideoUrl { get; set; }

    [MaxLength(500)]
    public string? ThumbnailUrl { get; set; }

    [Required]
    [MaxLength(30)]
    public string MediaStatus { get; set; } = RecapMediaStatus.None;

    [Required]
    [MaxLength(30)]
    public string Status { get; set; } = RecapStatus.PendingReview;

    public DateTime GeneratedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? PublishedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public ICollection<WeeklyRecapItem> Items { get; set; } = [];
    public ICollection<WeeklyRecapPersonality> Personalities { get; set; } = [];
}

/// <summary>
/// A story arc featured within a WeeklyRecap edition, tracing up to 14 days of continuity.
/// </summary>
public class WeeklyRecapItem
{
    [Key]
    [MaxLength(64)]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    [Required]
    [MaxLength(64)]
    public string WeeklyRecapId { get; set; } = string.Empty;

    public WeeklyRecap? WeeklyRecap { get; set; }

    [Required]
    [MaxLength(60)]
    public string Category { get; set; } = "General";

    public int Rank { get; set; }

    [Required]
    [MaxLength(300)]
    public string Headline { get; set; } = string.Empty;

    /// <summary>Canonical URL slug for /recap/{edition-slug}/{story-slug}.</summary>
    [MaxLength(160)]
    public string Slug { get; set; } = string.Empty;

    public string RecapSummary { get; set; } = string.Empty;

    /// <summary>Original 3–4 paragraph (~200–300 word) magazine-style storytelling narrative body.</summary>
    public string StoryBody { get; set; } = string.Empty;

    /// <summary>Serialized JSON array of topical keywords used to anchor Gemini Search grounding.</summary>
    public string KeywordsJson { get; set; } = "[]";

    /// <summary>Engine used to craft this story ("Gemini-Grounded", "Gemini", or "Extractive-Fallback").</summary>
    [MaxLength(40)]
    public string NarrativeEngine { get; set; } = RecapNarrativeEngine.ExtractiveFallback;

    public bool IsMultiWeekThread { get; set; }

    public DateTime? ThreadStartedAtUtc { get; set; }

    public string? OriginContext { get; set; }
    public string? WeeklyDevelopment { get; set; }
    public string? CurrentOutcome { get; set; }

    /// <summary>Serialized JSON array of RecapTimelineStepDto.</summary>
    public string TimelineStepsJson { get; set; } = "[]";

    public string ScriptSegment { get; set; } = string.Empty;

    public int SourceCount { get; set; }
    public int ArticleCount { get; set; }
    public double PrevalenceScore { get; set; }

    [MaxLength(64)]
    public string? StoryClusterId { get; set; }

    [MaxLength(160)]
    public string? StoryClusterSlug { get; set; }

    [MaxLength(64)]
    public string? LeadArticleId { get; set; }

    [MaxLength(160)]
    public string? LeadArticleSlug { get; set; }

    [MaxLength(500)]
    public string? ImageUrl { get; set; }

    /// <summary>Relative or absolute URL to the generated 16:9 Newspaper Editorial Comic WebP.</summary>
    [MaxLength(500)]
    public string? ComicImageUrl { get; set; }

    /// <summary>Editable art-direction prompt used to generate the editorial cartoon.</summary>
    public string? ComicPrompt { get; set; }

    /// <summary>Editorial cartoon caption displayed beneath the comic in HTML and used for SEO alt/caption.</summary>
    [MaxLength(300)]
    public string? ComicCaption { get; set; }

    /// <summary>Generation status: None | Generating | Ready | Failed.</summary>
    [MaxLength(30)]
    public string ComicStatus { get; set; } = RecapComicStatus.None;

    public DateTime PublishedAtUtc { get; set; } = DateTime.UtcNow;

    [NotMapped]
    public List<RecapTimelineStepDto> TimelineSteps
    {
        get
        {
            if (string.IsNullOrWhiteSpace(TimelineStepsJson)) return [];
            try { return JsonSerializer.Deserialize<List<RecapTimelineStepDto>>(TimelineStepsJson) ?? []; }
            catch { return []; }
        }
        set => TimelineStepsJson = JsonSerializer.Serialize(value ?? []);
    }

    [NotMapped]
    public List<string> Keywords
    {
        get
        {
            if (string.IsNullOrWhiteSpace(KeywordsJson)) return [];
            try { return JsonSerializer.Deserialize<List<string>>(KeywordsJson) ?? []; }
            catch { return []; }
        }
        set => KeywordsJson = JsonSerializer.Serialize(value ?? []);
    }
}

/// <summary>
/// A prominent personality featured in a WeeklyRecap edition ("What Happened & Where It Went").
/// </summary>
public class WeeklyRecapPersonality
{
    [Key]
    [MaxLength(64)]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    [Required]
    [MaxLength(64)]
    public string WeeklyRecapId { get; set; } = string.Empty;

    public WeeklyRecap? WeeklyRecap { get; set; }

    [MaxLength(64)]
    public string? TopicId { get; set; }

    [MaxLength(120)]
    public string? TopicSlug { get; set; }

    [Required]
    [MaxLength(150)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(160)]
    public string? RoleOrTitle { get; set; }

    [MaxLength(60)]
    public string PrimaryCategory { get; set; } = "Politics";

    public int Rank { get; set; }
    public int MentionCount { get; set; }
    public int ClusterCount { get; set; }

    public string WhatHappened { get; set; } = string.Empty;
    public string WhereItWent { get; set; } = string.Empty;
    public string ScriptSegment { get; set; } = string.Empty;

    [MaxLength(500)]
    public string? ImageUrl { get; set; }

    /// <summary>Serialized JSON array of related StoryCluster IDs.</summary>
    public string RelatedClusterIdsJson { get; set; } = "[]";

    [NotMapped]
    public List<string> RelatedClusterIds
    {
        get
        {
            if (string.IsNullOrWhiteSpace(RelatedClusterIdsJson)) return [];
            try { return JsonSerializer.Deserialize<List<string>>(RelatedClusterIdsJson) ?? []; }
            catch { return []; }
        }
        set => RelatedClusterIdsJson = JsonSerializer.Serialize(value ?? []);
    }
}
