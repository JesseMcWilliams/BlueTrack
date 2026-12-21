using System.Globalization;
using BlueTrack.Api.Data;
using Dapper;

namespace BlueTrack.Api.Notifications;

/// <summary>One Risk Exception audit event and what an email about it needs (D-430).</summary>
public sealed class RiskExceptionEvent
{
    public long AuditEventKey { get; init; }
    public string EventTypeName { get; init; } = "";
    public DateTime OccurredAt { get; init; }
    public int? PerformedByUserKey { get; init; }
    public string? PerformedByName { get; init; }
    public string? Detail { get; init; }
    public string? Reason { get; init; }
    public int ExceptionKey { get; init; }
    public string? ExceptionID { get; init; }
    public string? Justification { get; init; }
    public DateTime? ReviewDate { get; init; }
    public string StatusName { get; init; } = "";
    public int ApprovalsRequired { get; init; }
    public int ApprovalCount { get; init; }
    public string? RequestedByName { get; init; }
    public string? RequestedByEmail { get; init; }
    public string? AccountName { get; init; }
    public string? ApplicationName { get; init; }
}

/// <summary>
/// D-430: reads the Risk Exception audit events (web.audit_event) that a type hasn't emailed yet. Each event is one
/// email (DedupKey <c>event:</c> plus the audit event key). Events older than <see cref="Lookback"/> are ignored, so
/// turning a type on doesn't send old news, and a long mail outage drops them.
/// </summary>
public sealed class RiskExceptionEventReader(IDbConnectionFactory connectionFactory)
{
    public static readonly TimeSpan Lookback = TimeSpan.FromHours(24);

    public static string DedupKeyFor(long auditEventKey) => "event:" + auditEventKey.ToString(CultureInfo.InvariantCulture);

    public async Task<IReadOnlyList<RiskExceptionEvent>> GetUnsentAsync(string notificationTypeName, IReadOnlyList<string> eventTypeNames)
    {
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<RiskExceptionEvent>("""
            SELECT e.AuditEventKey, t.EventTypeName, e.OccurredAt, e.PerformedByUserKey, pu.DisplayName AS PerformedByName,
                   e.Detail, e.Reason, re.ExceptionKey, re.ExceptionID, re.Justification, re.ReviewDate, st.StatusName,
                   re.ApprovalsRequired,
                   (SELECT COUNT(*) FROM web.risk_exception_approval a WHERE a.ExceptionKey = re.ExceptionKey) AS ApprovalCount,
                   ru.DisplayName AS RequestedByName, ru.Email AS RequestedByEmail,
                   fa.AccountName, da.ApplicationName
            FROM web.audit_event e
            JOIN web.dim_audit_event_type t ON t.AuditEventTypeKey = e.AuditEventTypeKey
            JOIN web.risk_exception re ON re.ExceptionKey = TRY_CAST(e.EntityKey AS INT)
            JOIN web.dim_exception_status st ON st.ExceptionStatusKey = re.ExceptionStatusKey
            LEFT JOIN web.app_user pu ON pu.UserKey = e.PerformedByUserKey
            LEFT JOIN web.app_user ru ON ru.UserKey = re.RequestedBy
            LEFT JOIN dbo.fact_account fa ON fa.AccountKey = re.AccountKey
            LEFT JOIN web.dim_application da ON da.ApplicationKey = re.ApplicationKey
            WHERE e.EntityName = N'risk_exception'
              AND t.EventTypeName IN @eventTypeNames
              AND e.OccurredAt >= DATEADD(MINUTE, -@lookbackMinutes, SYSUTCDATETIME())
              AND (pu.ExternalIdentifier IS NULL OR pu.ExternalIdentifier <> @systemUser)
              AND NOT EXISTS (
                  SELECT 1 FROM web.notification_log nl
                  JOIN web.dim_notification_type nt ON nt.NotificationTypeKey = nl.NotificationTypeKey
                  WHERE nt.NotificationTypeName = @notificationTypeName AND nl.DedupKey = CONCAT('event:', e.AuditEventKey))
            ORDER BY e.AuditEventKey
            """, new
        {
            notificationTypeName, eventTypeNames, lookbackMinutes = (int)Lookback.TotalMinutes,
            systemUser = RiskExceptionExpiryRepository.SystemUserExternalIdentifier
        });
        return rows.AsList();
    }

