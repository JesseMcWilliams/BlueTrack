using System.Globalization;
using BlueTrack.Api.AdDiscovery;
using BlueTrack.Api.Data;
using BlueTrack.Api.Formatting;

namespace BlueTrack.Api.Notifications;

/// <summary>
/// D-385: "New account found in a discovery OU". After an AD Account Discovery run that read at least one domain
/// (Succeeded or Partial), one email listing the accounts found by an OU scope (alone or with a group) that the run saw
/// for the first time, so the identity team hears about accounts created without telling them. The DedupKey is the
/// run, so each run is emailed at most once, even across restarts; a run that found nothing new sends nothing. Runs
/// that finished more than <see cref="Lookback"/> ago are ignored. Off until turned on with recipients (script 83).
/// </summary>
public sealed class AdDiscoveryNewOuAccountCheck(
    AdDiscoveryRunRepository runRepository,
    DiscoveredAccountRepository discoveredAccountRepository,
    NotificationRepository notificationRepository,
    AppConfigRepository appConfigRepository,
    TimeProvider timeProvider) : INotificationCheck
{
    public const string TypeName = "AdDiscoveryNewOuAccount";
    public const int MaxListed = 100;
    public static readonly TimeSpan Lookback = TimeSpan.FromHours(36);

    public string NotificationTypeName => TypeName;
    public TimeSpan Cooldown => TimeSpan.Zero;   // Unused: every result has a DedupKey.

    public static string DedupKeyFor(int runKey) => "adrun:" + runKey.ToString(CultureInfo.InvariantCulture);

    public async Task<IReadOnlyList<NotificationCheckResult>> EvaluateAsync()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var run = (await runRepository.GetRecentAsync(5))
            .FirstOrDefault(r => r.Status is "Succeeded" or "Partial" && r.FinishedAt is not null);
        if (run is null || run.FinishedAt < now - Lookback) return [];

        var dedupKey = DedupKeyFor(run.AdDiscoveryRunKey);
        if (await notificationRepository.WasSentAsync(TypeName, dedupKey)) return [];

        var (accounts, total) = await discoveredAccountRepository.GetFirstSeenByOuAsync(run.StartedAt, run.FinishedAt!.Value, MaxListed);
        if (total == 0) return [];

        var siteUrl = await appConfigRepository.GetSiteUrlAsync();
        var noun = total == 1 ? "account" : "accounts";
        var heading = $"AD Account Discovery found {ServerTextCulture.Count(total)} new {noun} in a discovery OU";
        var email = new NotificationEmail(heading, siteUrl)
            .Paragraph("These accounts are under an OU that AD Account Discovery searches (Admin > Data Sources), and this run saw them for the first time. Check that each was expected, and accept the ones that need onboarding.")
            .Facts([
                ("Run", run.AdDiscoveryRunKey.ToString(CultureInfo.InvariantCulture)),
                ("Finished (server time)", NotificationEmail.ServerTime(run.FinishedAt.Value, timeProvider)),
                ("New accounts", ServerTextCulture.Count(total)),
            ])
            .Table(["Domain", "Account", "Display name", "Discovery OU", "Created in AD", "Risk score"],
                accounts.Select(a => (IReadOnlyList<string>)[
                    a.DomainName,
                    a.SamAccountName + (a.IsEnabled ? "" : " (disabled)"),
                    a.DisplayName ?? "",
                    a.ScopeDistinguishedName ?? "",
                    a.WhenCreated is { } created ? ServerTextCulture.Date(created) : "",
                    a.ComputedRiskScore?.ToString(CultureInfo.InvariantCulture) ?? ""
                ]));
        if (total > accounts.Count)
        {
            email.Paragraph($"Only the {ServerTextCulture.Count(accounts.Count)} with the highest risk scores are listed; the page has all {ServerTextCulture.Count(total)}.");
        }
        email.SeePage(SiteLinks.DiscoveredAccounts);

        return [new NotificationCheckResult($"BlueTrack: {heading}", email.Text, $"{total} new, run {run.AdDiscoveryRunKey} ({dedupKey})", email.Html, dedupKey)];
    }
}
