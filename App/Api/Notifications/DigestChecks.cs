using BlueTrack.Api.Data;
using BlueTrack.Api.Formatting;
using Dapper;

namespace BlueTrack.Api.Notifications;

/// <summary>
/// D-430: once a day, from the daily digest time, the accounts past their target remediation date and not complete
/// (as Reports > Overdue / At-Risk lists them). Nothing is sent when there are none. D-437: with Email account owners
/// on, each owner also gets their own overdue accounts.
/// </summary>
public sealed class RemediationOverdueCheck(
    NotificationRepository notificationRepository,
    IDbConnectionFactory connectionFactory,
    AppConfigRepository appConfigRepository,
    TimeProvider timeProvider,
    ApplicationRecipients applicationRecipients,
    AccountOwners accountOwners) : INotificationCheck
{
    public const string TypeName = "RemediationOverdue";
    public const int MaxListed = 100;
    public string NotificationTypeName => TypeName;
    public TimeSpan Cooldown => TimeSpan.Zero;   // Unused: the result has a DedupKey (the day).

    private sealed record Row(string AccountName, string? SafeName, string? ApplicationName, string? StageName, string? OwnerName, DateTime TargetRemediationDate, int Total);

    public async Task<IReadOnlyList<NotificationCheckResult>> EvaluateAsync()
    {
        var schedule = await notificationRepository.GetScheduleAsync();
        if (DigestSchedule.DailyDueKey(timeProvider.GetLocalNow().DateTime, schedule.DailyDigestTime) is not { } dueKey) return [];
        var dedupKey = $"overdue-{dueKey}";
        var siteUrl = await appConfigRepository.GetSiteUrlAsync();
        var results = new List<NotificationCheckResult>();
        if (!await notificationRepository.WasSentAsync(TypeName, dedupKey) && await BuildAsync(null, siteUrl, dedupKey) is { } all) results.Add(all);

        // D-431: each recipient limited to Applications gets their Applications' accounts only.
        foreach (var recipient in await applicationRecipients.GetAsync())
        {
            var key = ApplicationRecipients.DedupKeyFor(dedupKey, recipient.RecipientKey);
            if (await notificationRepository.WasSentAsync(TypeName, key)) continue;
            if (await BuildAsync(recipient.ApplicationKeys, siteUrl, key) is { } theirs)
                results.Add(theirs with { Subject = theirs.Subject + " (your Applications)", Recipients = [recipient.Email] });
        }

        // D-437: each account owner gets their own overdue accounts.
        if (await accountOwners.IsOnAsync(TypeName))
        {
            foreach (var owner in await GetOwnersAsync())
            {
                var key = AccountOwners.DedupKeyFor(dedupKey, owner.Email);
                if (await notificationRepository.WasSentAsync(TypeName, key)) continue;
                if (await BuildAsync(null, siteUrl, key, owner) is { } theirs)
                    results.Add(theirs with { Subject = theirs.Subject + " (your accounts)", Recipients = [owner.Email] });
            }
        }
        return results;
    }

    /// <summary>D-437: the emailable owners (one per address) of overdue accounts.</summary>
    private async Task<IReadOnlyList<(string Email, string? Name)>> GetOwnersAsync()
    {
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<(string Email, string? Name)>($$"""
            SELECT LTRIM(RTRIM(dp.Email)) AS Email, MIN(dp.DisplayName) AS Name
            FROM dbo.fact_account_progress fap
            JOIN dbo.fact_account fa ON fa.AccountKey = fap.AccountKey
            {{AccountOwners.PersonJoinSql}}
            WHERE {{OverdueSql}}
            GROUP BY LTRIM(RTRIM(dp.Email))
            ORDER BY Email
            """);
        return rows.AsList();
    }

    /// <summary>Not complete and past the target remediation date (ReportsRepository.GetOverdueAtRiskListAsync); fa and fap.</summary>
    private const string OverdueSql = """
        fa.IsDeleted = 0
          AND NOT EXISTS (SELECT 1 FROM dbo.vw_linked_feed_account l WHERE l.AccountKey = fa.AccountKey)
          AND fap.ActualCompletionDate IS NULL
          AND fap.TargetRemediationDate IS NOT NULL
          AND fap.TargetRemediationDate < CAST(SYSUTCDATETIME() AS DATE)
        """;

    private async Task<NotificationCheckResult?> BuildAsync(IReadOnlySet<int>? applicationKeys, string? siteUrl, string dedupKey, (string Email, string? Name)? owner = null)
    {
        using var connection = connectionFactory.Create();
        // The same rows as ReportsRepository.GetOverdueAtRiskListAsync, oldest target first; for a limited recipient
        // (D-431) only the accounts whose Safe or progress record belongs to one of their Applications; for an owner
        // (D-437) only the accounts whose owner is a person with their address.
        var rows = (await connection.QueryAsync<Row>($$"""
            SELECT TOP (@max) fa.AccountName, ds.SafeName, da.ApplicationName, stg.StageName, fap.OwnerName, fap.TargetRemediationDate,
                   COUNT(*) OVER () AS Total
            FROM dbo.fact_account_progress fap
            JOIN dbo.fact_account fa ON fa.AccountKey = fap.AccountKey
            LEFT JOIN dbo.dim_safe ds ON ds.SafeKey = fa.SafeKey
            LEFT JOIN web.dim_application da ON da.ApplicationKey = fap.ApplicationKey
            LEFT JOIN dbo.dim_blueprint_stage stg ON stg.StageKey = fap.CurrentStageKey
            WHERE {{OverdueSql}}
              AND (@owner IS NULL OR EXISTS (SELECT 1 FROM web.directory_person dp
                                             WHERE dp.DirectoryPersonKey = fap.OwnerPersonKey AND dp.DirectoryState = N'Active'
                                               AND LTRIM(RTRIM(dp.Email)) = @owner))
              AND (@apps IS NULL OR ds.ApplicationKey IN (SELECT CAST(value AS INT) FROM STRING_SPLIT(@apps, ','))
                                 OR fap.ApplicationKey IN (SELECT CAST(value AS INT) FROM STRING_SPLIT(@apps, ',')))
            ORDER BY fap.TargetRemediationDate, fa.AccountName
            """, new { max = MaxListed, apps = applicationKeys is null ? null : string.Join(',', applicationKeys), owner = owner?.Email })).ToList();
        if (rows.Count == 0) return null;

        var total = rows[0].Total;
        var heading = total == 1 ? "1 account is past its target remediation date" : $"{ServerTextCulture.Count(total)} accounts are past their target remediation date";
        var email = new NotificationEmail(heading, siteUrl);
        if (owner is { } o) email.Paragraph($"{AccountOwners.Greeting(o.Name)}, you get this email as the owner, in BlueTrack, of these accounts.");
        email.Paragraph("These accounts aren't complete and their target remediation date has passed, oldest first.")
            .Table(["Account", "Safe", "Application", "Stage", "Owner", "Target date"],
                rows.Select(r => (IReadOnlyList<string>)[r.AccountName, r.SafeName ?? "", r.ApplicationName ?? "", r.StageName ?? "", r.OwnerName ?? "",
                    ServerTextCulture.Date(r.TargetRemediationDate)]));
        if (total > rows.Count) email.Paragraph($"... and {ServerTextCulture.Count(total - rows.Count)} more.");
        email.SeePage(SiteLinks.OverdueAtRisk);
        return new NotificationCheckResult($"BlueTrack: {heading}", email.Text, $"{total} overdue ({dedupKey})", email.Html, dedupKey);
    }
}