    /// <summary>
    /// The emails of the approvers whose approvals an edit cleared: the ExceptionApproved events for the exception
    /// after its previous request or edit and before this edit.
    /// </summary>
    public async Task<IReadOnlyList<string>> ClearedApproverEmailsAsync(int exceptionKey, long editAuditEventKey)
    {
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<string>("""
            DECLARE @since BIGINT = ISNULL((
                SELECT MAX(e.AuditEventKey) FROM web.audit_event e
                JOIN web.dim_audit_event_type t ON t.AuditEventTypeKey = e.AuditEventTypeKey
                WHERE e.EntityName = N'risk_exception' AND e.EntityKey = @entityKey
                  AND t.EventTypeName IN (N'ExceptionRequested', N'ExceptionEdited') AND e.AuditEventKey < @editKey), 0);
            SELECT DISTINCT u.Email
            FROM web.audit_event e
            JOIN web.dim_audit_event_type t ON t.AuditEventTypeKey = e.AuditEventTypeKey
            JOIN web.app_user u ON u.UserKey = e.PerformedByUserKey
            WHERE e.EntityName = N'risk_exception' AND e.EntityKey = @entityKey AND t.EventTypeName = N'ExceptionApproved'
              AND e.AuditEventKey > @since AND e.AuditEventKey < @editKey
              AND u.Email IS NOT NULL AND LTRIM(RTRIM(u.Email)) <> N''
            """, new { entityKey = exceptionKey.ToString(CultureInfo.InvariantCulture), editKey = editAuditEventKey });
        return rows.AsList();
    }

    /// <summary>The email about one event: what the exception covers, who asked, its review date and approvals, and a link to it.</summary>
    public static NotificationEmail Email(string heading, RiskExceptionEvent ev, string? siteUrl, TimeProvider timeProvider)
    {
        var covers = ev.AccountName is not null ? $"Account {ev.AccountName}" : ev.ApplicationName is not null ? $"Application {ev.ApplicationName}" : "";
        var facts = new List<(string, string)>
        {
            ("Exception", ev.ExceptionID ?? ev.ExceptionKey.ToString(CultureInfo.InvariantCulture)),
            ("For", covers),
            ("Requested by", ev.RequestedByName ?? ""),
            ("Review date", ev.ReviewDate is { } review ? Formatting.ServerTextCulture.Date(review) : ""),
            ("Status", ev.StatusName),
            ("Approvals", $"{NotificationEmail.Count(ev.ApprovalCount)} of {NotificationEmail.Count(ev.ApprovalsRequired)}"),
            ("When (server time)", NotificationEmail.ServerTime(ev.OccurredAt, timeProvider)),
            ("By", ev.PerformedByName ?? "")
        };
        var email = new NotificationEmail(heading, siteUrl).Facts(facts);
        if (!string.IsNullOrWhiteSpace(ev.Justification)) email.Heading("Justification").Paragraph(ev.Justification);
        return email;
    }

    public static SitePage Page(RiskExceptionEvent ev) =>
        new($"Risk Exceptions > {ev.ExceptionID ?? ev.ExceptionKey.ToString(CultureInfo.InvariantCulture)}",
            "/exceptions/" + ev.ExceptionKey.ToString(CultureInfo.InvariantCulture));

    public static string Name(RiskExceptionEvent ev) => ev.ExceptionID ?? $"exception {ev.ExceptionKey}";

