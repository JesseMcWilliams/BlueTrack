using System.Globalization;
using BlueTrack.Api.Backups;
using BlueTrack.Api.Data;

namespace BlueTrack.Api.Notifications;

/// <summary>
/// D-434: no scheduled backup has succeeded for over 25 hours (ScheduledBackupStatus.IsMissing). Once a day while it
/// stays missing (DedupKey "backupmissing:&lt;server-local date&gt;"); a backup that fails is also BackupFailed's.
/// </summary>
public sealed class BackupMissingCheck(ScheduledBackupStatusReader reader, AppConfigRepository appConfigRepository, TimeProvider timeProvider) : INotificationCheck
{
    public const string TypeName = "BackupMissing";
    public string NotificationTypeName => TypeName;
    public TimeSpan Cooldown => TimeSpan.Zero;   // Unused: the result has a DedupKey (the day).

    public async Task<IReadOnlyList<NotificationCheckResult>> EvaluateAsync()
    {
        var status = await reader.GetAsync();
        if (!status.IsMissing(timeProvider.GetUtcNow().UtcDateTime)) return [];

        var siteUrl = await appConfigRepository.GetSiteUrlAsync();
        const string heading = "BlueTrack: no scheduled backup for over 25 hours";
        List<(string Label, string Value)> facts =
        [
            ("Scheduled daily at (server time)", status.ScheduledBackupTime!),
            ("Last successful scheduled backup", status.LastSucceededAt is { } ok ? NotificationEmail.ServerTime(ok, timeProvider) : "None yet")
        ];
        if (status.LastRunAt is { } lastRun)
            facts.Add(("Last scheduled backup", $"{NotificationEmail.ServerTime(lastRun, timeProvider)}, {status.LastRunOutcome}"));
        var email = new NotificationEmail(heading, siteUrl).Facts(facts);
        if (status.LastRunFailed && !string.IsNullOrWhiteSpace(status.LastRunError)) email.Paragraph(status.LastRunError);
        email.Paragraph("Without a recent backup, a failure loses everything since the last one. If no backup ran at all, check that the BlueTrack API is running at the backup time (its App Pool may be stopped or recycled), then use Backup now.")
            .SeePage(RunFailedChecks.Deployment, "to see the recent backups");

        var day = timeProvider.GetLocalNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return [new NotificationCheckResult(heading, email.Text, $"Backup missing since {status.CountedFrom:u}", email.Html, $"backupmissing:{day}")];
    }
}
