using Dapper;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Data;

/// <summary>
/// D-427: data for Risk Exception reminders and the rejection at expiry (RiskExceptionRemindersCheck,
/// RiskExceptionExpiryService). "Today" is SQL Server's UTC date, as the overdue rule (GetOverdueReviewAsync).
/// </summary>
public sealed class RiskExceptionExpiryRepository(IDbConnectionFactory connectionFactory)
{
    public const string ExpirationReason = "Expiration";
    public const string SystemUserExternalIdentifier = "S-1-0-0-exceptions";

    /// <summary>
    /// Who is emailed about an exception: its requester, its approvers (web.risk_exception_approval) and the approver
    /// of an older exception (ApprovedBy), each once, with an email address. Expects a CTE named ex (ExceptionKey, ...).
    /// D-437: with @AccountOwners = 1, also the owner of the account an exception is scoped to (a directory person who is
    /// Active and has an email address), AsAccountOwner = 1.
    /// </summary>
    private const string RecipientsSql = $$"""
        people AS (
            SELECT ex.ExceptionKey, re.RequestedBy AS UserKey FROM ex JOIN web.risk_exception re ON re.ExceptionKey = ex.ExceptionKey WHERE re.RequestedBy IS NOT NULL
            UNION
            SELECT ex.ExceptionKey, re.ApprovedBy FROM ex JOIN web.risk_exception re ON re.ExceptionKey = ex.ExceptionKey WHERE re.ApprovedBy IS NOT NULL
            UNION
            SELECT ex.ExceptionKey, rea.ApprovedBy FROM ex JOIN web.risk_exception_approval rea ON rea.ExceptionKey = ex.ExceptionKey
        )
        SELECT LTRIM(RTRIM(u.Email)) AS Email, u.DisplayName, ex.ExceptionKey, ex.ExceptionID, ex.ScopeType, ex.ScopeName,
               ex.ReviewDate, ex.RejectedComment, CAST(0 AS BIT) AS AsAccountOwner
        FROM ex
        JOIN people p ON p.ExceptionKey = ex.ExceptionKey
        JOIN web.app_user u ON u.UserKey = p.UserKey
        WHERE NULLIF(LTRIM(RTRIM(u.Email)), '') IS NOT NULL
        UNION ALL
        SELECT LTRIM(RTRIM(dp.Email)), dp.DisplayName, ex.ExceptionKey, ex.ExceptionID, ex.ScopeType, ex.ScopeName,
               ex.ReviewDate, ex.RejectedComment, CAST(1 AS BIT)
        FROM ex
        JOIN web.risk_exception re ON re.ExceptionKey = ex.ExceptionKey
        JOIN dbo.fact_account_progress fap ON fap.AccountKey = re.AccountKey
        {{BlueTrack.Api.Notifications.AccountOwners.PersonJoinSql}}
        WHERE @AccountOwners = 1
        ORDER BY Email, ReviewDate, ExceptionID, AsAccountOwner
        """;

    private const string ScopeColumnsSql = """
        CASE WHEN re.AccountKey IS NOT NULL THEN 'Account' ELSE 'Application' END AS ScopeType,
        COALESCE(NULLIF(fa.UserName, ''), fa.AccountName, da.ApplicationName) AS ScopeName
        """;