    /// <summary>D-431: the type's recipients plus those limited to one of the exception's Applications.</summary>
    public static IReadOnlyList<string> WithLimited(IReadOnlyList<string> typeRecipients, IReadOnlyList<LimitedRecipient> limited,
        IReadOnlyDictionary<long, IReadOnlySet<int>> applications, int exceptionKey)
    {
        var recipients = new HashSet<string>(typeRecipients, StringComparer.OrdinalIgnoreCase);
        if (applications.TryGetValue(exceptionKey, out var apps))
            foreach (var recipient in limited.Where(r => r.Covers(apps))) recipients.Add(recipient.Email);
        return recipients.ToList();
    }
}

/// <summary>D-430: a Risk Exception requested, or a rejected one resubmitted: to approvers (the type's recipients, target role Approver at first).</summary>
public sealed class RiskExceptionRequestedCheck(RiskExceptionEventReader reader, NotificationRecipientResolver recipientResolver,
    ApplicationRecipients applicationRecipients, AppConfigRepository appConfigRepository, TimeProvider timeProvider) : INotificationCheck
{
    public const string TypeName = "RiskExceptionRequested";
    public string NotificationTypeName => TypeName;
    public TimeSpan Cooldown => TimeSpan.Zero;

    public async Task<IReadOnlyList<NotificationCheckResult>> EvaluateAsync()
    {
        var events = (await reader.GetUnsentAsync(TypeName, ["ExceptionRequested", "ExceptionEdited"]))
            .Where(e => e.EventTypeName == "ExceptionRequested" || (e.Detail ?? "").StartsWith("Resubmitted", StringComparison.Ordinal))
            .ToList();
        if (events.Count == 0) return [];
        var siteUrl = await appConfigRepository.GetSiteUrlAsync();
        var typeRecipients = await recipientResolver.ResolveAsync(TypeName);
        var limited = await applicationRecipients.GetAsync();
        var applications = await applicationRecipients.ForExceptionsAsync(events.Select(e => e.ExceptionKey));
        return events.Select(ev =>
        {
            // D-431: plus the recipients limited to one of the exception's Applications.
            var recipients = RiskExceptionEventReader.WithLimited(typeRecipients, limited, applications, ev.ExceptionKey);
            if (recipients.Count == 0) return null;
            var resubmitted = ev.EventTypeName == "ExceptionEdited";
            var heading = $"BlueTrack: Risk Exception {RiskExceptionEventReader.Name(ev)} {(resubmitted ? "resubmitted" : "requested")}, waiting for approval";
            var email = RiskExceptionEventReader.Email(heading, ev, siteUrl, timeProvider)
                .Paragraph("An approver who didn't request it can approve or reject it on its page, or on Risk Exceptions > Approval Worklist.")
                .SeePage(RiskExceptionEventReader.Page(ev), "to approve or reject it");
            return new NotificationCheckResult(heading, email.Text, $"{ev.EventTypeName} event {ev.AuditEventKey}", email.Html,
                RiskExceptionEventReader.DedupKeyFor(ev.AuditEventKey), recipients);
        }).OfType<NotificationCheckResult>().ToList();
    }
}

/// <summary>D-430: an approval or a rejection by an approver: to the requester (their email in BlueTrack). Rejections at expiry are RiskExceptionReminders'.</summary>
public sealed class RiskExceptionDecidedCheck(RiskExceptionEventReader reader, AppConfigRepository appConfigRepository, TimeProvider timeProvider) : INotificationCheck
{
    public const string TypeName = "RiskExceptionDecided";
    public string NotificationTypeName => TypeName;
    public TimeSpan Cooldown => TimeSpan.Zero;

