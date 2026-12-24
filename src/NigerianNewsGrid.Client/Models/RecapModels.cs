namespace NigerianNewsGrid.Client.Models;

public record RecapTimelineStepDto(
    string DateLabel,
    string Summary,
    string? SourceName = null);

public record RecapItemDto(
    string Id,
    string Slug,
    string Category,
    int Rank,
    string Headline,
    string RecapSummary,
    string StoryBody,
    List<string> Keywords,
    string NarrativeEngine,
    bool IsMultiWeekThread,
    DateTime? ThreadStartedAtUtc,
    string? OriginContext,
    string? WeeklyDevelopment,
    string? CurrentOutcome,
    List<RecapTimelineStepDto> TimelineSteps,
    string ScriptSegment,
    int SourceCount,
    int ArticleCount,
    double PrevalenceScore,
    string? StoryClusterId,
    string? StoryClusterSlug,
    string? LeadArticleId,
    string? LeadArticleSlug,
    string? ImageUrl,
    DateTime PublishedAtUtc,
    string? ComicImageUrl = null,
    string? ComicPrompt = null,
    string? ComicCaption = null,
    string ComicStatus = "None")
{
    public string? DisplayImageUrl => !string.IsNullOrWhiteSpace(ComicImageUrl) ? ComicImageUrl : ImageUrl;
    public bool HasDisplayImage => !string.IsNullOrWhiteSpace(DisplayImageUrl);
    public bool HasComicCaption => !string.IsNullOrWhiteSpace(ComicCaption);
}

public record RecapCategoryGroupDto(
    string Category,
    List<RecapItemDto> Items);

public record RecapPersonalityDto(
    string Id,
    string? TopicId,
    string? TopicSlug,
    string Name,
    string? RoleOrTitle,
    string PrimaryCategory,
    int Rank,
    int MentionCount,
    int ClusterCount,
    string WhatHappened,
    string WhereItWent,
    string ScriptSegment,
    string? ImageUrl,
    List<string> RelatedClusterIds);

public record WeeklyRecapDto(
    string Id,
    string WeekKey,
    string Slug,
    string Title,
    string? MetaDescription,
    DateTime WeekStartUtc,
    DateTime WeekEndUtc,
    string EditorialIntro,
    string? EditorNote,
    string AuthorName,
    string? AuthorRole,
    string? ReviewedBy,
    DateTime? ReviewedAtUtc,
    DateTime? AutoPublishAtUtc,
    bool IsAutoPublished,
    string ScriptText,
    string? AudioUrl,
    int? AudioDurationSeconds,
    string? VideoUrl,
    string? ThumbnailUrl,
    string MediaStatus,
    string Status,
    DateTime GeneratedAtUtc,
    DateTime? PublishedAtUtc,
    DateTime UpdatedAtUtc,
    List<RecapCategoryGroupDto> Categories,
    List<RecapPersonalityDto> Personalities,
    string Cadence = "Weekly")
{
    public bool IsDaily => string.Equals(Cadence, "Daily", StringComparison.OrdinalIgnoreCase);
    public string CadenceBadge => IsDaily ? "DAILY RECAP" : "WEEKLY RECAP";
}

public record RecapEditionSummaryDto(
    string Id,
    string WeekKey,
    string Slug,
    string Title,
    string? MetaDescription,
    DateTime WeekStartUtc,
    DateTime WeekEndUtc,
    string AuthorName,
    string Status,
    string MediaStatus,
    bool IsAutoPublished,
    DateTime? AutoPublishAtUtc,
    DateTime? PublishedAtUtc,
    DateTime UpdatedAtUtc,
    int StoryCount,
    int PersonalityCount,
    string? ThumbnailUrl,
    string Cadence = "Weekly")
{
    public bool IsDaily => string.Equals(Cadence, "Daily", StringComparison.OrdinalIgnoreCase);
    public string CadenceShortLabel => IsDaily ? "DAILY" : "WEEKLY";
    public string ChipLabel => IsDaily ? $"Daily · {WeekKey}" : $"Weekly · {WeekKey}";
}

public record RecapEditionsPageDto(
    List<RecapEditionSummaryDto> Editions,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages);
