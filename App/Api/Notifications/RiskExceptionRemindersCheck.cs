using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BlueTrack.Api.Data;
using BlueTrack.Api.Formatting;
using BlueTrack.Api.Models;
using BlueTrack.Api.RiskExceptions;

namespace BlueTrack.Api.Notifications;

/// <summary>
/// D-427: at the daily digest time, each requester and approver of an Active Risk Exception (with an email address
/// on their BlueTrack user) gets one email listing those whose review date is one of the reminder days away
/// (Global Application Configuration, "30,7,1" by default), and an email when one of theirs was rejected at expiry
/// (RiskExceptionExpiryService). Sent to them, not to the type's recipient list. A reminder is one email per person
/// per day (DedupKey); a rejection is emailed once per person and exception, if it happened in the last
/// <see cref="RejectedWithinDays"/> days (turning the type on doesn't email old news).
/// D-437: with Email account owners on, the owner of the account an exception is scoped to (a directory person who is
/// Active) is one of those people too; someone who is both gets one email, as before.
/// </summary>
public sealed class RiskExceptionRemindersCheck(
    NotificationRepository notificationRepository,
    RiskExceptionExpiryRepository expiryRepository,
    AppConfigRepository appConfigRepository,
    TimeProvider timeProvider,
    ApplicationRecipients applicationRecipients,
    AccountOwners accountOwners) : INotificationCheck
{
    public const string TypeName = "RiskExceptionReminders";
    public const int MaxListed = 100;
    public const int RejectedWithinDays = 2;

    public string NotificationTypeName => TypeName;
    public TimeSpan Cooldown => TimeSpan.Zero;   // Unused: every result has a DedupKey.

    public async Task<IReadOnlyList<NotificationCheckResult>> EvaluateAsync()
    {
        var schedule = await notificationRepository.GetScheduleAsync();
        var dayKey = DigestSchedule.DailyDueKey(timeProvider.GetLocalNow().DateTime, schedule.DailyDigestTime);
        if (dayKey is null) return [];

        var settings = await expiryRepository.GetSettingsAsync();
        var siteUrl = await appConfigRepository.GetSiteUrlAsync();
        var todayUtc = timeProvider.GetUtcNow().UtcDateTime.Date;
        var results = new List<NotificationCheckResult>();

        var owners = await accountOwners.IsOnAsync(TypeName);
        var reminders = await expiryRepository.GetReminderRowsAsync(ExceptionReminderDays.Parse(settings.ReminderDays), owners);
        foreach (var person in reminders.GroupBy(r => r.Email, StringComparer.OrdinalIgnoreCase))
        {
            var dedupKey = $"{dayKey}|reminder:{EmailHash(person.Key)}";
            if (await notificationRepository.WasSentAsync(TypeName, dedupKey)) continue;
            results.Add(Reminder(person.Key, person.ToList(), settings, todayUtc, siteUrl, dedupKey));
        }

        // D-431: each recipient limited to Applications is reminded of their Applications' exceptions due on a reminder day.
        var limited = await applicationRecipients.GetAsync();
        if (limited.Count > 0)
        {
            var due = await expiryRepository.GetDueForReminderAsync(ExceptionReminderDays.Parse(settings.ReminderDays));
            var applications = await applicationRecipients.ForExceptionsAsync(due.Select(r => r.ExceptionKey));
            foreach (var recipient in limited)
            {
                var theirs = ApplicationRecipients.RowsFor(recipient, due, r => r.ExceptionKey, applications);
                var dedupKey = ApplicationRecipients.DedupKeyFor($"{dayKey}|reminder", recipient.RecipientKey);
                if (theirs.Count == 0 || await notificationRepository.WasSentAsync(TypeName, dedupKey)) continue;
                var reminder = Reminder(recipient.Email, theirs, settings, todayUtc, siteUrl, dedupKey, forApplications: true);
                results.Add(reminder with { Subject = reminder.Subject + " (your Applications)" });
            }
        }

        var rejected = await expiryRepository.GetRecentExpiryRejectionRowsAsync(timeProvider.GetUtcNow().UtcDateTime.AddDays(-RejectedWithinDays), owners);
        // A requester or approver who also owns the account is told once, as the requester or approver (rows sort them first).
        foreach (var row in rejected.DistinctBy(r => (r.ExceptionKey, r.Email.ToUpperInvariant())))
        {
            var dedupKey = string.Create(CultureInfo.InvariantCulture, $"expired:{row.ExceptionKey}|{EmailHash(row.Email)}");
            if (await notificationRepository.WasSentAsync(TypeName, dedupKey)) continue;
            results.Add(Rejected(row, siteUrl, dedupKey));
        }
        return results;
    }

    private static NotificationCheckResult Reminder(string email, IReadOnlyList<ExceptionRecipientRow> rows, ExceptionExpirySettings settings,
        DateTime todayUtc, string? siteUrl, string dedupKey, bool forApplications = false)
    {
        var count = rows.Select(r => r.ExceptionKey).Distinct().Count();
        var title = $"{NotificationEmail.Count(count)} Risk {(count == 1 ? "Exception" : "Exceptions")} due for review soon";
        var name = rows.Select(r => r.DisplayName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
        // D-437: why they get it: requested or approved, owns the accounts, or both.
        var why = (rows.Any(r => !r.AsAccountOwner), rows.Any(r => r.AsAccountOwner)) switch
        {
            (true, true) => "you requested or approved these Active Risk Exceptions, or own the accounts they apply to",
            (false, true) => "you own, in BlueTrack, the accounts these Active Risk Exceptions apply to",
            _ => "you requested or approved these Active Risk Exceptions"
        };
        var reject = string.Equals(settings.Action, "Reject", StringComparison.Ordinal);
        var advice = reject
            ? $"Extend each one's review date, or revoke it, before then. An exception still past its review date {NotificationEmail.Count(settings.GraceDays)} {(settings.GraceDays == 1 ? "day" : "days")} later is rejected, and the accounts linked to it are set to {settings.AccountStatusName}."
            : "Extend each one's review date, or revoke it, before then.";
        var body = new NotificationEmail(title, siteUrl)
            .Paragraph(forApplications
                ? "These Active Risk Exceptions belong to the Applications you get BlueTrack's emails for. Their review date is coming up."
                : $"{(name is null ? "Hello" : "Hello " + name.Trim())}, {why}. Their review date is coming up.")
            .Paragraph(advice)
            .Table(reject ? ["Exception", "Applies to", "Review date", "Days left", "Rejected on"] : ["Exception", "Applies to", "Review date", "Days left"],
                rows.DistinctBy(r => r.ExceptionKey).Take(MaxListed).Select(r => (IReadOnlyList<string>)(reject
                    ? [r.ExceptionID, $"{r.ScopeType}: {r.ScopeName}", ServerTextCulture.Date(r.ReviewDate), NotificationEmail.Count((int)(r.ReviewDate.Date - todayUtc).TotalDays),
                       ServerTextCulture.Date(r.ReviewDate.Date.AddDays(settings.GraceDays + 1))]
                    : [r.ExceptionID, $"{r.ScopeType}: {r.ScopeName}", ServerTextCulture.Date(r.ReviewDate), NotificationEmail.Count((int)(r.ReviewDate.Date - todayUtc).TotalDays)])));
        if (count > MaxListed) body.Paragraph($"...and {NotificationEmail.Count(count - MaxListed)} more.");
        body.SeePage(SiteLinks.RiskExceptions);

        return new NotificationCheckResult("BlueTrack: " + title, body.Text, $"Reminder to {email}: {count} due soon", body.Html, dedupKey, [email]);
    }

    private static NotificationCheckResult Rejected(ExceptionRecipientRow row, string? siteUrl, string dedupKey)
    {
        var title = $"Risk Exception {row.ExceptionID} was rejected at expiry";
        var email = new NotificationEmail(title, siteUrl)
            .Paragraph(row.AsAccountOwner
                ? "You own, in BlueTrack, the account this Risk Exception applied to. It was past its review date and wasn't extended or revoked, so BlueTrack rejected it."
                : "You requested or approved this Risk Exception. It was past its review date and wasn't extended or revoked, so BlueTrack rejected it.")
            .Facts([
                ("Exception", row.ExceptionID),
                ("Applies to", $"{row.ScopeType}: {row.ScopeName}"),
                ("Review date", ServerTextCulture.Date(row.ReviewDate)),
                ("Comment", row.RejectedComment ?? ""),
            ])
            .Paragraph("If the risk still has to be accepted, request a new exception.")
            .SeePage(SiteLinks.RiskExceptions);
        return new NotificationCheckResult("BlueTrack: " + title, email.Text, $"Rejected at expiry, to {row.Email} ({dedupKey})", email.Html, dedupKey, [row.Email]);
    }

    /// <summary>A hash of the address (lower case), so the key stays within notification_log's 200 characters.</summary>
    public static string EmailHash(string email) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email.Trim().ToLower(CultureInfo.InvariantCulture))))[..32];
}
