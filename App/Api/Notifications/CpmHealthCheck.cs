using System.Globalization;
using BlueTrack.Api.Data;
using BlueTrack.Api.Formatting;

namespace BlueTrack.Api.Notifications;

/// <summary>
/// D-288: once a day, from the daily digest time, the accounts whose CPM status became failure since the last
/// CpmHealth email (the first one: in the last day). Nothing is sent when there are none. Reports > CPM Health lists
/// every failing account; this names only the new ones, so a long-standing failure isn't repeated every day. D-437:
/// with Email account owners on, each owner also gets the newly failing accounts they own.
/// </summary>
public sealed class CpmHealthCheck(
    NotificationRepository notificationRepository,
    CpmHealthRepository cpmHealthRepository,
    AppConfigRepository appConfigRepository,
    TimeProvider timeProvider,
    ApplicationRecipients applicationRecipients,
    AccountOwners accountOwners) : INotificationCheck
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

        // D-437: each account owner gets the newly failing accounts they own.
        if (await accountOwners.IsOnAsync(TypeName))
        {
            var owners = await accountOwners.ForAccountsAsync(failing.Select(r => r.AccountKey));
            foreach (var owner in owners.GroupBy(o => o.Email, StringComparer.OrdinalIgnoreCase))
            {
                var keys = owner.Select(o => o.AccountKey).ToHashSet();
                var theirs = failing.Where(r => keys.Contains(r.AccountKey)).ToList();
                var name = owner.Select(o => o.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
                var result = Build(theirs, siteUrl, AccountOwners.DedupKeyFor(dedupKey, owner.Key), name ?? "");
                results.Add(result with { Subject = result.Subject + " (your accounts)", Recipients = [owner.Key] });
            }
        }
        return results;
    }

    /// <summary>ownerName, when not null, makes it an account owner's email (D-437).</summary>
    private NotificationCheckResult Build(IReadOnlyList<Models.CpmHealthRow> failing, string? siteUrl, string dedupKey, string? ownerName = null)
    {
        var heading = failing.Count == 1 ? "1 account's CPM status is now failure" : $"{ServerTextCulture.Count(failing.Count)} accounts' CPM status is now failure";
        var email = new NotificationEmail(heading, siteUrl);
        if (ownerName is not null) email.Paragraph($"{AccountOwners.Greeting(ownerName)}, you get this email as the owner, in BlueTrack, of these accounts.");
        email.Paragraph("The CPM couldn't verify, change or reconcile these accounts at its last try. Until it can, their passwords may not match what the Vault holds.")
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
