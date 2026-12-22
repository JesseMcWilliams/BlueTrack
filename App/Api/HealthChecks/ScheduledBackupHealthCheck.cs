using Microsoft.Extensions.Diagnostics.HealthChecks;
using BlueTrack.Api.Backups;
using BlueTrack.Api.Notifications;

namespace BlueTrack.Api.HealthChecks;

/// <summary>
/// D-434: the last scheduled backup's result and age, on the Deployment page. A failed or missing backup is a warning
/// (Degraded): BlueTrack still works, but there is no recent backup to restore.
/// </summary>
public sealed class ScheduledBackupHealthCheck(ScheduledBackupStatusReader reader, TimeProvider timeProvider) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var status = await reader.GetAsync(cancellationToken);
        if (!status.IsScheduled) return HealthCheckResult.Healthy("No scheduled backup time is set.");

        var now = timeProvider.GetUtcNow().UtcDateTime;
        string Time(DateTime utc) => NotificationEmail.ServerTime(utc, timeProvider);
        var last = status.LastSucceededAt is { } succeeded ? $"The last successful one was at {Time(succeeded)} (server time)." : "None has succeeded yet.";

        if (status.IsMissing(now))
            return HealthCheckResult.Degraded($"No scheduled backup has succeeded for over {(int)ScheduledBackupStatus.MissingAfter.TotalHours} hours. {last}"
                + (status.LastRunFailed ? $" The last one, at {Time(status.LastRunAt!.Value)}, failed: {status.LastRunError}" : ""));
        if (status.LastRunFailed)
            return HealthCheckResult.Degraded($"The last scheduled backup, at {Time(status.LastRunAt!.Value)} (server time), failed: {status.LastRunError} {last}");
        return status.LastSucceededAt is { } ok
            ? HealthCheckResult.Healthy($"The last scheduled backup succeeded at {Time(ok)} (server time), {(int)(now - ok).TotalHours} hours ago.")
            : HealthCheckResult.Healthy($"Scheduled daily at {status.ScheduledBackupTime}; none has run yet.");
    }
}
