using Dapper;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Data;

/// <summary>
/// Backs the Risk Exceptions list, approval worklist (Active only), and
/// overdue-review worklist (Active and past ReviewDate) pages, plus the
/// create/edit form (Design_Risk-Exception-Tracking.md), and the Account
/// Progress edit form's "link an existing exception" picker (accountKey
/// filter on GetListAsync).
/// </summary>
public sealed class RiskExceptionRepository(IDbConnectionFactory connectionFactory)
{
    private static readonly IReadOnlyDictionary<string, string> SortableColumns = new Dictionary<string, string>
    {
        ["exceptionID"] = "re.ExceptionID",
        ["scopeName"] = "ScopeName",
        ["approvedByName"] = "COALESCE(au.DisplayName, re.ApprovedByName)",
        ["approvalDate"] = "re.ApprovalDate",
        ["reviewDate"] = "re.ReviewDate",
        ["statusName"] = "des.StatusName",
        ["requestedByName"] = "ru.DisplayName"   // D-426
    };

    /// <summary>
    /// D-42: stacked filters (status/accountKey/scopeType) plus multi-column
    /// sort, validated against a fixed whitelist -- the requested sort
    /// field comes straight from the query string, so this is the
    /// SQL-injection guard, not just tidiness (same pattern as
    /// AccountProgressRepository).
    /// </summary>
    // D-124 Phase 3: the three GetListAsync-only filter conditions, shared
    // with GetFilteredCountAsync so the filtered-count query mirrors the
    // list query's own WHERE clause exactly.
    /// <summary>
    /// D-384: "Expired" finds the Active exceptions past their review date (before today's UTC date, as
    /// GetOverdueReviewAsync). D-427 retired the Expired status: those marked Expired became Rejected with reason
    /// Expiration, as do those rejected at expiry, so the filter also finds those.
    /// </summary>
    private const string StatusConditionSql = """
        (@StatusName IS NULL
             OR (@StatusName = 'Expired' AND ((des.StatusName = 'Rejected' AND re.RejectedReason = N'Expiration') OR (des.StatusName = 'Active' AND re.ReviewDate < CAST(SYSUTCDATETIME() AS DATE))))
             -- D-421: the overdue worklist's exact set: Active and past review (as GetOverdueReviewAsync).
             OR (@StatusName = 'Overdue' AND des.StatusName = 'Active' AND re.ReviewDate < CAST(SYSUTCDATETIME() AS DATE))
             -- D-426: the approval worklist: Pending, not asked for by the signed-in user, and not yet approved by them.
             OR (@StatusName = 'AwaitingMe' AND des.StatusName = 'Pending' AND @UserKey IS NOT NULL
                 AND (re.RequestedBy IS NULL OR re.RequestedBy <> @UserKey)
                 AND NOT EXISTS (SELECT 1 FROM web.risk_exception_approval rea WHERE rea.ExceptionKey = re.ExceptionKey AND rea.ApprovedBy = @UserKey))
             OR (@StatusName NOT IN ('Expired', 'Overdue', 'AwaitingMe') AND des.StatusName = @StatusName))
        """;

    private const string ListFilterConditionsSql = $"""
          AND {StatusConditionSql}
          AND (@AccountKey IS NULL OR re.AccountKey = @AccountKey)
          AND (@ScopeType IS NULL OR (CASE WHEN re.AccountKey IS NOT NULL THEN 'Account' ELSE 'Application' END) = @ScopeType)
        """;

    /// <summary>D-124 Phase 3: page/pageSize add SQL Server OFFSET/FETCH paging after the ORDER BY.</summary>
    public async Task<IReadOnlyList<RiskExceptionSummary>> GetListAsync(
        string? statusName = null,
        long? accountKey = null,
        string? scopeType = null,
        IReadOnlyList<(string Field, bool Descending)>? sortBy = null,
        int? page = null,
        int? pageSize = null,
        int? exportLimit = null,
        int? userKey = null,
        AccountScopeFilter? scope = null)
    {
        scope ??= AccountScopeFilter.None;
        using var connection = connectionFactory.Create();
        var (normalizedPage, normalizedPageSize) = PagingParams.Normalize(page, pageSize);
        // D-420: an export reads every matching row from the first, up to its row limit, not one page.
        if (exportLimit is { } limit) (normalizedPage, normalizedPageSize) = (1, limit);

        var sql = ListSqlBase + ListFilterConditionsSql + $"""
              AND {AccountScopeFilter.ExceptionSql("re")}
            ORDER BY {BuildOrderByClause(sortBy)}
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY
            """;

        var rows = await connection.QueryAsync<RiskExceptionSummary>(sql, scope.Parameters(new
        {
            StatusName = statusName,
            AccountKey = accountKey,
            ScopeType = scopeType,
            UserKey = userKey,
            Offset = PagingParams.Offset(normalizedPage, normalizedPageSize),
            PageSize = normalizedPageSize
        }));
        return rows.AsList();
    }

