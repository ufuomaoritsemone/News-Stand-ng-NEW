using NigerianNewsGrid.Client.Models;

namespace NigerianNewGrid.Services;

/// <summary>
/// Composite persistence interface combining story storage, bookmarks, read history, and Weekly Recap offline cache.
/// Retained for backward compatibility across consumers while enabling narrower interface dependencies.
/// </summary>
public interface INewsPersistenceService : IStoryRepository, IBookmarkRepository, IReadHistoryRepository
{
    Task SaveLatestRecapAsync(WeeklyRecapDto recap, CancellationToken cancellationToken = default);
    Task<WeeklyRecapDto?> GetCachedLatestRecapAsync(CancellationToken cancellationToken = default);
}
