using System.Globalization;
using BlueTrack.Api.Data;
using Dapper;

namespace BlueTrack.Api.Notifications;

/// <summary>
/// D-430: a data feed run that Failed (web.data_feed_run; DNA feeds included), one email per run. Runs older than
/// <see cref="RunFailedChecks.Lookback"/> are ignored, so a long mail outage drops the alert rather than sending a stale one.
/// </summary>
public sealed class DataFeedFailedCheck(IDbConnectionFactory connectionFactory, AppConfigRepository appConfigRepository, TimeProvider timeProvider) : INotificationCheck
{
    public const string TypeName = "DataFeedFailed";
    public string NotificationTypeName => TypeName;
    public TimeSpan Cooldown => TimeSpan.Zero;   // Unused: every result has a DedupKey.

    private sealed record Run(long DataFeedRunKey, int DataFeedKey, string? DisplayName, string? FeedType, string TriggerType, string? TriggeredBy,
        DateTime StartedAt, string? FileName, string? ErrorMessage);

    public async Task<IReadOnlyList<NotificationCheckResult>> EvaluateAsync()
    {
        using var connection = connectionFactory.Create();
        var runs = (await connection.QueryAsync<Run>("""
            SELECT r.DataFeedRunKey, r.DataFeedKey, f.DisplayName, f.FeedType, r.TriggerType, u.DisplayName AS TriggeredBy, r.StartedAt, r.FileName, r.ErrorMessage
            FROM web.data_feed_run r
            LEFT JOIN web.data_feed f ON f.DataFeedKey = r.DataFeedKey
            LEFT JOIN web.app_user u ON u.UserKey = r.TriggeredBy
            WHERE r.Outcome = N'Failed'
              AND r.StartedAt >= DATEADD(MINUTE, -@LookbackMinutes, SYSUTCDATETIME())
              AND NOT EXISTS (
                  SELECT 1 FROM web.notification_log nl
                  JOIN web.dim_notification_type nt ON nt.NotificationTypeKey = nl.NotificationTypeKey
                  WHERE nt.NotificationTypeName = @TypeName AND nl.DedupKey = CONCAT('feedrun:', r.DataFeedRunKey))
            ORDER BY r.DataFeedRunKey
            """, new { TypeName, LookbackMinutes = RunFailedChecks.LookbackMinutes })).ToList();
        if (runs.Count == 0) return [];

        var siteUrl = await appConfigRepository.GetSiteUrlAsync();
        return runs.Select(run =>
        {
            var name = run.DisplayName ?? $"Feed {run.DataFeedKey}";
            var email = new NotificationEmail($"BlueTrack: the data feed {name} failed", siteUrl)
                .Facts([
                    ("Feed", name),
                    ("Type", run.FeedType ?? ""),
                    ("Started (server time)", NotificationEmail.ServerTime(run.StartedAt, timeProvider)),
                    ("Started by", RunFailedChecks.By(run.TriggerType, run.TriggeredBy)),
                    ("File", run.FileName ?? "(none found)")
                ])
                .Paragraph(string.IsNullOrWhiteSpace(run.ErrorMessage) ? "(no error recorded)" : run.ErrorMessage)
                .Paragraph("Nothing from this run was loaded. Check that the file is in the feed's folder, can be read by the application pool's account, and has the columns the feed expects; then use Run now.")
                .SeePage(new SitePage($"Admin > Data Sources > {name}", $"/admin/data-sources/{run.DataFeedKey.ToString(CultureInfo.InvariantCulture)}"), "to see its runs and run it again");
            return new NotificationCheckResult($"BlueTrack: data feed {name} failed", email.Text,
                RunFailedChecks.Clip($"Feed run {run.DataFeedRunKey} ({name}) failed: {run.ErrorMessage}"), email.Html,
                "feedrun:" + run.DataFeedRunKey.ToString(CultureInfo.InvariantCulture));
        }).ToList();
    }
}

/// <summary>D-430: a scheduled backup that Failed (web.backup_run), one email per backup. A Backup now failure is shown on the page that started it.</summary>
public sealed class BackupFailedCheck(IDbConnectionFactory connectionFactory, AppConfigRepository appConfigRepository, TimeProvider timeProvider) : INotificationCheck
{
    public const string TypeName = "BackupFailed";
    public string NotificationTypeName => TypeName;
    public TimeSpan Cooldown => TimeSpan.Zero;

    private sealed record Run(long BackupRunKey, DateTime StartedAt, string? FilePath, string? ErrorMessage);

