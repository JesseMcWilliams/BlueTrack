using BlueTrack.Api.Audit;
using BlueTrack.Api.Data;

namespace BlueTrack.Api.DataPurge;

/// <summary>
/// D-393: once a day, removes accounts deleted in their source, history snapshots and run logs older than their
/// retention settings (Global Application Configuration; 0 keeps them for ever). It checks every hour and runs when
/// no purge has started in the last 23 hours and no Import and Load run or Self-Hosted pull is running. Each purge
/// is in web.data_purge_run (shown on Admin > Database Usage) and, when it removed anything, in the Audit Log as
/// DataPurged, attributed to the system user. Removing rows frees space inside the database for new data; it
/// doesn't make the files smaller.
/// </summary>
public sealed class DataPurgeService(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<DataPurgeService> logger) : BackgroundService
{
    public static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    public static readonly TimeSpan MinimumGap = TimeSpan.FromHours(23);

    public sealed record Result(int AccountsRemoved, long HistoryRowsRemoved, int RunLogRowsRemoved);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartDelay, timeProvider, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunIfDueAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Removing old data failed -- will try again later.");
                }
                await Task.Delay(Interval, timeProvider, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
    }

    /// <summary>Runs a purge unless one started in the last 23 hours or a load is running; null when it didn't run.</summary>
    public async Task<Result?> RunIfDueAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<DataPurgeRepository>();
        var last = await repository.GetLastRunAsync();
        if (last is not null && last.StartedAt > timeProvider.GetUtcNow().UtcDateTime - MinimumGap) return null;
        if (await repository.IsLoadRunningAsync()) return null;
        return await RunOnceAsync(cancellationToken);
    }

    /// <summary>
    /// One purge. Always stamps when accounts were first seen deleted in their source; removes nothing, and records
    /// no run, when every setting is 0 (then returns null). Public for tests.
    /// </summary>
    public async Task<Result?> RunOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<DataPurgeRepository>();

        await repository.StampDeletedInSourceAsync();
        var settings = await repository.GetSettingsAsync();
        if (!settings.AnyOn) return null;

        var runKey = await repository.StartRunAsync();
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        int accounts = 0, runLogs = 0;
        long history = 0;
        try
        {
            if (settings.DeletedAccountRetentionDays > 0)
            {
                var cutoff = utcNow.AddDays(-settings.DeletedAccountRetentionDays);
                int removed;
                do
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    removed = await repository.PurgeDeletedAccountsBatchAsync(cutoff);
                    accounts += removed;
                } while (removed == DataPurgeRepository.AccountBatchSize);
            }
            if (settings.HistoryRetentionDays > 0)
            {
                // Snapshots are keyed by the server's local date (usp_Load_FactAccountProgressHistory uses GETDATE()).
                var cutoffDate = timeProvider.GetLocalNow().Date.AddDays(-settings.HistoryRetentionDays);
                var cutoffKey = cutoffDate.Year * 10000 + cutoffDate.Month * 100 + cutoffDate.Day;
                int removed;
                do
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    removed = await repository.PurgeHistoryBatchAsync(cutoffKey);
                    history += removed;
                } while (removed == DataPurgeRepository.HistoryBatchSize);
            }
            if (settings.RunLogRetentionDays > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                runLogs = await repository.PurgeRunLogsAsync(utcNow.AddDays(-settings.RunLogRetentionDays));
            }
            await repository.FinishRunAsync(runKey, succeeded: true, accounts, history, runLogs, error: null);
        }
        catch (Exception ex)
        {
            var message = ex is OperationCanceledException ? "Stopped when the site stopped; the rest is removed by the next purge." : ex.Message;
            await repository.FinishRunAsync(runKey, succeeded: false, accounts, history, runLogs, message);
            await AuditAsync(scope, settings, accounts, history, runLogs);
            throw;
        }
        await AuditAsync(scope, settings, accounts, history, runLogs);
        return new Result(accounts, history, runLogs);
    }

    private static async Task AuditAsync(IServiceScope scope, DataPurgeRepository.Settings settings, int accounts, long history, int runLogs)
    {
        if (accounts == 0 && history == 0 && runLogs == 0) return;
        var systemUser = await scope.ServiceProvider.GetRequiredService<DataFeedRepository>().GetSystemUserKeyAsync();
        if (systemUser is null) return;
        List<string> parts = [];
        if (accounts > 0) parts.Add($"{accounts} accounts deleted in their source more than {settings.DeletedAccountRetentionDays} days ago");
        if (history > 0) parts.Add($"{history} history snapshot rows older than {settings.HistoryRetentionDays} days");
        if (runLogs > 0) parts.Add($"{runLogs} run and import log entries older than {settings.RunLogRetentionDays} days");
        await scope.ServiceProvider.GetRequiredService<AuditLogger>().LogAsync("DataPurged", systemUser.Value, "app_config", entityKey: null,
            detail: "Removed after their retention period: " + string.Join("; ", parts));
    }
}