    public async Task<ExceptionExpirySettings> GetSettingsAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<ExceptionExpirySettings>("""
            SELECT ac.ExceptionReminderDays AS ReminderDays, ac.ExceptionExpiryAction AS Action, ac.ExceptionExpiryGraceDays AS GraceDays,
                   ac.ExceptionExpiryAccountStatusKey AS AccountStatusKey, ps.StatusName AS AccountStatusName
            FROM web.app_config ac
            LEFT JOIN dbo.dim_progress_status ps ON ps.StatusKey = ac.ExceptionExpiryAccountStatusKey
            """);
    }

    /// <summary>The 'BlueTrack Risk Exceptions (system)' user (94_BlueTrack_ExceptionExpiry.sql); null if it's missing.</summary>
    public async Task<int?> GetSystemUserKeyAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<int?>("""
            SELECT u.UserKey
            FROM web.app_user u
            JOIN web.identity_provider_config p ON p.ProviderKey = u.ProviderKey AND p.ProviderType = 'WindowsIntegrated'
            WHERE u.ExternalIdentifier = @SystemUserExternalIdentifier
            """, new { SystemUserExternalIdentifier });
    }

    /// <summary>Active exceptions whose review date is more than <paramref name="graceDays"/> days before today.</summary>
    public async Task<IReadOnlyList<ExpiringException>> GetDueForRejectionAsync(int graceDays)
    {
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<ExpiringException>("""
            SELECT re.ExceptionKey, re.ExceptionID, re.ReviewDate
            FROM web.risk_exception re
            JOIN web.dim_exception_status des ON des.ExceptionStatusKey = re.ExceptionStatusKey
            WHERE des.StatusName = 'Active'
              AND re.ReviewDate < DATEADD(DAY, -@GraceDays, CAST(SYSUTCDATETIME() AS DATE))
            ORDER BY re.ReviewDate, re.ExceptionKey
            """, new { GraceDays = graceDays });
        return rows.AsList();
    }

    /// <summary>
    /// Rejects one Active exception for Expiration and moves every account linked to it (fact_account_progress.ExceptionKey)
    /// to <paramref name="accountStatusKey"/>, removing the link, in one transaction. Null when the exception is no
    /// longer Active (someone extended or revoked it meanwhile); otherwise the accounts moved, with their old status.
    /// </summary>
    public async Task<IReadOnlyList<MovedAccount>?> RejectAtExpiryAsync(int exceptionKey, int systemUserKey, string comment, int accountStatusKey)
    {
        using var connection = connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();
        var rejected = await connection.ExecuteAsync("""
            UPDATE re
            SET ExceptionStatusKey = (SELECT ExceptionStatusKey FROM web.dim_exception_status WHERE StatusName = 'Rejected'),
                RejectedBy = @UserKey, RejectedAt = SYSUTCDATETIME(), RejectedReason = @Reason, RejectedComment = @Comment
            FROM web.risk_exception re WITH (UPDLOCK, ROWLOCK)
            JOIN web.dim_exception_status des ON des.ExceptionStatusKey = re.ExceptionStatusKey
            WHERE re.ExceptionKey = @ExceptionKey AND des.StatusName = 'Active'
            """, new { ExceptionKey = exceptionKey, UserKey = systemUserKey, Reason = ExpirationReason, Comment = comment }, transaction);
        if (rejected == 0)
        {
            transaction.Rollback();
            return null;
        }

        // As AccountProgressRepository.UpdateAsync: a status change clears the archive rule's marks.
        var moved = await connection.QueryAsync<MovedAccount>("""
            DECLARE @Archived INT = (SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = N'Archived');
            UPDATE dbo.fact_account_progress
            SET CurrentStatusKey = @StatusKey, ExceptionKey = NULL, LastUpdated = SYSUTCDATETIME(),
                ArchiveRuleExempt = CASE WHEN CurrentStatusKey = @Archived AND @StatusKey <> @Archived THEN 1
                                         WHEN @StatusKey = @Archived THEN 0 ELSE ArchiveRuleExempt END,
                ArchivedByRuleKey = CASE WHEN CurrentStatusKey = @StatusKey THEN ArchivedByRuleKey END,
                ArchivedAt = CASE WHEN CurrentStatusKey = @StatusKey THEN ArchivedAt END
            OUTPUT deleted.AccountKey, deleted.CurrentStatusKey AS OldStatusKey
            WHERE ExceptionKey = @ExceptionKey
            """, new { ExceptionKey = exceptionKey, StatusKey = accountStatusKey }, transaction);
        transaction.Commit();
        return moved.AsList();
    }

    /// <summary>The requesters and approvers of Active exceptions whose review date is one of <paramref name="days"/> days from today.</summary>
    public async Task<IReadOnlyList<ExceptionRecipientRow>> GetReminderRowsAsync(IReadOnlyList<int> days, bool accountOwners = false)
    {
        if (days.Count == 0) return [];
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<ExceptionRecipientRow>($"""
            DECLARE @Today DATE = CAST(SYSUTCDATETIME() AS DATE);
            WITH ex AS (
                SELECT re.ExceptionKey, re.ExceptionID, re.ReviewDate, CAST(NULL AS NVARCHAR(2000)) AS RejectedComment,
                       {ScopeColumnsSql}
                FROM web.risk_exception re
                JOIN web.dim_exception_status des ON des.ExceptionStatusKey = re.ExceptionStatusKey
                LEFT JOIN dbo.fact_account fa ON fa.AccountKey = re.AccountKey
                LEFT JOIN web.dim_application da ON da.ApplicationKey = re.ApplicationKey
                WHERE des.StatusName = 'Active' AND DATEDIFF(DAY, @Today, re.ReviewDate) IN @Days
            ),
            {RecipientsSql}
            """, new { Days = days, AccountOwners = accountOwners });
        return rows.AsList();
    }

    /// <summary>D-431: the Active exceptions due for review in one of <paramref name="days"/> days, whoever asked for them (Email empty).</summary>
    public async Task<IReadOnlyList<ExceptionRecipientRow>> GetDueForReminderAsync(IReadOnlyList<int> days)
    {
        if (days.Count == 0) return [];
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<ExceptionRecipientRow>($"""
            DECLARE @Today DATE = CAST(SYSUTCDATETIME() AS DATE);
            SELECT N'' AS Email, CAST(NULL AS NVARCHAR(300)) AS DisplayName, re.ExceptionKey, re.ExceptionID, re.ReviewDate,
                   CAST(NULL AS NVARCHAR(2000)) AS RejectedComment, {ScopeColumnsSql}
            FROM web.risk_exception re
            JOIN web.dim_exception_status des ON des.ExceptionStatusKey = re.ExceptionStatusKey
            LEFT JOIN dbo.fact_account fa ON fa.AccountKey = re.AccountKey
            LEFT JOIN web.dim_application da ON da.ApplicationKey = re.ApplicationKey
            WHERE des.StatusName = 'Active' AND DATEDIFF(DAY, @Today, re.ReviewDate) IN @Days
            ORDER BY re.ReviewDate, re.ExceptionID
            """, new { Days = days });
        return rows.AsList();
    }

    /// <summary>The requesters and approvers of exceptions rejected for Expiration since <paramref name="sinceUtc"/>.</summary>
    public async Task<IReadOnlyList<ExceptionRecipientRow>> GetRecentExpiryRejectionRowsAsync(DateTime sinceUtc, bool accountOwners = false)
    {
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<ExceptionRecipientRow>($"""
            WITH ex AS (
                SELECT re.ExceptionKey, re.ExceptionID, re.ReviewDate, re.RejectedComment,
                       {ScopeColumnsSql}
                FROM web.risk_exception re
                JOIN web.dim_exception_status des ON des.ExceptionStatusKey = re.ExceptionStatusKey
                LEFT JOIN dbo.fact_account fa ON fa.AccountKey = re.AccountKey
                LEFT JOIN web.dim_application da ON da.ApplicationKey = re.ApplicationKey
                WHERE des.StatusName = 'Rejected' AND re.RejectedReason = @Reason AND re.RejectedAt >= @SinceUtc
            ),
            {RecipientsSql}
            """, new { Reason = ExpirationReason, SinceUtc = sinceUtc, AccountOwners = accountOwners });
        return rows.AsList();
    }
}
