using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BlueTrack.Api.Data;
using BlueTrack.Api.Formatting;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Notifications;

/// <summary>
/// D-222: a daily digest of the Risk Exceptions overdue for review -- the
/// Overdue Reviews page's own list (RiskExceptionRepository.
/// GetOverdueReviewAsync: Active and ReviewDate before today, D-19) -- sent
/// at the daily digest time, once a day (DedupKey = the day). Nothing is
/// sent on a day with none overdue.
///
/// D-334: on the same switch and at the same time, each application's owner
/// (dim_application.OwnerEmail) gets an email of their own listing only their
/// applications' exceptions (GetOwnerReviewsAsync; the schedule's two owner
/// options add single-account exceptions and a reminder before the review
/// date). One email per owner per day, with its own DedupKey, so the team's
/// digest and each owner's are claimed and retried separately.
///
/// D-437: the schedule's ApplicationContactEmails says whether the Application's owner, its technical contact or both
/// get that email; a contact linked to a directory person who isn't Active gets none. With Email account owners on,
/// each account's owner also gets the overdue exceptions scoped to their accounts.
/// </summary>
public sealed class OverdueRiskExceptionsCheck(
    NotificationRepository notificationRepository,
    RiskExceptionRepository riskExceptionRepository,
    AppConfigRepository appConfigRepository,
    TimeProvider timeProvider,
    ApplicationRecipients applicationRecipients,
    AccountOwners accountOwners) : INotificationCheck
{
    public const string TypeName = "OverdueRiskExceptions";
    public const int MaxListed = 100;

    public string NotificationTypeName => TypeName;
    public TimeSpan Cooldown => TimeSpan.Zero;   // Unused: each result has a DedupKey.

    public async Task<IReadOnlyList<NotificationCheckResult>> EvaluateAsync()
    {
        var schedule = await notificationRepository.GetScheduleAsync();
        var dedupKey = DigestSchedule.DailyDueKey(timeProvider.GetLocalNow().DateTime, schedule.DailyDigestTime);
        if (dedupKey is null)
        {
            return [];
        }

        // The overdue rule compares ReviewDate with today's UTC date (GetOverdueReviewAsync).
        var todayUtc = timeProvider.GetUtcNow().UtcDateTime.Date;
        var siteUrl = await appConfigRepository.GetSiteUrlAsync();
        var results = new List<NotificationCheckResult>();

        var limited = await applicationRecipients.GetAsync();
        IReadOnlyList<RiskExceptionSummary>? overdue = null;
        if (!await notificationRepository.WasSentAsync(TypeName, dedupKey))
        {
            overdue = await riskExceptionRepository.GetOverdueReviewAsync();
            if (overdue.Count > 0) results.Add(TeamDigest(overdue, todayUtc, siteUrl, dedupKey));
        }

        // D-431: each recipient limited to Applications gets their Applications' overdue exceptions only.
        if (limited.Count > 0)
        {
            overdue ??= await riskExceptionRepository.GetOverdueReviewAsync();
            var applications = await applicationRecipients.ForExceptionsAsync(overdue.Select(e => e.ExceptionKey));
            foreach (var recipient in limited)
            {
                var key = ApplicationRecipients.DedupKeyFor(dedupKey, recipient.RecipientKey);
                var theirs = ApplicationRecipients.RowsFor(recipient, overdue, e => e.ExceptionKey, applications);
                if (theirs.Count == 0 || await notificationRepository.WasSentAsync(TypeName, key)) continue;
                var digest = TeamDigest(theirs, todayUtc, siteUrl, key);
                results.Add(digest with { Subject = digest.Subject + " (your Applications)", Recipients = [recipient.Email] });
            }
        }

        var ownerRows = await riskExceptionRepository.GetOwnerReviewsAsync(schedule.OwnerIncludeAccountExceptions, schedule.OwnerReminderDays, schedule.ApplicationContactEmails);
        foreach (var owner in ownerRows.GroupBy(r => r.OwnerEmail, StringComparer.OrdinalIgnoreCase))
        {
            var ownerKey = OwnerDedupKey(dedupKey, owner.Key);
            if (await notificationRepository.WasSentAsync(TypeName, ownerKey)) continue;
            results.Add(OwnerEmail(owner.Key, owner.ToList(), todayUtc, schedule.OwnerReminderDays, siteUrl, ownerKey));
        }

        // D-437: each account's owner gets the overdue exceptions scoped to their accounts.
        if (await accountOwners.IsOnAsync(TypeName))
        {
            var accountRows = await riskExceptionRepository.GetAccountOwnerReviewsAsync();
            foreach (var owner in accountRows.GroupBy(r => r.OwnerEmail, StringComparer.OrdinalIgnoreCase))
            {
                var key = AccountOwners.DedupKeyFor(dedupKey, owner.Key);
                if (await notificationRepository.WasSentAsync(TypeName, key)) continue;
                results.Add(AccountOwnerEmail(owner.Key, owner.ToList(), todayUtc, siteUrl, key));
            }
        }
        return results;
    }

    private static NotificationCheckResult AccountOwnerEmail(string ownerEmail, IReadOnlyList<OwnerReviewRow> rows, DateTime todayUtc, string? siteUrl, string key)
    {
        var unique = rows.DistinctBy(r => r.ExceptionKey).ToList();
        var title = $"{NotificationEmail.Count(unique.Count)} Risk {(unique.Count == 1 ? "Exception" : "Exceptions")} on your accounts {(unique.Count == 1 ? "needs" : "need")} review";
        var email = new NotificationEmail(title, siteUrl)
            .Paragraph($"{AccountOwners.Greeting(rows.Select(r => r.OwnerName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)))}, you get this email as the owner, in BlueTrack, of the accounts these Risk Exceptions apply to.")
            .Paragraph("They are past their review date. Please ask for each to be reviewed: extended with a new review date, or revoked.")
            .Table(["Exception", "Account", "Review date", "Days overdue"],
                unique.Take(MaxListed).Select(r => (IReadOnlyList<string>)
                [r.ExceptionID, r.ScopeName, ServerTextCulture.Date(r.ReviewDate), NotificationEmail.Count((int)(todayUtc - r.ReviewDate.Date).TotalDays)]));
        if (unique.Count > MaxListed) email.Paragraph($"...and {NotificationEmail.Count(unique.Count - MaxListed)} more.");
        email.SeePage(SiteLinks.RiskExceptions);
        return new NotificationCheckResult("BlueTrack: " + title, email.Text, $"Account owner {ownerEmail}: {unique.Count} overdue", email.Html, key, [ownerEmail]);
    }

    /// <summary>D-437: "the owner, in BlueTrack, of: A" and/or "the technical contact of: B", from the rows' roles.</summary>
    public static string ContactSentence(IReadOnlyList<OwnerReviewRow> rows)
    {
        string Apps(string role) => string.Join(", ", rows.Where(r => r.ContactRole == role).Select(r => r.ApplicationName)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase));
        var owner = Apps("Owner");
        var technical = Apps("Technical");
        return (owner.Length > 0, technical.Length > 0) switch
        {
            (true, true) => $"you get this email as the owner, in BlueTrack, of: {owner}; and as the technical contact of: {technical}.",
            (false, true) => $"you get this email as the technical contact, in BlueTrack, of: {technical}.",
            _ => $"you get this email as the owner, in BlueTrack, of: {owner}."
        };
    }

    private static NotificationCheckResult TeamDigest(IReadOnlyList<RiskExceptionSummary> overdue, DateTime todayUtc, string? siteUrl, string dedupKey)
    {
        var count = NotificationEmail.Count(overdue.Count);
        var noun = overdue.Count == 1 ? "Risk Exception is" : "Risk Exceptions are";
        var email = new NotificationEmail($"{count} {noun} overdue for review", siteUrl)
            .Paragraph("These Active Risk Exceptions are past their review date. Review each one: extend it with a new review date, or revoke it.")
            .Table(["Exception", "Applies to", "Review date", "Days overdue", "Approved by"],
                overdue.Take(MaxListed).Select(e => (IReadOnlyList<string>)
                [
                    e.ExceptionID,
                    $"{e.ScopeType}: {e.ScopeName}",
                    ServerTextCulture.Date(e.ReviewDate),
                    NotificationEmail.Count((int)(todayUtc - e.ReviewDate.Date).TotalDays),
                    e.ApprovedByName ?? ""
                ]));
        if (overdue.Count > MaxListed)
        {
            email.Paragraph($"...and {NotificationEmail.Count(overdue.Count - MaxListed)} more.");
        }
        email.SeePage(SiteLinks.OverdueReviews);

        return new NotificationCheckResult(
            Subject: $"BlueTrack: {count} Risk {(overdue.Count == 1 ? "Exception" : "Exceptions")} overdue for review",
            Body: email.Text,
            Detail: $"{overdue.Count} overdue ({dedupKey})",
            HtmlBody: email.Html,
            DedupKey: dedupKey);
    }

    private static NotificationCheckResult OwnerEmail(string ownerEmail, IReadOnlyList<OwnerReviewRow> rows, DateTime todayUtc, int reminderDays, string? siteUrl, string ownerKey)
    {
        // D-437: a person who is both owner and technical contact of an Application has its rows twice; list them once.
        var listed = rows.DistinctBy(r => (r.ExceptionKey, r.ApplicationName.ToUpperInvariant())).ToList();
        var overdue = listed.Where(r => r.Kind == "Overdue").ToList();
        var dueSoon = listed.Where(r => r.Kind == "DueSoon").ToList();
        var exceptionCount = rows.Select(r => r.ExceptionKey).Distinct().Count();

        var title = overdue.Count > 0
            ? $"{NotificationEmail.Count(exceptionCount)} Risk {(exceptionCount == 1 ? "Exception" : "Exceptions")} for your applications need review"
            : $"{NotificationEmail.Count(exceptionCount)} Risk {(exceptionCount == 1 ? "Exception" : "Exceptions")} for your applications due for review in {NotificationEmail.Count(reminderDays)} days";
        var name = rows.Select(r => r.OwnerName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
        var email = new NotificationEmail(title, siteUrl)
            .Paragraph($"{(name is null ? "Hello" : "Hello " + name.Trim())}, {ContactSentence(rows)}");
        if (overdue.Count > 0)
        {
            email.Heading("Overdue for review")
                .Paragraph("These Active Risk Exceptions are past their review date. Please ask for each to be reviewed: extended with a new review date, or revoked.")
                .Table(["Exception", "Application", "Applies to", "Review date", "Days overdue"],
                    overdue.Take(MaxListed).Select(r => (IReadOnlyList<string>)
                    [
                        r.ExceptionID, r.ApplicationName, $"{r.ScopeType}: {r.ScopeName}",
                        ServerTextCulture.Date(r.ReviewDate), NotificationEmail.Count((int)(todayUtc - r.ReviewDate.Date).TotalDays)
                    ]));
            if (overdue.Count > MaxListed) email.Paragraph($"...and {NotificationEmail.Count(overdue.Count - MaxListed)} more.");
        }
        if (dueSoon.Count > 0)
        {
            email.Heading($"Due for review in {NotificationEmail.Count(reminderDays)} days")
                .Table(["Exception", "Application", "Applies to", "Review date"],
                    dueSoon.Take(MaxListed).Select(r => (IReadOnlyList<string>)
                    [r.ExceptionID, r.ApplicationName, $"{r.ScopeType}: {r.ScopeName}", ServerTextCulture.Date(r.ReviewDate)]));
            if (dueSoon.Count > MaxListed) email.Paragraph($"...and {NotificationEmail.Count(dueSoon.Count - MaxListed)} more.");
        }
        email.SeePage(SiteLinks.RiskExceptions);

        return new NotificationCheckResult(
            Subject: "BlueTrack: " + title,
            Body: email.Text,
            Detail: $"Application owner {ownerEmail}: {overdue.Count} overdue, {dueSoon.Count} due soon",
            HtmlBody: email.Html,
            DedupKey: ownerKey,
            Recipients: [ownerEmail]);
    }

    /// <summary>
    /// The day's key plus a hash of the owner's address (lower case), so the key stays within notification_log's
    /// 200 characters for any address. The address itself is in the Detail.
    /// </summary>
    public static string OwnerDedupKey(string dayKey, string ownerEmail)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(ownerEmail.Trim().ToLower(CultureInfo.InvariantCulture)));
        return $"{dayKey}|owner:{Convert.ToHexString(hash)[..32]}";
    }
}