/// <summary>
/// D-430: once a day, from the daily digest time, the Safes that started failing a Safe Access Policy
/// (dbo.safe_access_result) since the last such email, with the problems found. web.safe_access_failure_notified
/// remembers which Safe and policy pairs an email named, by its DedupKey: a pair counts as named only while that
/// email's claim is in web.notification_log, so a send that fails (and releases its claim) names them again next
/// time. A pair that passes again is forgotten, so failing again is news again. The first email lists every Safe
/// failing at the time.
/// </summary>
public sealed class SafeAccessPolicyFailingCheck(
    NotificationRepository notificationRepository,
    IDbConnectionFactory connectionFactory,
    AppConfigRepository appConfigRepository,
    TimeProvider timeProvider,
    ApplicationRecipients applicationRecipients) : INotificationCheck
{
    public const string TypeName = "SafeAccessPolicyFailing";
    public const int MaxListed = 100;
    public string NotificationTypeName => TypeName;
    public TimeSpan Cooldown => TimeSpan.Zero;

    private sealed record Row(int SafeKey, int SafeAccessPolicyKey, string SafeName, string PolicyName, string? Problems);

    public async Task<IReadOnlyList<NotificationCheckResult>> EvaluateAsync()
    {
        var schedule = await notificationRepository.GetScheduleAsync();
        if (DigestSchedule.DailyDueKey(timeProvider.GetLocalNow().DateTime, schedule.DailyDigestTime) is not { } dueKey) return [];
        var dedupKey = $"safeaccess-{dueKey}";
        if (await notificationRepository.WasSentAsync(TypeName, dedupKey)) return [];

        using var connection = connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();
        // Forget the pairs that pass again (or whose Safe or policy is gone).
        await connection.ExecuteAsync("""
            DELETE n FROM web.safe_access_failure_notified n
            WHERE NOT EXISTS (SELECT 1 FROM dbo.safe_access_result r
                              WHERE r.SafeKey = n.SafeKey AND r.SafeAccessPolicyKey = n.SafeAccessPolicyKey AND r.IsCompliant = 0)
            """, transaction: transaction);

        var rows = (await connection.QueryAsync<Row>("""
            SELECT r.SafeKey, r.SafeAccessPolicyKey, s.SafeName, p.PolicyName,
                   (SELECT STRING_AGG(CAST(pr.Problem AS NVARCHAR(MAX)), N'; ')
                    FROM dbo.safe_access_problem pr
                    JOIN web.safe_access_policy_rule ru ON ru.SafeAccessPolicyRuleKey = pr.SafeAccessPolicyRuleKey
                    WHERE pr.SafeKey = r.SafeKey AND ru.SafeAccessPolicyKey = r.SafeAccessPolicyKey) AS Problems
            FROM dbo.safe_access_result r
            JOIN dbo.dim_safe s ON s.SafeKey = r.SafeKey
            JOIN web.safe_access_policy p ON p.SafeAccessPolicyKey = r.SafeAccessPolicyKey
            WHERE r.IsCompliant = 0
              AND NOT EXISTS (
                  SELECT 1 FROM web.safe_access_failure_notified n
                  JOIN web.notification_log nl ON nl.DedupKey = n.DedupKey OR nl.DedupKey LIKE n.DedupKey + N'|%'
                  JOIN web.dim_notification_type nt ON nt.NotificationTypeKey = nl.NotificationTypeKey AND nt.NotificationTypeName = @TypeName
                  WHERE n.SafeKey = r.SafeKey AND n.SafeAccessPolicyKey = r.SafeAccessPolicyKey)
            ORDER BY s.SafeName, p.PolicyName
            """, new { TypeName }, transaction)).ToList();

        if (rows.Count > 0)
        {
            await connection.ExecuteAsync("""
                MERGE web.safe_access_failure_notified AS t
                USING (SELECT @SafeKey AS SafeKey, @SafeAccessPolicyKey AS SafeAccessPolicyKey) AS s
                   ON t.SafeKey = s.SafeKey AND t.SafeAccessPolicyKey = s.SafeAccessPolicyKey
                WHEN MATCHED THEN UPDATE SET DedupKey = @DedupKey, NotifiedAt = SYSUTCDATETIME()
                WHEN NOT MATCHED THEN INSERT (SafeKey, SafeAccessPolicyKey, DedupKey) VALUES (s.SafeKey, s.SafeAccessPolicyKey, @DedupKey);
                """, rows.Select(r => new { r.SafeKey, r.SafeAccessPolicyKey, DedupKey = dedupKey }), transaction);
        }
        transaction.Commit();
        if (rows.Count == 0) return [];

        var siteUrl = await appConfigRepository.GetSiteUrlAsync();
        var results = new List<NotificationCheckResult> { Build(rows, siteUrl, dedupKey) };

        // D-431: each recipient limited to Applications gets their Applications' Safes only. A pair counts as named
        // when the team's email or a limited recipient's was sent (the LIKE above).
        var limited = await applicationRecipients.GetAsync();
        if (limited.Count > 0)
        {
            var applications = await applicationRecipients.ForSafesAsync(rows.Select(r => r.SafeKey));
            foreach (var recipient in limited)
            {
                var theirs = ApplicationRecipients.RowsFor(recipient, rows, r => r.SafeKey, applications);
                if (theirs.Count == 0) continue;
                var result = Build(theirs, siteUrl, ApplicationRecipients.DedupKeyFor(dedupKey, recipient.RecipientKey));
                results.Add(result with { Subject = result.Subject + " (your Applications)", Recipients = [recipient.Email] });
            }
        }
        return results;
    }

    private static NotificationCheckResult Build(IReadOnlyList<Row> rows, string? siteUrl, string dedupKey)
    {
        var safes = rows.Select(r => r.SafeKey).Distinct().Count();
        var heading = safes == 1 ? "1 Safe started failing a Safe Access Policy" : $"{ServerTextCulture.Count(safes)} Safes started failing a Safe Access Policy";
        var email = new NotificationEmail(heading, siteUrl)
            .Paragraph("Since the last email, these Safes' members stopped matching a Safe Access Policy. Each stays off this email until it passes again.")
            .Table(["Safe", "Policy", "Problems"],
                rows.Take(MaxListed).Select(r => (IReadOnlyList<string>)[r.SafeName, r.PolicyName, r.Problems ?? ""]));
        if (rows.Count > MaxListed) email.Paragraph($"... and {ServerTextCulture.Count(rows.Count - MaxListed)} more.");
        email.SeePage(SafeAccessReport);
        return new NotificationCheckResult($"BlueTrack: {heading}", email.Text, $"{rows.Count} newly failing ({dedupKey})", email.Html, dedupKey);
    }

    public static readonly SitePage SafeAccessReport = new("Reports > Safe Access", "/reports/safe-access");
}
