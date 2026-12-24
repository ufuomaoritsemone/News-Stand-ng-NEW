using Microsoft.AspNetCore.OutputCaching;
using NewsApi.Models;

namespace NewsApi.Services;

/// <summary>
/// Scheduled Daily (Mon–Sat) &amp; Weekly (Sunday-only) Recap background service (WAT / UTC+1):
/// - Auto-publishes unreviewed PendingReview editions once AutoPublishAtUtc is reached.
/// - Monday–Saturday: drafts a Daily Recap at the configured WAT hour (default 18:00 WAT, 1h review window -> 19:00 WAT).
/// - Sunday (no Daily Recap): drafts the flagship Weekly Recap at the configured WAT hour (default 08:00 WAT, 4h review window -> 12:00 WAT).
/// - Ensures an initial published edition exists on startup if the database has no recaps yet.
/// </summary>
public sealed class RecapBackgroundService(
    IServiceScopeFactory scopeFactory,
    IOutputCacheStore cacheStore,
    ILogger<RecapBackgroundService> logger) : BackgroundService
{
    public const int DefaultDailyGenerateHourWat = 18;
    public const int DefaultWeeklyGenerateHourWat = 8;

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

    /// <summary>
    /// Pure scheduling rule (WAT):
    /// - Sunday: reserved exclusively for Weekly Recap (never returns Daily).
    /// - Monday–Saturday: Daily Recap once the configured WAT hour is reached (when enabled).
    /// </summary>
    public static string? EvaluateScheduledCadence(
        DateTime nowWat,
        bool dailyEnabled,
        int dailyGenerateHourWat = DefaultDailyGenerateHourWat,
        int weeklyGenerateHourWat = DefaultWeeklyGenerateHourWat)
    {
        if (nowWat.DayOfWeek == DayOfWeek.Sunday)
        {
            return nowWat.Hour >= weeklyGenerateHourWat ? RecapCadence.Weekly : null;
        }

        if (!dailyEnabled)
        {
            return null;
        }

        return nowWat.Hour >= dailyGenerateHourWat ? RecapCadence.Daily : null;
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
            var settings = scope.ServiceProvider.GetService<ISystemSettingsService>();

            // 1. Auto-publish any PendingReview edition whose review window has elapsed
            var publishedCount = await recapService.ProcessDueAutoPublishesAsync(ct);
            if (publishedCount > 0)
            {
                await cacheStore.EvictByTagAsync("recap", ct);
                logger.LogInformation("Auto-published {Count} due News Recap edition(s).", publishedCount);
            }

            var nowUtc = DateTime.UtcNow;
            var nowWat = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, WatTimeZone);

            var dailyEnabled = await ReadBoolSettingAsync(settings, "Recap:DailyEnabled", defaultValue: true, ct);
            var dailyHourWat = Math.Clamp(
                await ReadIntSettingAsync(settings, "Recap:DailyGenerateHourWat", DefaultDailyGenerateHourWat, ct),
                0, 23);
            var weeklyHourWat = Math.Clamp(
                await ReadIntSettingAsync(settings, "Recap:WeeklyGenerateHourWat", DefaultWeeklyGenerateHourWat, ct),
                0, 23);

            // 2. On startup, seed an initial published edition if none exists yet
            if (isStartup && !await recapService.HasAnyRecapAsync(ct))
            {
                var seedCadence = nowWat.DayOfWeek == DayOfWeek.Sunday || !dailyEnabled
                    ? RecapCadence.Weekly
                    : RecapCadence.Daily;
                var seedKey = RecapService.ComputePeriodKey(nowUtc, seedCadence);

                logger.LogInformation(
                    "No News Recap editions exist yet; generating initial published {Cadence} edition ({PeriodKey}).",
                    seedCadence, seedKey);

                await recapService.GenerateRecapAsync(new GenerateRecapRequest(
                    PublishImmediately: true,
                    Cadence: seedCadence), ct);
                await cacheStore.EvictByTagAsync("recap", ct);
                return;
            }

            // 3. Evaluate Mon–Sat Daily / Sunday-only Weekly schedule
            var scheduledCadence = EvaluateScheduledCadence(nowWat, dailyEnabled, dailyHourWat, weeklyHourWat);
            if (scheduledCadence is null) return;

            var periodKey = RecapService.ComputePeriodKey(nowUtc, scheduledCadence);
            if (await recapService.HasRecapForPeriodAsync(periodKey, ct)) return;

            logger.LogInformation(
                "{DayOfWeek} {Hour:D2}:00 WAT schedule triggered; generating {Cadence} Recap ({PeriodKey}).",
                nowWat.DayOfWeek, nowWat.Hour, scheduledCadence, periodKey);

            var created = await recapService.GenerateRecapAsync(new GenerateRecapRequest(
                PublishImmediately: false,
                Cadence: scheduledCadence), ct);

            if (created.Status == RecapStatus.Published)
            {
                await cacheStore.EvictByTagAsync("recap", ct);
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

    private static async Task<bool> ReadBoolSettingAsync(
        ISystemSettingsService? settings,
        string key,
        bool defaultValue,
        CancellationToken ct)
    {
        if (settings is null) return defaultValue;
        try
        {
            var raw = await settings.GetSettingAsync(key, null, ct);
            if (!string.IsNullOrWhiteSpace(raw) && bool.TryParse(raw, out var parsed))
            {
                return parsed;
            }
        }
        catch { }
        return defaultValue;
    }

    private static async Task<int> ReadIntSettingAsync(
        ISystemSettingsService? settings,
        string key,
        int defaultValue,
        CancellationToken ct)
    {
        if (settings is null) return defaultValue;
        try
        {
            return await settings.GetIntSettingAsync(key, defaultValue, ct);
        }
        catch
        {
            return defaultValue;
        }
    }
}
