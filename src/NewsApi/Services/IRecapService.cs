using NewsApi.Models;

namespace NewsApi.Services;

public interface IRecapService
{
    Task<WeeklyRecapResponseDto?> GetLatestRecapAsync(string? category = null, string? cadence = null, CancellationToken ct = default);
    Task<WeeklyRecapResponseDto?> GetRecapBySlugAsync(string slug, string? category = null, CancellationToken ct = default);
    Task<RecapStoryDetailResponseDto?> GetRecapStoryBySlugAsync(string editionSlug, string storySlug, CancellationToken ct = default);
    Task<RecapEditionsPageDto> GetRecapEditionsAsync(int page = 1, int pageSize = 12, bool includeUnpublished = false, string? cadence = null, CancellationToken ct = default);
    Task<WeeklyRecapResponseDto?> GetRecapByIdAdminAsync(string id, CancellationToken ct = default);
    Task<List<RecapSitemapEntryDto>> GetSitemapEntriesAsync(CancellationToken ct = default);
    Task<List<RecapBacklinkDto>> GetBacklinksAsync(string? storyClusterSlug = null, string? topicSlug = null, string? articleSlug = null, CancellationToken ct = default);

    Task<WeeklyRecapResponseDto> GenerateRecapAsync(GenerateRecapRequest? request = null, CancellationToken ct = default);
    Task<WeeklyRecapResponseDto> GenerateWeeklyRecapAsync(GenerateRecapRequest? request = null, CancellationToken ct = default);
    Task<WeeklyRecapResponseDto?> UpdateRecapDraftAsync(string id, UpdateRecapDraftRequest request, CancellationToken ct = default);
    Task<RecapItemResponseDto?> RewriteStoryWithGeminiAsync(string recapId, string itemId, CancellationToken ct = default);
    Task<RecapItemResponseDto?> GenerateStoryComicAsync(string recapId, string itemId, GenerateComicRequest? request = null, CancellationToken ct = default);
    Task<GenerateAllComicsResponseDto?> GenerateAllEditionComicsAsync(string recapId, bool forceRegenerate = false, string? imageModelOverride = null, CancellationToken ct = default);
    Task<WeeklyRecapResponseDto?> PublishRecapAsync(string id, PublishRecapRequest? request = null, bool isAutoPublish = false, CancellationToken ct = default);
    Task<WeeklyRecapResponseDto?> UpdateRecapMediaAsync(string id, UpdateRecapMediaRequest request, CancellationToken ct = default);
    Task<int> ProcessDueAutoPublishesAsync(CancellationToken ct = default);
    Task<bool> HasRecapForPeriodAsync(string periodKey, CancellationToken ct = default);
    Task<bool> HasRecapForWeekAsync(string weekKey, CancellationToken ct = default);
    Task<bool> HasAnyRecapAsync(CancellationToken ct = default);
}
