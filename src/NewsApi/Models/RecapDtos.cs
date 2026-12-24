namespace NewsApi.Models;

public record RecapTimelineStepDto(
    string DateLabel,
    string Summary,
    string? SourceName = null);

public record RecapItemResponseDto(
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
    string? ComicImageUrl,
    string? ComicPrompt,
    string? ComicCaption,
    string ComicStatus,
    DateTime PublishedAtUtc);

public record RecapCategoryGroupDto(
    string Category,
    List<RecapItemResponseDto> Items);

public record RecapPersonalityResponseDto(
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

public record WeeklyRecapResponseDto(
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
    List<RecapPersonalityResponseDto> Personalities,
    string Cadence = RecapCadence.Weekly);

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
    string Cadence = RecapCadence.Weekly);

public record RecapEditionsPageDto(
    List<RecapEditionSummaryDto> Editions,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages);

public record RecapSitemapStoryDto(
    string Slug,
    string Headline,
    string Category,
    DateTime PublishedAtUtc,
    string? ImageUrl,
    string? Caption);

public record RecapSitemapEntryDto(
    string Slug,
    string Title,
    DateTime PublishedAtUtc,
    DateTime UpdatedAtUtc,
    List<string> StorySlugs,
    string? ThumbnailUrl = null,
    List<RecapSitemapStoryDto>? Stories = null,
    string Cadence = RecapCadence.Weekly);

public record RecapStoryNavLinkDto(
    string Slug,
    string Headline,
    string Category);

public record RecapTopicLinkDto(
    string Slug,
    string Name);

public record RecapStoryDetailResponseDto(
    string EditionId,
    string EditionWeekKey,
    string EditionSlug,
    string EditionTitle,
    DateTime WeekStartUtc,
    DateTime WeekEndUtc,
    string AuthorName,
    string? AuthorRole,
    bool IsAutoPublished,
    DateTime? EditionPublishedAtUtc,
    DateTime EditionUpdatedAtUtc,
    RecapItemResponseDto Story,
    RecapStoryNavLinkDto? PreviousStory,
    RecapStoryNavLinkDto? NextStory,
    List<RecapTopicLinkDto>? RelatedTopics = null,
    string Cadence = RecapCadence.Weekly);

public record RecapBacklinkDto(
    string Slug,
    string Title,
    string WeekKey,
    DateTime WeekStartUtc,
    DateTime WeekEndUtc,
    string? StorySlug = null,
    string? StoryHeadline = null,
    string? StorySummary = null,
    string? StoryCategory = null,
    string? ComicImageUrl = null,
    string Cadence = RecapCadence.Weekly);

public record GenerateRecapRequest(
    DateTime? WeekEndUtc = null,
    bool ForceRegenerate = false,
    bool PublishImmediately = false,
    string? Cadence = null,
    bool AllowSundayDailyOverride = false);

public record UpdateRecapItemRequest(
    string Id,
    string Category,
    int Rank,
    string Headline,
    string RecapSummary,
    string? StoryBody,
    bool IsMultiWeekThread,
    string? OriginContext,
    string? WeeklyDevelopment,
    string? CurrentOutcome,
    string? ComicPrompt = null,
    string? ComicCaption = null,
    bool Remove = false);

public record GenerateComicRequest(
    string? CustomPrompt = null,
    string? ImageModel = null,
    bool ForceRegenerate = true);

public record GenerateAllComicsResponseDto(
    int GeneratedCount,
    int FailedCount,
    int SkippedCount);

public record UpdateRecapPersonalityRequest(
    string Id,
    int Rank,
    string Name,
    string? RoleOrTitle,
    string PrimaryCategory,
    string WhatHappened,
    string WhereItWent,
    bool Remove = false);

public record UpdateRecapDraftRequest(
    string? Title = null,
    string? MetaDescription = null,
    string? EditorialIntro = null,
    string? EditorNote = null,
    string? AuthorName = null,
    string? AuthorRole = null,
    List<UpdateRecapItemRequest>? Items = null,
    List<UpdateRecapPersonalityRequest>? Personalities = null);

public record PublishRecapRequest(
    string? ReviewedBy = null,
    string? AuthorName = null,
    string? AuthorRole = null,
    string? EditorNote = null);

public record UpdateRecapMediaRequest(
    string? AudioUrl = null,
    int? AudioDurationSeconds = null,
    string? VideoUrl = null,
    string? ThumbnailUrl = null,
    string? MediaStatus = null);