    public async Task<IReadOnlyList<NotificationCheckResult>> EvaluateAsync()
    {
        // An exception created with 0 approvals required is audited as ExceptionApproved too ("Exception created"): not a decision.
        var events = (await reader.GetUnsentAsync(TypeName, ["ExceptionApproved", "ExceptionRejected"]))
            .Where(e => !string.IsNullOrWhiteSpace(e.RequestedByEmail))
            .Where(e => e.EventTypeName == "ExceptionRejected" || (e.Detail ?? "").Contains("approval ", StringComparison.Ordinal))
            .ToList();
        if (events.Count == 0) return [];
        var siteUrl = await appConfigRepository.GetSiteUrlAsync();
        return events.Select(ev =>
        {
            var rejected = ev.EventTypeName == "ExceptionRejected";
            var nowActive = !rejected && ev.ApprovalCount >= ev.ApprovalsRequired && ev.StatusName == "Active";
            var outcome = rejected ? "was rejected" : nowActive ? "was approved and is Active" : "has an approval";
            var heading = $"BlueTrack: your Risk Exception {RiskExceptionEventReader.Name(ev)} {outcome}";
            var email = RiskExceptionEventReader.Email(heading, ev, siteUrl, timeProvider);
            if (!string.IsNullOrWhiteSpace(ev.Reason)) email.Heading(rejected ? "Reason" : "Comment").Paragraph(ev.Reason);
            email.Paragraph(rejected
                    ? "It can't be linked to an account. If resubmitting is allowed, you can edit it on its page, which asks for approval again."
                    : nowActive ? "It can now be linked to the accounts it covers." : "It needs more approvals before it is Active.")
                .SeePage(RiskExceptionEventReader.Page(ev));
            return new NotificationCheckResult(heading, email.Text, $"{ev.EventTypeName} event {ev.AuditEventKey}", email.Html,
                RiskExceptionEventReader.DedupKeyFor(ev.AuditEventKey), [ev.RequestedByEmail!]);
        }).ToList();
    }
}

/// <summary>D-430: a Pending Risk Exception edited, which clears its approvals: to the approvers who had approved it and to the type's recipients.</summary>
public sealed class RiskExceptionEditedCheck(RiskExceptionEventReader reader, NotificationRecipientResolver recipientResolver,
    ApplicationRecipients applicationRecipients, AppConfigRepository appConfigRepository, TimeProvider timeProvider) : INotificationCheck
{
    public const string TypeName = "RiskExceptionEdited";
    public string NotificationTypeName => TypeName;
    public TimeSpan Cooldown => TimeSpan.Zero;

    public async Task<IReadOnlyList<NotificationCheckResult>> EvaluateAsync()
    {
        var events = (await reader.GetUnsentAsync(TypeName, ["ExceptionEdited"]))
            .Where(e => !(e.Detail ?? "").StartsWith("Resubmitted", StringComparison.Ordinal))
            .ToList();
        if (events.Count == 0) return [];
        var siteUrl = await appConfigRepository.GetSiteUrlAsync();
        var typeRecipients = await recipientResolver.ResolveAsync(TypeName);
        var limited = await applicationRecipients.GetAsync();
        var applications = await applicationRecipients.ForExceptionsAsync(events.Select(e => e.ExceptionKey));
        var results = new List<NotificationCheckResult>();
        foreach (var ev in events)
        {
            var recipients = new HashSet<string>(RiskExceptionEventReader.WithLimited(typeRecipients, limited, applications, ev.ExceptionKey), StringComparer.OrdinalIgnoreCase);
            foreach (var email in await reader.ClearedApproverEmailsAsync(ev.ExceptionKey, ev.AuditEventKey)) recipients.Add(email);
            if (recipients.Count == 0) continue;

            var heading = $"BlueTrack: Risk Exception {RiskExceptionEventReader.Name(ev)} was changed and needs approval again";
            var body = RiskExceptionEventReader.Email(heading, ev, siteUrl, timeProvider)
                .Paragraph($"It was edited while waiting for approval, so its approvals were cleared ({ev.Detail}). Each approver needs to approve it again.")
                .SeePage(RiskExceptionEventReader.Page(ev), "to see the change in its history and approve or reject it");
            results.Add(new NotificationCheckResult(heading, body.Text, $"ExceptionEdited event {ev.AuditEventKey}", body.Html,
                RiskExceptionEventReader.DedupKeyFor(ev.AuditEventKey), recipients.ToList()));
        }
        return results;
    }
}
