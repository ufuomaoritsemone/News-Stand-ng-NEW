using Microsoft.AspNetCore.OutputCaching;

namespace NewsApi.Services;

/// <summary>
/// Scheduled weekly background service (WAT / UTC+1):
/// - Auto-generates a PendingReview WeeklyRecap draft every Sunday at 6:00 PM WAT.
/// - Auto-publishes unreviewed PendingReview editions once AutoPublishAtUtc is reached (default Monday 6:00 AM WAT).
/// - Ensures an initial published edition exists on startup if the database has no recaps yet.
/// </summary>
public sealed class RecapBackgroundService(
    IServiceScopeFactory scopeFactory,
    IOutputCacheStore cacheStore,
    ILogger<RecapBackgroundService> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(15);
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

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Brief startup delay so DbInitializer & initial ingestion finish cleanly
        try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); }
        catch (OperationCanceledException) { return; }

        await RunCycleAsync(isStartup: true, stoppingToken);

        using var timer = new PeriodicTimer(PollInterval);
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RunCycleAsync(isStartup: false, stoppingToken);
        }
    }

    private async Task RunCycleAsync(bool isStartup, CancellationToken ct)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var recapService = scope.ServiceProvider.GetRequiredService<IRecapService>();

            // 1. Auto-publish any PendingReview edition whose 12-hour review window has elapsed
            var publishedCount = await recapService.ProcessDueAutoPublishesAsync(ct);
            if (publishedCount > 0)
            {
                await cacheStore.EvictByTagAsync("recap", ct);
                logger.LogInformation("Auto-published {Count} due WeeklyRecap edition(s).", publishedCount);
            }

            var nowUtc = DateTime.UtcNow;
            var nowWat = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, WatTimeZone);
            var currentWeekKey = RecapService.ComputeWeekKey(nowUtc);

            // 2. On startup, seed an initial published edition if none exists yet
            if (isStartup && !await recapService.HasAnyRecapAsync(ct))
            {
                logger.LogInformation("No WeeklyRecap editions exist yet; generating initial published edition ({WeekKey}).", currentWeekKey);
                await recapService.GenerateWeeklyRecapAsync(new Models.GenerateRecapRequest(PublishImmediately: true), ct);
                await cacheStore.EvictByTagAsync("recap", ct);
                return;
            }

            // 3. Weekly schedule: Sunday at or after 18:00 WAT -> generate PendingReview draft (auto-publishes Monday 06:00 WAT)
            if (nowWat.DayOfWeek == DayOfWeek.Sunday && nowWat.Hour >= 18)
            {
                if (!await recapService.HasRecapForWeekAsync(currentWeekKey, ct))
                {
                    logger.LogInformation("Sunday 6:00 PM WAT schedule triggered; generating PendingReview WeeklyRecap ({WeekKey}).", currentWeekKey);
                    await recapService.GenerateWeeklyRecapAsync(new Models.GenerateRecapRequest(PublishImmediately: false), ct);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Graceful shutdown
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error during RecapBackgroundService cycle.");
        }
    }
}
