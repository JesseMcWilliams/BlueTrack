using BlueTrack.Api.Data;
using Dapper;

namespace BlueTrack.Api.Backups;

/// <summary>
/// D-434: how the daily scheduled backup is doing, from web.backup_run and web.app_config. A backup is <b>missing</b>
/// when a backup time is set and nothing succeeded for more than <see cref="MissingAfter"/>, counted from the last
/// successful scheduled backup or, when later, from when the time was set (ScheduledBackupTimeSetAt), so setting a
/// time or upgrading never reports one missing at once.
/// </summary>
public sealed record ScheduledBackupStatus(
    string? ScheduledBackupTime,
    DateTime? TimeSetAt,
    DateTime? LastSucceededAt,
    DateTime? LastRunAt,
    string? LastRunOutcome,
    string? LastRunError)
{
    public static readonly TimeSpan MissingAfter = TimeSpan.FromHours(25);

    public bool IsScheduled => !string.IsNullOrEmpty(ScheduledBackupTime);

    /// <summary>The moment the 25 hours are counted from (UTC); null when there is nothing to count from.</summary>
    public DateTime? CountedFrom => (LastSucceededAt, TimeSetAt) switch
    {
        ({ } succeeded, { } set) => succeeded > set ? succeeded : set,
        ({ } succeeded, null) => succeeded,
        (null, { } set) => set,
        _ => null
    };

    public bool IsMissing(DateTime utcNow) => IsScheduled && CountedFrom is { } from && utcNow - from > MissingAfter;

    public bool LastRunFailed => LastRunOutcome == "Failed";
}

public sealed class ScheduledBackupStatusReader(IDbConnectionFactory connectionFactory)
{
    public async Task<ScheduledBackupStatus> GetAsync(CancellationToken cancellationToken = default)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<ScheduledBackupStatus>(new CommandDefinition("""
            SELECT CONVERT(varchar(5), ac.ScheduledBackupTime, 108) AS ScheduledBackupTime,
                   ac.ScheduledBackupTimeSetAt AS TimeSetAt,
                   (SELECT MAX(COALESCE(FinishedAt, StartedAt)) FROM web.backup_run WHERE TriggerType = N'Schedule' AND Outcome = N'Succeeded') AS LastSucceededAt,
                   lr.StartedAt AS LastRunAt, lr.Outcome AS LastRunOutcome, lr.ErrorMessage AS LastRunError
            FROM web.app_config ac
            OUTER APPLY (SELECT TOP (1) StartedAt, Outcome, ErrorMessage FROM web.backup_run
                         WHERE TriggerType = N'Schedule' ORDER BY StartedAt DESC, BackupRunKey DESC) lr
            """, cancellationToken: cancellationToken));
    }
}