    public async Task<IReadOnlyList<NotificationCheckResult>> EvaluateAsync()
    {
        using var connection = connectionFactory.Create();
        var runs = (await connection.QueryAsync<Run>("""
            SELECT r.BackupRunKey, r.StartedAt, r.FilePath, r.ErrorMessage
            FROM web.backup_run r
            WHERE r.Outcome = N'Failed' AND r.TriggerType = N'Schedule'
              AND r.StartedAt >= DATEADD(MINUTE, -@LookbackMinutes, SYSUTCDATETIME())
              AND NOT EXISTS (
                  SELECT 1 FROM web.notification_log nl
                  JOIN web.dim_notification_type nt ON nt.NotificationTypeKey = nl.NotificationTypeKey
                  WHERE nt.NotificationTypeName = @TypeName AND nl.DedupKey = CONCAT('backup:', r.BackupRunKey))
            ORDER BY r.BackupRunKey
            """, new { TypeName, LookbackMinutes = RunFailedChecks.LookbackMinutes })).ToList();
        if (runs.Count == 0) return [];

        var siteUrl = await appConfigRepository.GetSiteUrlAsync();
        return runs.Select(run =>
        {
            var email = new NotificationEmail("BlueTrack: the scheduled backup failed", siteUrl)
                .Facts([
                    ("Started (server time)", NotificationEmail.ServerTime(run.StartedAt, timeProvider)),
                    ("File", run.FilePath ?? "(not written)")
                ])
                .Paragraph(string.IsNullOrWhiteSpace(run.ErrorMessage) ? "(no error recorded)" : run.ErrorMessage)
                .Paragraph("There is no new backup from tonight. Check the Backup Folder on Global Application Configuration, its free space and its permissions, then use Backup now.")
                .SeePage(RunFailedChecks.Deployment, "to see the recent backups");
            return new NotificationCheckResult("BlueTrack: scheduled backup failed", email.Text,
                RunFailedChecks.Clip($"Backup {run.BackupRunKey} failed: {run.ErrorMessage}"), email.Html,
                "backup:" + run.BackupRunKey.ToString(CultureInfo.InvariantCulture));
        }).ToList();
    }
}

/// <summary>D-430: an AD Account Discovery run that Failed, or was Partial (some domains couldn't be read), one email per run.</summary>
public sealed class AdDiscoveryFailedCheck(IDbConnectionFactory connectionFactory, AppConfigRepository appConfigRepository, TimeProvider timeProvider) : INotificationCheck
{
    public const string TypeName = "AdDiscoveryFailed";
    public string NotificationTypeName => TypeName;
    public TimeSpan Cooldown => TimeSpan.Zero;

    private sealed record Run(int AdDiscoveryRunKey, string? TriggeredBy, DateTime StartedAt, string Status, int? DomainCount, int? DomainsRead, string? Message);

    public async Task<IReadOnlyList<NotificationCheckResult>> EvaluateAsync()
    {
        using var connection = connectionFactory.Create();
        var runs = (await connection.QueryAsync<Run>("""
            SELECT r.AdDiscoveryRunKey, r.TriggeredBy, r.StartedAt, r.Status, r.DomainCount, r.DomainsRead, r.Message
            FROM web.ad_discovery_run r
            WHERE r.Status IN (N'Failed', N'Partial')
              AND r.StartedAt >= DATEADD(MINUTE, -@LookbackMinutes, SYSUTCDATETIME())
              AND NOT EXISTS (
                  SELECT 1 FROM web.notification_log nl
                  JOIN web.dim_notification_type nt ON nt.NotificationTypeKey = nl.NotificationTypeKey
                  WHERE nt.NotificationTypeName = @TypeName AND nl.DedupKey = CONCAT('adfail:', r.AdDiscoveryRunKey))
            ORDER BY r.AdDiscoveryRunKey
            """, new { TypeName, LookbackMinutes = RunFailedChecks.LookbackMinutes })).ToList();
        if (runs.Count == 0) return [];

        var siteUrl = await appConfigRepository.GetSiteUrlAsync();
        return runs.Select(run =>
        {
            var verb = run.Status == "Partial" ? "partly failed" : "failed";
            var facts = new List<(string, string)>
            {
                ("Started (server time)", NotificationEmail.ServerTime(run.StartedAt, timeProvider)),
                ("Started by", run.TriggeredBy ?? ""),
                ("Outcome", run.Status)
            };
            if (run.DomainCount is { } domains) facts.Add(("Domains read", $"{NotificationEmail.Count(run.DomainsRead ?? 0)} of {NotificationEmail.Count(domains)}"));
            var email = new NotificationEmail($"BlueTrack: AD Account Discovery {verb}", siteUrl)
                .Facts(facts)
                .Paragraph(string.IsNullOrWhiteSpace(run.Message) ? "(no message recorded)" : run.Message)
                .Paragraph(run.Status == "Partial"
                    ? "The domains that were read are up to date; the others keep what an earlier run found. Check the LDAP domain's address, certificate and bind credential for the ones that failed."
                    : "Nothing was updated. Check the LDAP domains' addresses, certificates and bind credentials, then use Run now.")
                .SeePage(SiteLinks.DataSources, "to see the run and run it again");
            return new NotificationCheckResult($"BlueTrack: AD Account Discovery {verb}", email.Text,
                RunFailedChecks.Clip($"AD discovery run {run.AdDiscoveryRunKey} {verb}: {run.Message}"), email.Html,
                "adfail:" + run.AdDiscoveryRunKey.ToString(CultureInfo.InvariantCulture));
        }).ToList();
    }
}

/// <summary>Shared by the D-430 failure checks.</summary>
public static class RunFailedChecks
{
    public static readonly TimeSpan Lookback = TimeSpan.FromHours(28);
    public static int LookbackMinutes => (int)Lookback.TotalMinutes;
    public static readonly SitePage Deployment = new("Admin > Deployment", "/admin/deployment");

    public static string By(string triggerType, string? triggeredBy) =>
        string.IsNullOrWhiteSpace(triggeredBy) ? triggerType : $"{triggeredBy} ({triggerType})";

    public static string Clip(string detail) => detail.Length <= 2000 ? detail : detail[..1997] + "...";
}
