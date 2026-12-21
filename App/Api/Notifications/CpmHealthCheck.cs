using System.Globalization;
using BlueTrack.Api.Data;
using BlueTrack.Api.Formatting;

namespace BlueTrack.Api.Notifications;

/// <summary>
/// D-288: once a day, from the daily digest time, the accounts whose CPM status became failure since the last
/// CpmHealth email (the first one: in the last day). Nothing is sent when there are none. Reports > CPM Health lists
/// every failing account; this names only the new ones, so a long-standing failure isn't repeated every day.
/// </summary>
public sealed class CpmHealthCheck(
    NotificationRepository notificationRepository,
    CpmHealthRepository cpmHealthRepository,
    AppConfigRepository appConfigRepository,
    TimeProvider timeProvider,
    ApplicationRecipients applicationRecipients) : INotificationCheck
{
    public const string TypeName = "CpmHealth";
    public const int MaxListed = 100;

    public string NotificationTypeName => TypeName;
    public TimeSpan Cooldown => TimeSpan.Zero;   // Unused: the result has a DedupKey (the day).

    public async Task<IReadOnlyList<NotificationCheckResult>> EvaluateAsync()
    {
        var schedule = await notificationRepository.GetScheduleAsync();
        if (DigestSchedule.DailyDueKey(timeProvider.GetLocalNow().DateTime, schedule.DailyDigestTime) is not { } dueKey) return [];
        var dedupKey = $"cpmhealth-{dueKey}";
        if (await notificationRepository.WasSentAsync(TypeName, dedupKey)) return [];

        var failing = await cpmHealthRepository.GetNewlyFailingAsync();
        if (failing.Count == 0) return [];

        var siteUrl = await appConfigRepository.GetSiteUrlAsync();
        var results = new List<NotificationCheckResult> { Build(failing, siteUrl, dedupKey) };

        // D-431: each recipient limited to Applications gets their Applications' accounts only.
        var limited = await applicationRecipients.GetAsync();
        if (limited.Count > 0)
        {
            var applications = await applicationRecipients.ForAccountsAsync(failing.Select(r => r.AccountKey));
            foreach (var recipient in limited)
            {
                var theirs = ApplicationRecipients.RowsFor(recipient, failing, r => r.AccountKey, applications);
                if (theirs.Count == 0) continue;
                var result = Build(theirs, siteUrl, ApplicationRecipients.DedupKeyFor(dedupKey, recipient.RecipientKey));
                results.Add(result with { Subject = result.Subject + " (your Applications)", Recipients = [recipient.Email] });
            }
        }
        return results;
    }

    private NotificationCheckResult Build(IReadOnlyList<Models.CpmHealthRow> failing, string? siteUrl, string dedupKey)
    {
        var heading = failing.Count == 1 ? "1 account's CPM status is now failure" : $"{ServerTextCulture.Count(failing.Count)} accounts' CPM status is now failure";
        var email = new NotificationEmail(heading, siteUrl)
            .Paragraph("The CPM couldn't verify, change or reconcile these accounts at its last try. Until it can, their passwords may not match what the Vault holds.")
            .Table(["Account", "Safe", "Platform", "Last CPM action", "Since (server time)"],
                failing.Take(MaxListed).Select(r => (IReadOnlyList<string>)[
                    r.AccountName, r.SafeName ?? "", r.PlatformId ?? "",
                    r.LastCPMAction is null ? "" : $"{r.LastCPMAction} ({r.LastCPMActionResult})",
                    r.CpmFailureSince is { } since ? NotificationEmail.ServerTime(since, timeProvider) : ""]));
        if (failing.Count > MaxListed) email.Paragraph($"... and {ServerTextCulture.Count(failing.Count - MaxListed)} more.");
        email.SeePage(SiteLinks.CpmHealth);
        return new NotificationCheckResult($"BlueTrack: {heading}", email.Text, $"{failing.Count} newly failing ({dedupKey})", email.Html, dedupKey);
    }
}
