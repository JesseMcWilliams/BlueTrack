using BlueTrack.Api.Data;

namespace BlueTrack.Api.DataFeeds;

/// <summary>
/// D-181: runs every enabled data feed once a day at web.app_config's
/// DataFeedRunTime (default 04:00, after the 02:00 Import+Load and 03:00
/// audit-purge Agent jobs), and at that time purges run history older than
/// DataFeedRunRetentionDays. D-435: a feed with its own times and days runs
/// at those instead. Same shape as AdAccountDiscoveryBackgroundService
/// -- a Singleton with a Task.Delay loop and its own DI scope -- except that
/// it wakes every few minutes and re-reads the run time, so a change on the
/// Global Application Configuration page applies without an app restart.
/// </summary>
public sealed class DataFeedBackgroundService(
    IServiceScopeFactory scopeFactory,
    DataFeedRunner runner,
    TimeProvider timeProvider,
    ILogger<DataFeedBackgroundService> logger) : BackgroundService
{
    /// <summary>D-435: the feeds (in run order) whose schedule fell due after <paramref name="after"/>, up to <paramref name="upTo"/>.</summary>
    public static IReadOnlyList<int> DueFeedKeys(IEnumerable<Models.FeedScheduleRow> enabledFeeds, string? defaultRunTime, DateTime after, DateTime upTo) =>
        enabledFeeds
            .Where(f => FeedSchedule.FeedFellDue(after, upTo, FeedSchedule.EffectiveTimes(f.ScheduleTimes, defaultRunTime), FeedSchedule.TryParseDays(f.ScheduleDays)))
            .Select(f => f.DataFeedKey)
            .ToList();

    private static readonly TimeSpan WakeInterval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastWake = timeProvider.GetLocalNow().DateTime;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(WakeInterval, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return; // Shutdown.
            }

            var now = timeProvider.GetLocalNow().DateTime;
            try
            {
                using var scope = scopeFactory.CreateScope();
                var config = await scope.ServiceProvider.GetRequiredService<AppConfigRepository>().GetAsync();
                var repository = scope.ServiceProvider.GetRequiredService<DataFeedRepository>();

                // D-435: each enabled feed runs at its own times on its own days,
                // or at DataFeedRunTime when it has none. The due feeds run together,
                // in run order; this loop waits for them, so a time that passes
                // meanwhile falls in the next window and is queued, not missed.
                var due = DueFeedKeys(await repository.GetEnabledSchedulesAsync(), config.DataFeedRunTime, lastWake, now);
                if (due.Count > 0)
                {
                    logger.LogInformation("Starting the scheduled run of {Count} data feed(s).", due.Count);
                    await runner.RunScheduledAsync(due, stoppingToken);
                    logger.LogInformation("Scheduled data feed run finished.");
                }

                // The purges stay with the global run time, once a day.
                if (FeedSchedule.TryParseTime(config.DataFeedRunTime, out var runTime) && FeedSchedule.RunTimeFellBetween(lastWake, now, runTime))
                {
                    var purged = await repository.PurgeRunsAsync(config.DataFeedRunRetentionDays);
                    logger.LogInformation("Purged {Count} old data feed run records.", purged);
                    await PurgeOldDnaAsync(scope.ServiceProvider);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Scheduled data feed run failed unexpectedly -- each feed runs again at its next time.");
            }
            lastWake = now;
        }
    }

    /// <summary>D-343: deletes the DNA imports older than the retention period (none set: kept), audit-logged as the system user.</summary>
    private async Task PurgeOldDnaAsync(IServiceProvider services)
    {
        var dna = services.GetRequiredService<Dna.DnaRepository>();
        if ((await dna.GetSettingsAsync()).RetentionDays is not { } days) return;
        var (imports, accounts) = await dna.PurgeOlderThanAsync(days);
        if (imports == 0) return;
        logger.LogInformation("Purged {Imports} DNA import(s) older than {Days} days ({Accounts} accounts).", imports, days, accounts);
        if (await services.GetRequiredService<DataFeedRepository>().GetSystemUserKeyAsync() is { } systemUser)
        {
            await services.GetRequiredService<Audit.AuditLogger>().LogAsync("DnaPurged", systemUser, "dna_import", entityKey: null,
                detail: $"{imports} DNA import(s) older than {days} days were purged by the retention period ({accounts} DNA account(s)).");
        }
    }
}