    /// <summary>D-121: the grand total row count with no filter applied -- backs the X-Total-Count response header on GetListAsync's own endpoint.</summary>
    public async Task<int> GetTotalCountAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<int>("SELECT COUNT(*) FROM web.risk_exception");
    }

    /// <summary>D-124 Phase 3: how many rows match GetListAsync's current filter (ignoring paging) -- backs the new X-Filtered-Count header, distinct from GetTotalCountAsync's unfiltered grand total.</summary>
    public async Task<int> GetFilteredCountAsync(string? statusName = null, long? accountKey = null, string? scopeType = null, int? userKey = null,
        AccountScopeFilter? scope = null)
    {
        using var connection = connectionFactory.Create();
        var sql = "SELECT COUNT(*)\n" + FromJoinSql + ListFilterConditionsSql + $"\n  AND {AccountScopeFilter.ExceptionSql("re")}";
        return await connection.QuerySingleAsync<int>(sql, (scope ?? AccountScopeFilter.None).Parameters(
            new { StatusName = statusName, AccountKey = accountKey, ScopeType = scopeType, UserKey = userKey }));
    }

    private static string BuildOrderByClause(IReadOnlyList<(string Field, bool Descending)>? sortBy)
    {
        if (sortBy is not { Count: > 0 })
        {
            return "re.ReviewDate ASC";
        }

        var clauses = sortBy
            .Where(s => SortableColumns.ContainsKey(s.Field))
            .Select(s => $"{SortableColumns[s.Field]} {(s.Descending ? "DESC" : "ASC")}")
            .ToList();

        return clauses.Count > 0 ? string.Join(", ", clauses) : "re.ReviewDate ASC";
    }

    public async Task<IReadOnlyList<RiskExceptionSummary>> GetActiveAsync()
    {
        using var connection = connectionFactory.Create();
        // ListSql's WHERE clause references @AccountKey too -- must supply
        // it even as null, or SQL Server rejects the batch with "Must
        // declare the scalar variable @AccountKey" (a real regression
        // introduced when D-77 added that filter here without updating
        // this caller, caught while testing D-42's Risk Exceptions sort).
        var rows = await connection.QueryAsync<RiskExceptionSummary>(ListSql, new { StatusName = "Active", AccountKey = (long?)null, UserKey = (int?)null });
        return rows.AsList();
    }

    public async Task<IReadOnlyList<RiskExceptionSummary>> GetOverdueReviewAsync()
    {
        using var connection = connectionFactory.Create();

        const string sql = ListSqlBase + """
              AND des.StatusName = 'Active'
              AND re.ReviewDate < CAST(SYSUTCDATETIME() AS DATE)
            ORDER BY re.ReviewDate
            """;

        var rows = await connection.QueryAsync<RiskExceptionSummary>(sql);
        return rows.AsList();
    }

    /// <summary>
    /// D-334: the Active exceptions an application's owner (dim_application.OwnerEmail) is emailed about: overdue for
    /// review (ReviewDate before today's UTC date in SQL Server, as GetOverdueReviewAsync) and, with
    /// <paramref name="reminderDays"/> above 0, due for review exactly that many days ahead. Application-scoped
    /// exceptions always; with <paramref name="includeAccountExceptions"/>, also single-account ones, through the
    /// account's own Application or its Safe's (D-238's two routes). An exception reaching two applications with
    /// different owners is listed for each. Applications without an owner email are left out.
    /// D-437: <paramref name="contacts"/> (Owner, Technical or Both) says whether the owner, the technical contact
    /// (TechnicalEmail) or both are emailed; a contact linked to a directory person who isn't Active (D-436) isn't.
    /// </summary>
    public async Task<IReadOnlyList<OwnerReviewRow>> GetOwnerReviewsAsync(bool includeAccountExceptions, int reminderDays, string contacts = "Owner")
    {
        using var connection = connectionFactory.Create();
        const string sql = """
            DECLARE @Today DATE = CAST(SYSUTCDATETIME() AS DATE);
            WITH ex AS (
                SELECT re.ExceptionKey, re.ExceptionID, re.ReviewDate, re.ApplicationKey, re.AccountKey,
                       CASE WHEN re.AccountKey IS NOT NULL THEN 'Account' ELSE 'Application' END AS ScopeType,
                       COALESCE(NULLIF(fa.UserName, ''), fa.AccountName, da.ApplicationName) AS ScopeName,
                       CASE WHEN re.ReviewDate < @Today THEN 'Overdue' ELSE 'DueSoon' END AS Kind
                FROM web.risk_exception re
                JOIN web.dim_exception_status des ON des.ExceptionStatusKey = re.ExceptionStatusKey
                LEFT JOIN dbo.fact_account fa ON fa.AccountKey = re.AccountKey
                LEFT JOIN web.dim_application da ON da.ApplicationKey = re.ApplicationKey
                WHERE des.StatusName = 'Active'
                  AND (re.ReviewDate < @Today OR (@ReminderDays > 0 AND re.ReviewDate = DATEADD(DAY, @ReminderDays, @Today)))
                  AND (re.ApplicationKey IS NOT NULL OR @IncludeAccounts = 1)
            ),
            owned AS (
                SELECT ExceptionKey, ApplicationKey FROM ex WHERE ApplicationKey IS NOT NULL
                UNION
                SELECT ex.ExceptionKey, ds.ApplicationKey
                FROM ex JOIN dbo.fact_account fa ON fa.AccountKey = ex.AccountKey JOIN dbo.dim_safe ds ON ds.SafeKey = fa.SafeKey
                WHERE ds.ApplicationKey IS NOT NULL
                UNION
                SELECT ex.ExceptionKey, fap.ApplicationKey
                FROM ex JOIN dbo.fact_account_progress fap ON fap.AccountKey = ex.AccountKey
                WHERE fap.ApplicationKey IS NOT NULL
            ),
            contact AS (
                SELECT ApplicationKey, ApplicationName, OwnerEmail AS Email, OwnerName AS Name, OwnerPersonKey AS PersonKey, 'Owner' AS ContactRole
                FROM web.dim_application WHERE @Contacts IN ('Owner', 'Both')
                UNION ALL
                SELECT ApplicationKey, ApplicationName, TechnicalEmail, TechnicalName, TechnicalPersonKey, 'Technical'
                FROM web.dim_application WHERE @Contacts IN ('Technical', 'Both')
            )
            SELECT LTRIM(RTRIM(c.Email)) AS OwnerEmail, c.Name AS OwnerName, c.ApplicationName, c.ContactRole,
                   ex.ExceptionKey, ex.ExceptionID, ex.ScopeType, ex.ScopeName, ex.ReviewDate, ex.Kind
            FROM ex
            JOIN owned o ON o.ExceptionKey = ex.ExceptionKey
            JOIN contact c ON c.ApplicationKey = o.ApplicationKey
            LEFT JOIN web.directory_person dp ON dp.DirectoryPersonKey = c.PersonKey
            WHERE NULLIF(LTRIM(RTRIM(c.Email)), '') IS NOT NULL
              AND (c.PersonKey IS NULL OR dp.DirectoryState = N'Active')
            ORDER BY OwnerEmail, ex.ReviewDate, ex.ExceptionID, c.ApplicationName, c.ContactRole
            """;
        var rows = await connection.QueryAsync<OwnerReviewRow>(sql,
            new { IncludeAccounts = includeAccountExceptions, ReminderDays = reminderDays, Contacts = contacts });
        return rows.AsList();
    }

    /// <summary>
    /// D-437: the Active exceptions scoped to one account that are overdue for review, for that account's owner (a
    /// directory person who is Active and has an email address). OwnerEmail is the person's; ContactRole is
    /// "AccountOwner"; ApplicationName is empty.
    /// </summary>
    public async Task<IReadOnlyList<OwnerReviewRow>> GetAccountOwnerReviewsAsync()
    {
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<OwnerReviewRow>($"""
            SELECT LTRIM(RTRIM(dp.Email)) AS OwnerEmail, dp.DisplayName AS OwnerName, N'' AS ApplicationName, 'AccountOwner' AS ContactRole,
                   re.ExceptionKey, re.ExceptionID, 'Account' AS ScopeType,
                   COALESCE(NULLIF(fa.UserName, ''), fa.AccountName) AS ScopeName, re.ReviewDate, 'Overdue' AS Kind
            FROM web.risk_exception re
            JOIN web.dim_exception_status des ON des.ExceptionStatusKey = re.ExceptionStatusKey
            JOIN dbo.fact_account fa ON fa.AccountKey = re.AccountKey
            JOIN dbo.fact_account_progress fap ON fap.AccountKey = re.AccountKey
            {BlueTrack.Api.Notifications.AccountOwners.PersonJoinSql}
            WHERE des.StatusName = 'Active' AND fa.IsDeleted = 0
              AND re.ReviewDate < CAST(SYSUTCDATETIME() AS DATE)
            ORDER BY OwnerEmail, re.ReviewDate, re.ExceptionID
            """);
        return rows.AsList();
    }

    /// <summary>
    /// UI review W3-4: the accounts an application-scoped exception covers, the same two routes as
    /// web.vw_account_application_exception (the account's Safe belongs to the application, or the account itself was given
    /// it), not deleted, whatever the exception's status. At most <paramref name="limit"/>, with the full count.
    /// Null when there is no such exception; empty when it is scoped to one account.
    /// </summary>
    public async Task<(IReadOnlyList<CoveredAccount> Accounts, int Total)?> GetCoveredAccountsAsync(int exceptionKey, int limit)
    {
        using var connection = connectionFactory.Create();
        var exists = await connection.QuerySingleAsync<int>("SELECT COUNT(*) FROM web.risk_exception WHERE ExceptionKey = @ExceptionKey", new { ExceptionKey = exceptionKey });
        if (exists == 0) return null;
        var applicationKey = await connection.QuerySingleAsync<int?>("SELECT ApplicationKey FROM web.risk_exception WHERE ExceptionKey = @ExceptionKey", new { ExceptionKey = exceptionKey });
        if (applicationKey is null) return (Array.Empty<CoveredAccount>(), 0);

        const string from = """
            FROM dbo.fact_account fa
            LEFT JOIN dbo.dim_safe ds ON ds.SafeKey = fa.SafeKey
            LEFT JOIN dbo.fact_account_progress fap ON fap.AccountKey = fa.AccountKey
            WHERE fa.IsDeleted = 0 AND (ds.ApplicationKey = @ApplicationKey OR fap.ApplicationKey = @ApplicationKey)
            """;
        var total = await connection.QuerySingleAsync<int>("SELECT COUNT(*) " + from, new { ApplicationKey = applicationKey });
        var rows = await connection.QueryAsync<CoveredAccount>(
            "SELECT TOP (@Limit) fa.AccountKey, fa.AccountName, fa.UserName, fa.Address, ds.SafeKey, ds.SafeName " + from + " ORDER BY fa.AccountName, fa.AccountKey",
            new { ApplicationKey = applicationKey, Limit = limit });
        return (rows.AsList(), total);
    }

    public async Task<RiskExceptionDetail?> GetByKeyAsync(int exceptionKey)
    {
        using var connection = connectionFactory.Create();

        const string sql = """
            SELECT re.ExceptionKey, re.ExceptionID, re.AccountKey, re.ApplicationKey,
                   COALESCE(NULLIF(fa.UserName, ''), fa.AccountName) AS AccountName, fa.Address AS AccountAddress, da.ApplicationName,
                   rev.RevokedByName, rev.RevokedAt, rev.RevokeReason,
                   re.Justification, re.ApprovedBy, COALESCE(au.DisplayName, re.ApprovedByName) AS ApprovedByName,
                   re.ApprovalDate, re.ReviewDate, des.StatusName, re.ExternalTicketReference,
                   re.SourceTool, re.SourceExceptionId, re.SourceUrl, iu.DisplayName AS ImportedByName, re.ImportedDate,
                   re.RequestedBy, ru.DisplayName AS RequestedByName, re.RequestedAt, re.ApprovalsRequired, re.ApplyToAccountOnApproval,
                   rj.DisplayName AS RejectedByName, re.RejectedAt, re.RejectedReason, re.RejectedComment
            FROM web.risk_exception re
            JOIN web.dim_exception_status des ON des.ExceptionStatusKey = re.ExceptionStatusKey
            LEFT JOIN dbo.fact_account fa ON fa.AccountKey = re.AccountKey
            LEFT JOIN web.dim_application da ON da.ApplicationKey = re.ApplicationKey
            LEFT JOIN web.app_user au ON au.UserKey = re.ApprovedBy
            LEFT JOIN web.app_user iu ON iu.UserKey = re.ImportedBy
            LEFT JOIN web.app_user ru ON ru.UserKey = re.RequestedBy
            LEFT JOIN web.app_user rj ON rj.UserKey = re.RejectedBy
            OUTER APPLY (
                SELECT TOP (1) ru.DisplayName AS RevokedByName, ae.OccurredAt AS RevokedAt, ae.Reason AS RevokeReason
                FROM web.audit_event ae
                JOIN web.dim_audit_event_type aet ON aet.AuditEventTypeKey = ae.AuditEventTypeKey AND aet.EventTypeName = 'ExceptionRevoked'
                LEFT JOIN web.app_user ru ON ru.UserKey = ae.PerformedByUserKey
                WHERE des.StatusName = 'Revoked' AND ae.EntityName = 'risk_exception' AND ae.EntityKey = CAST(re.ExceptionKey AS NVARCHAR(100))
                ORDER BY ae.OccurredAt DESC, ae.AuditEventKey DESC
            ) rev
            WHERE re.ExceptionKey = @ExceptionKey
            """;

        var detail = await connection.QuerySingleOrDefaultAsync<RiskExceptionDetail>(sql, new { ExceptionKey = exceptionKey });
        if (detail is not null)
        {
            detail.Approvals = (await connection.QueryAsync<RiskExceptionApproval>("""
                SELECT a.ApprovedBy, u.DisplayName AS ApprovedByName, a.ApprovedAt, a.Comment
                FROM web.risk_exception_approval a
                LEFT JOIN web.app_user u ON u.UserKey = a.ApprovedBy
                WHERE a.ExceptionKey = @ExceptionKey
                ORDER BY a.ApprovedAt, a.ExceptionApprovalKey
                """, new { ExceptionKey = exceptionKey })).AsList();
        }
        return detail;
    }

    /// <summary>
    /// Creates a new exception, assigning the next ExceptionID per the org's configured numbering scheme (D-17).
    /// D-426: with <paramref name="approvalsRequired"/> 0 it is Active at once, approved by its requester (as before);
    /// otherwise it is Pending, needing that many approvals, and <paramref name="applyToAccount"/> says whether its
    /// account is set to Risk Accepted / Excluded on the final approval. Caller (RiskExceptionsController) is
    /// responsible for validating that exactly one of AccountKey/ApplicationKey is set before calling this.
    /// </summary>
    public async Task<int> CreateAsync(CreateRiskExceptionRequest request, int requestedByUserKey, int approvalsRequired = 0, bool applyToAccount = false)
    {
        using var connection = connectionFactory.Create();

        var exceptionId = await NextExceptionIdAsync(connection);
        var active = approvalsRequired == 0;

        const string insertSql = """
            INSERT INTO web.risk_exception
                (ExceptionID, AccountKey, ApplicationKey, Justification, ApprovedBy, ApprovalDate, ReviewDate, ExceptionStatusKey, ExternalTicketReference,
                 RequestedBy, RequestedAt, ApprovalsRequired, ApplyToAccountOnApproval)
            OUTPUT inserted.ExceptionKey
            SELECT @ExceptionID, @AccountKey, @ApplicationKey, @Justification, @ApprovedBy, @ApprovalDate, @ReviewDate,
                   (SELECT ExceptionStatusKey FROM web.dim_exception_status WHERE StatusName = @StatusName), @ExternalTicketReference,
                   @RequestedBy, SYSUTCDATETIME(), @ApprovalsRequired, @ApplyToAccount
            """;

        return await connection.QuerySingleAsync<int>(insertSql, new
        {
            ExceptionID = exceptionId,
            request.AccountKey,
            request.ApplicationKey,
            request.Justification,
            ApprovedBy = active ? requestedByUserKey : (int?)null,
            ApprovalDate = active ? DateTime.UtcNow.Date : (DateTime?)null,
            request.ReviewDate,
            StatusName = active ? "Active" : "Pending",
            request.ExternalTicketReference,
            RequestedBy = requestedByUserKey,
            ApprovalsRequired = approvalsRequired,
            ApplyToAccount = !active && applyToAccount && request.AccountKey is not null
        });
    }

    /// <summary>
    /// D-426: changes a Pending or Rejected exception's own fields, deletes its approvals and makes it Pending again
    /// (a Rejected one loses its rejection; the audit log keeps both). Only when it is still in
    /// <paramref name="expectedStatus"/>, so a decision made meanwhile isn't overwritten. Returns how many approvals
    /// were removed, or null when the exception was no longer in that status.
    /// </summary>
    public async Task<int?> EditAsync(int exceptionKey, EditRiskExceptionRequest request, string expectedStatus)
    {
        using var connection = connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();
        var updated = await connection.ExecuteAsync("""
            UPDATE re
            SET Justification = @Justification, ReviewDate = @ReviewDate, ExternalTicketReference = @ExternalTicketReference,
                ExceptionStatusKey = (SELECT ExceptionStatusKey FROM web.dim_exception_status WHERE StatusName = 'Pending'),
                RejectedBy = NULL, RejectedAt = NULL, RejectedReason = NULL, RejectedComment = NULL
            FROM web.risk_exception re
            JOIN web.dim_exception_status des ON des.ExceptionStatusKey = re.ExceptionStatusKey
            WHERE re.ExceptionKey = @ExceptionKey AND des.StatusName = @ExpectedStatus
            """, new { ExceptionKey = exceptionKey, request.Justification, request.ReviewDate, request.ExternalTicketReference, ExpectedStatus = expectedStatus }, transaction);
        if (updated == 0)
        {
            transaction.Rollback();
            return null;
        }
        var cleared = await connection.ExecuteAsync("DELETE FROM web.risk_exception_approval WHERE ExceptionKey = @ExceptionKey",
            new { ExceptionKey = exceptionKey }, transaction);
        transaction.Commit();
        return cleared;
    }

    /// <summary>D-426: the outcome of one approval.</summary>
    public sealed record ApproveOutcome(bool Recorded, int ApprovalCount, int ApprovalsRequired, bool BecameActive);

    /// <summary>
    /// D-426: records <paramref name="userKey"/>'s approval of a Pending exception they didn't request and haven't
    /// approved, then, if that makes the number it needs, makes it Active with them as its approver and today as its
    /// approval date. One transaction that first takes an update lock on the exception's row, so approvals and
    /// rejections of one exception run one at a time: two approvers at once can't both record the last approval, and
    /// an exception rejected meanwhile isn't approved. Recorded is false when nothing was.
    /// </summary>
    public async Task<ApproveOutcome> ApproveAsync(int exceptionKey, int userKey, string? comment)
    {
        using var connection = connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();
        await connection.ExecuteAsync("SELECT ExceptionKey FROM web.risk_exception WITH (UPDLOCK, ROWLOCK) WHERE ExceptionKey = @ExceptionKey",
            new { ExceptionKey = exceptionKey }, transaction);
        var inserted = await connection.ExecuteAsync("""
            INSERT INTO web.risk_exception_approval (ExceptionKey, ApprovedBy, Comment)
            SELECT re.ExceptionKey, @UserKey, @Comment
            FROM web.risk_exception re
            JOIN web.dim_exception_status des ON des.ExceptionStatusKey = re.ExceptionStatusKey
            WHERE re.ExceptionKey = @ExceptionKey AND des.StatusName = 'Pending'
              AND (re.RequestedBy IS NULL OR re.RequestedBy <> @UserKey)
              AND NOT EXISTS (SELECT 1 FROM web.risk_exception_approval a WHERE a.ExceptionKey = re.ExceptionKey AND a.ApprovedBy = @UserKey)
            """, new { ExceptionKey = exceptionKey, UserKey = userKey, Comment = comment }, transaction);
        if (inserted == 0)
        {
            transaction.Rollback();
            return new ApproveOutcome(false, 0, 0, false);
        }
        var becameActive = await connection.ExecuteAsync("""
            UPDATE re
            SET ExceptionStatusKey = (SELECT ExceptionStatusKey FROM web.dim_exception_status WHERE StatusName = 'Active'),
                ApprovedBy = @UserKey, ApprovalDate = CAST(SYSUTCDATETIME() AS DATE)
            FROM web.risk_exception re
            JOIN web.dim_exception_status des ON des.ExceptionStatusKey = re.ExceptionStatusKey
            WHERE re.ExceptionKey = @ExceptionKey AND des.StatusName = 'Pending'
              AND (SELECT COUNT(*) FROM web.risk_exception_approval a WHERE a.ExceptionKey = re.ExceptionKey) >= re.ApprovalsRequired
            """, new { ExceptionKey = exceptionKey, UserKey = userKey }, transaction) > 0;
        var counts = await connection.QuerySingleAsync<(int Count, int Required)>("""
            SELECT (SELECT COUNT(*) FROM web.risk_exception_approval a WHERE a.ExceptionKey = re.ExceptionKey), CAST(re.ApprovalsRequired AS INT)
            FROM web.risk_exception re WHERE re.ExceptionKey = @ExceptionKey
            """, new { ExceptionKey = exceptionKey }, transaction);
        transaction.Commit();
        return new ApproveOutcome(true, counts.Count, counts.Required, becameActive);
    }

    /// <summary>D-426: rejects a Pending exception, recording who, when, why and their comment. False when it was no longer Pending.</summary>
    public async Task<bool> RejectAsync(int exceptionKey, int userKey, string reason, string comment)
    {
        using var connection = connectionFactory.Create();
        return await connection.ExecuteAsync("""
            UPDATE re
            SET ExceptionStatusKey = (SELECT ExceptionStatusKey FROM web.dim_exception_status WHERE StatusName = 'Rejected'),
                RejectedBy = @UserKey, RejectedAt = SYSUTCDATETIME(), RejectedReason = @Reason, RejectedComment = @Comment
            FROM web.risk_exception re
            JOIN web.dim_exception_status des ON des.ExceptionStatusKey = re.ExceptionStatusKey
            WHERE re.ExceptionKey = @ExceptionKey AND des.StatusName = 'Pending'
            """, new { ExceptionKey = exceptionKey, UserKey = userKey, Reason = reason, Comment = comment }) > 0;
    }

    /// <summary>D-426: the approval settings on Global Application Configuration.</summary>
    public async Task<RiskExceptionApprovalSettings> GetApprovalSettingsAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<RiskExceptionApprovalSettings>(
            "SELECT CAST(ExceptionApprovalsRequired AS INT) AS ApprovalsRequired, RejectedExceptionsCanResubmit AS RejectedCanResubmit FROM web.app_config");
    }

    /// <summary>D-17: takes the next number in the configured ExceptionID pattern.</summary>
    private static async Task<string> NextExceptionIdAsync(System.Data.IDbConnection connection)
    {
        var config = await connection.QuerySingleAsync<ExceptionIdConfig>("""
            UPDATE web.app_config
            SET ExceptionIdNextSequence = CASE WHEN ExceptionIdSequenceYear = @CurrentYear THEN ExceptionIdNextSequence + 1 ELSE 1 END,
                ExceptionIdSequenceYear = @CurrentYear
            OUTPUT inserted.ExceptionIdPattern, inserted.ExceptionIdNextSequence
            """, new { CurrentYear = DateTime.UtcNow.Year });
        return ExceptionIdGenerator.Generate(config.ExceptionIdPattern, DateTime.UtcNow.Year, config.ExceptionIdNextSequence);
    }

    /// <summary>
    /// D-183: an exception imported from another tool. It gets a BlueTrack
    /// ExceptionID (the configured pattern) and keeps the source's own ID,
    /// tool, link, approver name and dates. Returns the key and the new ID.
    /// </summary>
    public async Task<(int ExceptionKey, string ExceptionId)> CreateImportedAsync(ImportedRiskException exception, int importedByUserKey)
    {
        using var connection = connectionFactory.Create();
        var exceptionId = await NextExceptionIdAsync(connection);
        var key = await connection.QuerySingleAsync<int>("""
            INSERT INTO web.risk_exception
                (ExceptionID, AccountKey, ApplicationKey, Justification, ApprovedBy, ApprovedByName, ApprovalDate, ReviewDate,
                 ExceptionStatusKey, ExternalTicketReference, SourceTool, SourceExceptionId, SourceUrl, ImportedBy, ImportedDate,
                 RejectedReason, RejectedComment)
            OUTPUT inserted.ExceptionKey
            SELECT @ExceptionID, @AccountKey, @ApplicationKey, @Justification, NULL, @ApprovedByName, @ApprovalDate, @ReviewDate,
                   (SELECT ExceptionStatusKey FROM web.dim_exception_status WHERE StatusName = @StatusName),
                   @ExternalTicketReference, @SourceTool, @SourceExceptionId, @SourceUrl, @ImportedBy, SYSUTCDATETIME(),
                   -- D-427: the import's Expired is stored as Rejected with reason Expiration.
                   CASE WHEN @StatusName = 'Rejected' THEN N'Expiration' END,
                   CASE WHEN @StatusName = 'Rejected' THEN N'Imported as Expired.' END
            """, new
        {
            ExceptionID = exceptionId,
            exception.AccountKey,
            exception.ApplicationKey,
            exception.Justification,
            exception.ApprovedByName,
            exception.ApprovalDate,
            exception.ReviewDate,
            exception.StatusName,
            exception.ExternalTicketReference,
            exception.SourceTool,
            exception.SourceExceptionId,
            exception.SourceUrl,
            ImportedBy = importedByUserKey
        });
        return (key, exceptionId);
    }

    /// <summary>D-183: the BlueTrack ExceptionID already imported for this source tool + ID, if any.</summary>
    public async Task<string?> FindBySourceAsync(string sourceTool, string sourceExceptionId)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<string>(
            "SELECT ExceptionID FROM web.risk_exception WHERE SourceTool = @sourceTool AND SourceExceptionId = @sourceExceptionId",
            new { sourceTool, sourceExceptionId });
    }

    /// <summary>
    /// D-183: active accounts whose username and address match exactly
    /// (ignoring case and surrounding spaces). Both are required: an
    /// account with no address is never matched (agreed 2026-10-09).
    /// </summary>
    public async Task<IReadOnlyList<long>> FindAccountKeysAsync(string userName, string address)
    {
        using var connection = connectionFactory.Create();
        return (await connection.QueryAsync<long>("""
            SELECT AccountKey FROM dbo.fact_account
            WHERE IsDeleted = 0 AND UPPER(LTRIM(RTRIM(UserName))) = UPPER(@userName)
              AND UPPER(LTRIM(RTRIM(Address))) = UPPER(@address)
            """, new { userName = userName.Trim(), address = address.Trim() })).AsList();
    }

    /// <summary>Re-approval (design's workflow step 4): extends ReviewDate without changing status.</summary>
    public async Task ExtendReviewAsync(int exceptionKey, DateTime newReviewDate)
    {
        using var connection = connectionFactory.Create();
        const string sql = "UPDATE web.risk_exception SET ReviewDate = @NewReviewDate WHERE ExceptionKey = @ExceptionKey";
        await connection.ExecuteAsync(sql, new { ExceptionKey = exceptionKey, NewReviewDate = newReviewDate });
    }

    /// <summary>
    /// Segregation-of-duties detective report (Option C): every historical
    /// case where the user who linked an exception's ExceptionKey onto an
    /// account's progress record (logged as a FieldEdit audit event on
    /// fact_account_progress) is the same user recorded as that exception's
    /// own ApprovedBy. Reported regardless of the enforcement toggle's
    /// current or past state -- built entirely from the audit trail
    /// AccountProgressController.Update already writes, no new schema
    /// needed for this piece.
    /// </summary>
    public async Task<IReadOnlyList<RiskExceptionSodViolation>> GetSegregationOfDutiesViolationsAsync()
    {
        using var connection = connectionFactory.Create();

        const string sql = """
            SELECT
                re.ExceptionKey,
                re.ExceptionID,
                fa.AccountKey,
                fa.AccountName,
                au.DisplayName AS UserDisplayName,
                ae.OccurredAt
            FROM web.audit_field_change afc
            JOIN web.audit_event ae   ON ae.AuditEventKey = afc.AuditEventKey
            JOIN dbo.fact_account fa   ON fa.AccountKey = TRY_CAST(ae.EntityKey AS BIGINT)
            JOIN web.risk_exception re  ON re.ExceptionKey = TRY_CAST(afc.NewValue AS INT)
            JOIN web.app_user au          ON au.UserKey = ae.PerformedByUserKey
            WHERE ae.EntityName = 'fact_account_progress'
              AND afc.FieldName = 'ExceptionKey'
              AND afc.NewValue IS NOT NULL
              -- D-426: any of its approvers, not only the last one.
              AND (ae.PerformedByUserKey = re.ApprovedBy
                   OR EXISTS (SELECT 1 FROM web.risk_exception_approval rea WHERE rea.ExceptionKey = re.ExceptionKey AND rea.ApprovedBy = ae.PerformedByUserKey))
            ORDER BY ae.OccurredAt DESC
            """;

        var rows = await connection.QueryAsync<RiskExceptionSodViolation>(sql);
        return rows.AsList();
    }

    /// <summary>Revocation (design's workflow step 4).</summary>
    public async Task RevokeAsync(int exceptionKey)
    {
        using var connection = connectionFactory.Create();
        const string sql = """
            UPDATE web.risk_exception
            SET ExceptionStatusKey = (SELECT ExceptionStatusKey FROM web.dim_exception_status WHERE StatusName = 'Revoked')
            WHERE ExceptionKey = @ExceptionKey
            """;
        await connection.ExecuteAsync(sql, new { ExceptionKey = exceptionKey });
    }

    private sealed record ExceptionIdConfig(string ExceptionIdPattern, int ExceptionIdNextSequence);

    // D-124 Phase 3: the FROM/JOIN/WHERE skeleton shared between ListSqlBase
    // (the SELECT-shaped query below) and GetFilteredCountAsync's own plain
    // COUNT(*) -- a COUNT needs no SELECT column list of its own.
    private const string FromJoinSql = """
        FROM web.risk_exception re
        JOIN web.dim_exception_status des ON des.ExceptionStatusKey = re.ExceptionStatusKey
        LEFT JOIN dbo.fact_account fa      ON fa.AccountKey = re.AccountKey
        LEFT JOIN web.dim_application da    ON da.ApplicationKey = re.ApplicationKey
        LEFT JOIN web.app_user au            ON au.UserKey = re.ApprovedBy
        LEFT JOIN web.app_user ru            ON ru.UserKey = re.RequestedBy
        WHERE 1 = 1
        """;

    private const string ListSqlBase = """
        SELECT
            re.ExceptionKey,
            re.ExceptionID,
            CASE WHEN re.AccountKey IS NOT NULL THEN 'Account' ELSE 'Application' END AS ScopeType,
            COALESCE(fa.AccountName, da.ApplicationName) AS ScopeName,
            re.AccountKey,
            re.ApplicationKey,
            re.Justification,
            COALESCE(au.DisplayName, re.ApprovedByName) AS ApprovedByName,
            re.ApprovalDate,
            re.ReviewDate,
            des.StatusName,
            re.ExternalTicketReference,
            re.SourceTool, re.SourceExceptionId, re.SourceUrl,
            ru.DisplayName AS RequestedByName,
            (SELECT COUNT(*) FROM web.risk_exception_approval rea WHERE rea.ExceptionKey = re.ExceptionKey) AS ApprovalCount,
            CAST(re.ApprovalsRequired AS INT) AS ApprovalsRequired
        """ + "\n" + FromJoinSql;

    private const string ListSql = ListSqlBase + $"""
          AND {StatusConditionSql}
          AND (@AccountKey IS NULL OR re.AccountKey = @AccountKey)
        ORDER BY re.ReviewDate
        """;

    /// <summary>D-190: "Select all matching" -- the keys of exceptions matching the list's filters, at most <paramref name="limit"/>.</summary>
    public async Task<IReadOnlyList<int>> GetFilteredKeysAsync(string? statusName, string? scopeType, int limit, int? userKey = null)
    {
        using var connection = connectionFactory.Create();
        var sql = "SELECT TOP (@Limit) re.ExceptionKey\n" + FromJoinSql + ListFilterConditionsSql + "\nORDER BY re.ExceptionID";
        return (await connection.QueryAsync<int>(sql, new { StatusName = statusName, AccountKey = (long?)null, ScopeType = scopeType, Limit = limit, UserKey = userKey })).AsList();
    }
}
