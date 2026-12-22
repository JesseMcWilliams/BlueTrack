using Dapper;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Data;

/// <summary>
/// Backs the Account Progress list/grid page, including D-42's "multiple
/// simultaneous layers of sort and filter" (stacked filters plus
/// multi-column sort, applied together). Sort columns are validated
/// against a fixed whitelist (SortableColumns) rather than interpolating
/// the requested field name directly -- the field names themselves come
/// from the frontend's query string, so this is the SQL-injection guard,
/// not just a defensive nicety.
/// </summary>
public sealed class AccountProgressRepository(IDbConnectionFactory connectionFactory)
{
    private static readonly IReadOnlyDictionary<string, string> SortableColumns = new Dictionary<string, string>
    {
        ["accountName"] = "fa.AccountName",
        ["userName"] = "fa.UserName",
        ["address"] = "fa.Address",
        ["stageName"] = "stg.StageOrder",
        ["statusName"] = "sts.StatusName",
        ["riskLevelName"] = "rl.RiskOrder",
        ["ownerName"] = "fap.OwnerName",
        ["targetRemediationDate"] = "fap.TargetRemediationDate",
        ["actualCompletionDate"] = "fap.ActualCompletionDate",
        ["effectiveRiskScore"] = "ars.EffectiveRiskScore",
        ["riskScoreBandName"] = "band.RiskOrder",
        ["safeName"] = "sf.SafeName",   // D-308
        ["cpmStatus"] = "fa.CPMStatus",   // D-358
        ["autoManaged"] = "fa.AutoManaged",
        ["usedAs"] = "used.UseCount"   // D-390
    };

    // D-124 Phase 3: shared between GetSummaryListAsync and
    // GetFilteredCountAsync so the filtered-count query mirrors the list
    // query's own FROM/JOIN/WHERE exactly -- the only real difference is
    // paging/ORDER BY, which a COUNT doesn't need.
    private static readonly string FilterFromSql = $"""
        FROM dbo.fact_account_progress fap
        JOIN dbo.fact_account fa           ON fa.AccountKey = fap.AccountKey
        JOIN dbo.dim_blueprint_stage stg    ON stg.StageKey = fap.CurrentStageKey
        JOIN dbo.dim_progress_status sts     ON sts.StatusKey = fap.CurrentStatusKey
        LEFT JOIN dbo.dim_risk_level rl         ON rl.RiskLevelKey = fap.RiskLevelKey
        LEFT JOIN web.account_risk_score ars    ON ars.AccountKey = fa.AccountKey
        LEFT JOIN web.dim_risk_score_band band  ON ars.EffectiveRiskScore BETWEEN band.MinScore AND band.MaxScore
        LEFT JOIN web.account_deletion ad       ON ad.AccountKey = fa.AccountKey
        LEFT JOIN web.app_user adu              ON adu.UserKey = ad.DeletedBy
        JOIN dbo.dim_source_system ss           ON ss.SourceSystemKey = fa.SourceSystemKey
        OUTER APPLY (SELECT TOP (1) l.LinkedAccountKey FROM dbo.vw_linked_feed_account l WHERE l.AccountKey = fa.AccountKey) lnk
        LEFT JOIN dbo.fact_account lfa          ON lfa.AccountKey = lnk.LinkedAccountKey
        -- D-308: the account's Safe, shown, sortable and a filter (from the Safe's page).
        LEFT JOIN dbo.dim_safe sf               ON sf.SafeKey = fa.SafeKey
        -- D-436: the owner, when it is a directory person.
        LEFT JOIN web.directory_person op       ON op.DirectoryPersonKey = fap.OwnerPersonKey
        -- D-390: how many current accounts use this one as their logon or reconcile account.
        OUTER APPLY (SELECT COUNT(*) AS UseCount, ISNULL(SUM(CASE WHEN au.UseType = N'Logon' THEN 1 ELSE 0 END), 0) AS LogonUses
                     FROM dbo.vw_account_use au WHERE au.UsedAccountKey = fa.AccountKey) used
        -- D-185: deleted accounts are hidden unless asked for ("Show" or "Only").
        WHERE (CASE @DeletedFilter WHEN 'Show' THEN 1 WHEN 'Only' THEN fa.IsDeleted ELSE 1 - fa.IsDeleted END) = 1
          -- D-212: a feed account linked to a CyberArk account is hidden (the CyberArk one shows) unless asked for.
          AND (@LinkedFilter = 'Show' OR lnk.LinkedAccountKey IS NULL)
          AND (@StageName IS NULL OR stg.StageName = @StageName)
          AND (@StatusName IS NULL OR sts.StatusName = @StatusName)
          AND (@RiskLevelName IS NULL OR rl.RiskLevelName = @RiskLevelName)
          AND (@OwnerContains IS NULL OR fap.OwnerName LIKE '%' + @OwnerContains + '%')
          -- D-436: Directory (an Active directory person), Left (Disabled or NotFound), NotInDirectory (text only).
          AND (@OwnerState IS NULL OR (@OwnerState = 'Directory' AND op.DirectoryState = N'Active')
               OR (@OwnerState = 'Left' AND op.DirectoryState IN (N'Disabled', N'NotFound'))
               OR (@OwnerState = 'NotInDirectory' AND fap.OwnerPersonKey IS NULL AND NULLIF(LTRIM(RTRIM(fap.OwnerName)), N'') IS NOT NULL))
          -- D-438: Applications, business units and Safes (the Safe's page, the dashboard's filters).
          AND {AccountScopeFilter.Sql("fa", "fap")}
          -- D-407: the accounts on a target (account_target_map, any source): the target's own, and on its primary's page those of the targets linked to it (D-229).
          AND (@TargetKey IS NULL OR EXISTS (SELECT 1 FROM web.account_target_map tm LEFT JOIN web.vw_linked_target tl ON tl.TargetKey = tm.TargetKey
                                             WHERE tm.AccountKey = fa.AccountKey AND (tm.TargetKey = @TargetKey OR tl.PrimaryTargetKey = @TargetKey)))
          -- D-390: used as another account's logon account, reconcile account, or either.
          AND (@UsedAs IS NULL OR (@UsedAs = 'Any' AND used.UseCount > 0) OR (@UsedAs = 'Logon' AND used.LogonUses > 0)
               OR (@UsedAs = 'Reconcile' AND used.UseCount > used.LogonUses))
          AND (@SearchPattern IS NULL OR fa.UserName LIKE @SearchPattern OR fa.Address LIKE @SearchPattern OR fa.AccountName LIKE @SearchPattern)
          -- UI review W7-1: the KPI Summary's counts (D-143), so each count can open the accounts behind it.
          AND (@Kpi IS NULL OR @Kpi = 'total'
               -- D-298: Archived is out of scope too.
               OR (@Kpi = 'inScope'    AND sts.StatusName NOT IN ('Risk Accepted / Excluded', 'Archived'))
               -- D-284: each KPI counts from the stage marked with its milestone.
               OR (@Kpi = 'onboarded'  AND sts.StatusName NOT IN ('Risk Accepted / Excluded', 'Archived') AND stg.StageOrder >= dbo.fn_MilestoneStageOrder(N'Onboarded'))
               OR (@Kpi = 'managed'    AND sts.StatusName NOT IN ('Risk Accepted / Excluded', 'Archived') AND stg.StageOrder >= dbo.fn_MilestoneStageOrder(N'Managed'))
               OR (@Kpi = 'archived'   AND sts.StatusName = 'Archived')
               OR (@Kpi = 'compliant'  AND stg.StageOrder >= dbo.fn_MilestoneStageOrder(N'Compliant') AND sts.StatusName = 'Complete'))
        """;

    /// <summary>D-436: Active, Disabled or NotFound for a directory owner; NotInDirectory for owner text alone; null for no owner.</summary>
    private const string OwnerStateSql =
        "CASE WHEN fap.OwnerPersonKey IS NOT NULL THEN op.DirectoryState WHEN NULLIF(LTRIM(RTRIM(fap.OwnerName)), N'') IS NOT NULL THEN N'NotInDirectory' END";

    /// <summary>D-436: the owner filter's values (any case), or null for none.</summary>
    private static string? NormalizeOwnerState(string? ownerState) => ownerState?.ToLowerInvariant() switch
    {
        "directory" => "Directory",
        "left" => "Left",
        "notindirectory" => "NotInDirectory",
        _ => null
    };

    /// <summary>
    /// D-178: the list's search box matches Username or Address, "contains";
    /// D-191 adds AccountName, so an account with neither can still be found.
    /// Account names often contain '_' (and an address can contain '['),
    /// which LIKE would otherwise read as wildcards, so the text is matched
    /// literally: each of [ % _ is wrapped in brackets.
    /// </summary>
    private static string? ToContainsPattern(string? search)
    {
        if (string.IsNullOrWhiteSpace(search)) return null;
        var escaped = search.Trim().Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");
        return $"%{escaped}%";
    }

    /// <summary>D-124 Phase 3: page/pageSize add SQL Server OFFSET/FETCH paging after the ORDER BY.</summary>
    public async Task<IReadOnlyList<AccountProgressSummary>> GetSummaryListAsync(
        string? stageName = null,
        string? statusName = null,
        string? riskLevelName = null,
        string? ownerContains = null,
        IReadOnlyList<(string Field, bool Descending)>? sortBy = null,
        int? page = null,
        int? pageSize = null,
        string? search = null,
        string? deleted = null,
        string? linked = null,
        string? kpi = null,
        AccountScopeFilter? scope = null,
        string? usedAs = null,
        int? targetKey = null,
        string? ownerState = null)
    {
        using var connection = connectionFactory.Create();
        var (normalizedPage, normalizedPageSize) = PagingParams.Normalize(page, pageSize);

        // D-186: the decommission flag (web.vw_decom_account) is looked up
        // for the page's rows only, after paging, so it never slows the
        // filter or the counts.
        var orderBy = BuildOrderByClause(sortBy);
        var sql = $"""
            SELECT page.*,
                   dca.InFlaggedSafe AS DecomInFlaggedSafe, dca.NameFlagged AS DecomNameFlagged,
                   dca.SafeName AS DecomSafeName, dca.OtherSafes AS DecomOtherSafes,
                   -- D-383: the target the nightly Load linked from the account's address (D-193), or the target it is linked to (D-229).
                   (SELECT TOP (1) COALESCE(alt.PrimaryTargetKey, atm.TargetKey)
                    FROM web.account_target_map atm LEFT JOIN web.vw_linked_target alt ON alt.TargetKey = atm.TargetKey
                    WHERE atm.AccountKey = page.AccountKey AND atm.SourceMethod = 'AddressDerived'
                    ORDER BY atm.TargetKey) AS AddressTargetKey,
                   CAST(dbo.fn_MatchesNamePattern(isf.SafeName, iac.SafeIgnoreMode, iac.SafeIgnoreValue) AS BIT) AS IsInIgnoredSafe,
                   CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.vw_selfhosted_internal_safe iis WHERE iis.SafeKey = isf.SafeKey) THEN 1 ELSE 0 END AS BIT) AS IsInInternalSafe
            FROM (
                SELECT
                    fa.AccountKey,
                    fa.AccountName,
                    fa.UserName,
                    fa.Address,
                    stg.StageName,
                    sts.StatusName,
                    fa.CPMStatus, fa.AutoManaged,
                    used.LogonUses AS UsedAsLogonCount, used.UseCount - used.LogonUses AS UsedAsReconcileCount,
                    rl.RiskLevelName,
                    fap.OwnerName,
                    {OwnerStateSql} AS OwnerDirectoryState,
                    fap.TargetRemediationDate,
                    fap.ActualCompletionDate,
                    ars.EffectiveRiskScore,
                    band.BandName AS RiskScoreBandName,
                    fa.IsDeleted, fa.IsDeletedInSource, adu.DisplayName AS DeletedByName, ad.DeletedAt, ad.Reason AS DeletionReason,
                    ss.SourceSystemCode, ss.SourceSystemName, lnk.LinkedAccountKey AS LinkedToAccountKey, lfa.AccountName AS LinkedToAccountName,
                    sf.SafeKey, sf.SafeName,
                    ROW_NUMBER() OVER (ORDER BY {orderBy}) AS RowNo
                {FilterFromSql}
                ORDER BY {orderBy}
                OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY
            ) page
            OUTER APPLY (SELECT TOP 1 v.InFlaggedSafe, v.NameFlagged, v.SafeName, v.OtherSafes
                         FROM web.vw_decom_account v WHERE v.AccountKey = page.AccountKey) dca
            JOIN dbo.fact_account ifa ON ifa.AccountKey = page.AccountKey
            LEFT JOIN dbo.dim_safe isf ON isf.SafeKey = ifa.SafeKey
            CROSS JOIN web.app_config iac
            ORDER BY page.RowNo
            """;

        var rows = await connection.QueryAsync<AccountProgressSummary>(sql, (scope ?? AccountScopeFilter.None).Parameters(new
        {
            StageName = stageName,
            StatusName = statusName,
            RiskLevelName = riskLevelName,
            OwnerContains = ownerContains,
            SearchPattern = ToContainsPattern(search),
            DeletedFilter = NormalizeDeleted(deleted),
            LinkedFilter = NormalizeLinked(linked),
            Kpi = NormalizeKpi(kpi),
            TargetKey = targetKey,
            UsedAs = NormalizeUsedAs(usedAs), OwnerState = NormalizeOwnerState(ownerState),
            Offset = PagingParams.Offset(normalizedPage, normalizedPageSize),
            PageSize = normalizedPageSize
        }));
        return rows.AsList();
    }

    /// <summary>D-121: the grand total row count under the same base "active" condition (fa.IsDeleted = 0) but ignoring the caller's filter params -- backs the X-Total-Count response header.</summary>
    public async Task<int> GetTotalCountAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<int>("SELECT COUNT(*) FROM dbo.fact_account_progress fap JOIN dbo.fact_account fa ON fa.AccountKey = fap.AccountKey WHERE fa.IsDeleted = 0 AND NOT EXISTS (SELECT 1 FROM dbo.vw_linked_feed_account l WHERE l.AccountKey = fa.AccountKey)");
    }

    /// <summary>D-124 Phase 3: how many rows match the current filter (ignoring paging) -- backs the new X-Filtered-Count header, distinct from GetTotalCountAsync's unfiltered grand total.</summary>
    public async Task<int> GetFilteredCountAsync(
        string? stageName = null,
        string? statusName = null,
        string? riskLevelName = null,
        string? ownerContains = null,
        string? search = null,
        string? deleted = null,
        string? linked = null,
        string? kpi = null,
        AccountScopeFilter? scope = null,
        string? usedAs = null,
        int? targetKey = null,
        string? ownerState = null)
    {
        using var connection = connectionFactory.Create();
        var sql = $"SELECT COUNT(*) {FilterFromSql}";
        return await connection.QuerySingleAsync<int>(sql, (scope ?? AccountScopeFilter.None).Parameters(new
        {
            StageName = stageName,
            StatusName = statusName,
            RiskLevelName = riskLevelName,
            OwnerContains = ownerContains,
            SearchPattern = ToContainsPattern(search),
            DeletedFilter = NormalizeDeleted(deleted),
            LinkedFilter = NormalizeLinked(linked),
            Kpi = NormalizeKpi(kpi),
            TargetKey = targetKey,
            UsedAs = NormalizeUsedAs(usedAs), OwnerState = NormalizeOwnerState(ownerState)
        }));
    }

    /// <summary>
    /// D-182: the keys of every account matching the list's filters, for the
    /// bulk edit's "Select all matching". At most <paramref name="limit"/>;
    /// the caller compares against GetFilteredCountAsync to know if there were more.
    /// </summary>
    public async Task<IReadOnlyList<long>> GetFilteredKeysAsync(
        string? stageName, string? statusName, string? riskLevelName, string? ownerContains, string? search, int limit, string? deleted = null, string? linked = null, string? kpi = null, AccountScopeFilter? scope = null, string? usedAs = null, int? targetKey = null, string? ownerState = null)
    {
        using var connection = connectionFactory.Create();
        var sql = $"SELECT TOP (@Limit) fa.AccountKey {FilterFromSql} ORDER BY fa.AccountName, fa.AccountKey";
        return (await connection.QueryAsync<long>(sql, (scope ?? AccountScopeFilter.None).Parameters(new
        {
            StageName = stageName,
            StatusName = statusName,
            RiskLevelName = riskLevelName,
            OwnerContains = ownerContains,
            SearchPattern = ToContainsPattern(search),
            DeletedFilter = NormalizeDeleted(deleted),
            LinkedFilter = NormalizeLinked(linked),
            Kpi = NormalizeKpi(kpi),
            TargetKey = targetKey,
            UsedAs = NormalizeUsedAs(usedAs), OwnerState = NormalizeOwnerState(ownerState),
            Limit = limit
        }))).AsList();
    }

    /// <summary>
    /// D-318: the Accounts export: every account matching the list's filters, in the list's order, with the editable
    /// fields by name (what the import reads back). At most <paramref name="limit"/>.
    /// </summary>
    public async Task<IReadOnlyList<AccountProgressExportRow>> GetExportRowsAsync(
        string? stageName, string? statusName, string? riskLevelName, string? ownerContains,
        IReadOnlyList<(string Field, bool Descending)>? sortBy, string? search, string? deleted, string? linked, string? kpi, AccountScopeFilter? scope, int limit, string? usedAs = null, int? targetKey = null, string? ownerState = null)
    {
        using var connection = connectionFactory.Create();
        var sql = $"""
            SELECT TOP (@Limit)
                   fa.AccountKey, fa.UserName, fa.Address, fa.AccountName, sf.SafeName, fa.CPMStatus, fa.AutoManaged,
                   used.LogonUses AS UsedAsLogonCount, used.UseCount - used.LogonUses AS UsedAsReconcileCount,
                   stg.StageName, sts.StatusName, rl.RiskLevelName,
                   (SELECT t.AccountTypeName FROM dbo.dim_account_type t WHERE t.AccountTypeKey = fap.AccountTypeKey) AS AccountTypeName,
                   (SELECT r.SORName FROM dbo.dim_source_of_record r WHERE r.SORKey = fap.SORKey) AS SORName,
                   (SELECT a.ApplicationName FROM web.dim_application a WHERE a.ApplicationKey = fap.ApplicationKey) AS ApplicationName,
                   fap.OwnerName, fap.BusinessUnit, fap.TargetRemediationDate, fap.ActualCompletionDate, fap.Notes,
                   ars.OverrideRiskScore, ars.OverrideReason
            {FilterFromSql}
            ORDER BY {BuildOrderByClause(sortBy)}
            """;
        return (await connection.QueryAsync<AccountProgressExportRow>(sql, (scope ?? AccountScopeFilter.None).Parameters(new
        {
            StageName = stageName,
            StatusName = statusName,
            RiskLevelName = riskLevelName,
            OwnerContains = ownerContains,
            SearchPattern = ToContainsPattern(search),
            DeletedFilter = NormalizeDeleted(deleted),
            LinkedFilter = NormalizeLinked(linked),
            Kpi = NormalizeKpi(kpi),
            TargetKey = targetKey,
            UsedAs = NormalizeUsedAs(usedAs), OwnerState = NormalizeOwnerState(ownerState),
            Limit = limit
        }))).AsList();
    }

    /// <summary>UI review W7-1: one of the KPI Summary's counts (total, inScope, onboarded, managed, compliant; D-298 archived), or null for no KPI filter; an unknown value is ignored.</summary>
    private static string? NormalizeKpi(string? kpi) => kpi?.ToLowerInvariant() switch
    {
        "total" => "total",
        "inscope" => "inScope",
        "onboarded" => "onboarded",
        "managed" => "managed",
        "compliant" => "compliant",
        "archived" => "archived",
        _ => null
    };

    /// <summary>D-390: "Logon", "Reconcile" or "Any" (either), or null for no filter; an unknown value is ignored.</summary>
    private static string? NormalizeUsedAs(string? usedAs) => usedAs?.ToLowerInvariant() switch
    {
        "logon" => "Logon",
        "reconcile" => "Reconcile",
        "any" => "Any",
        _ => null
    };

    /// <summary>D-185: "Hide" (default), "Show" (deleted too) or "Only" (deleted only).</summary>
    private static string NormalizeDeleted(string? deleted) => deleted?.ToLowerInvariant() switch
    {
        "show" => "Show",
        "only" => "Only",
        _ => "Hide"
    };

    /// <summary>D-212: linked feed accounts are hidden ("Hide", the default) or shown too ("Show").</summary>
    private static string NormalizeLinked(string? linked) =>
        string.Equals(linked, "show", StringComparison.OrdinalIgnoreCase) ? "Show" : "Hide";

    private static string BuildOrderByClause(IReadOnlyList<(string Field, bool Descending)>? sortBy)
    {
        if (sortBy is not { Count: > 0 })
        {
            return "fa.AccountName ASC";
        }

        var clauses = sortBy
            .Where(s => SortableColumns.ContainsKey(s.Field))
            .Select(s => $"{SortableColumns[s.Field]} {(s.Descending ? "DESC" : "ASC")}")
            .ToList();

        return clauses.Count > 0 ? string.Join(", ", clauses) : "fa.AccountName ASC";
    }

    public async Task<AccountProgressDetail?> GetDetailAsync(long accountKey)
    {
        using var connection = connectionFactory.Create();
        // D-127: same web.account_risk_score/dim_risk_score_band join as
        // GetSummaryListAsync's FilterFromSql, so Calculated Risk/Risk Band/
        // Override on this page always agree with the list's own values.
        var sql = $"""
            SELECT
                fap.ProgressKey, fap.AccountKey, fa.AccountName, fa.UserName, fa.Address,
                fa.CreatedTime, fa.LastCPMAction, fa.LastCPMActionResult, fa.LastCPMActionTime,
                fa.DeviceType, fa.CreationMethod, fa.LinkedLogonAccount, fa.LinkedReconcileAccount, fa.Folder,
                -- The folder sits beside the Safe for a Self-Hosted account, "not read" until its details are (2026-11-05).
                CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.dim_source_system ss WHERE ss.SourceSystemKey = fa.SourceSystemKey AND ss.SourceSystemCode = 'SELFHOSTED') THEN 1 ELSE 0 END AS BIT) AS IsSelfHosted,
                isf.SafeKey, isf.SafeName,   -- D-308
                -- D-388: the CyberArk IDs, the account's only when it is in a Safe.
                isf.SafeNumber AS SafeId, CASE WHEN isf.SafeKey IS NOT NULL THEN fa.SourceAccountId END AS AccountId,
                -- D-288: CPM health, for both sources.
                fa.CPMStatus, fa.CpmFailureSince, fa.AutoManaged, fa.ManualReason, fa.LastVerifiedDate, fa.LastReconciledDate, fa.LastCPMModifiedDate,
                (SELECT pl.RequirePsm FROM dbo.dim_platform pl WHERE pl.PlatformKey = fa.PlatformKey) AS RequirePsm,
                -- D-280: a key only when that account has a page to link to.
                (SELECT lp.AccountKey FROM dbo.fact_account_progress lp WHERE lp.AccountKey = fa.LinkedLogonAccountKey) AS LinkedLogonAccountKey,
                (SELECT rp.AccountKey FROM dbo.fact_account_progress rp WHERE rp.AccountKey = fa.LinkedReconcileAccountKey) AS LinkedReconcileAccountKey,
                -- D-283: the Progress Rule that last moved the account (its name, if the rule still exists).
                (SELECT pr.RuleName FROM web.progress_rule pr WHERE pr.ProgressRuleKey = fap.LastAdvancedByRuleKey) AS LastAdvancedByRuleName,
                CASE WHEN fap.LastAdvancedByRuleKey IS NOT NULL THEN fap.LastAdvancedAt END AS LastAdvancedAt,
                -- D-298: the archive rule that archived it, while it is Archived.
                (SELECT pr.RuleName FROM web.progress_rule pr WHERE pr.ProgressRuleKey = fap.ArchivedByRuleKey) AS ArchivedByRuleName,
                CASE WHEN fap.ArchivedByRuleKey IS NOT NULL THEN fap.ArchivedAt END AS ArchivedAt,
                fap.CurrentStageKey, fap.CurrentStatusKey, fap.RiskLevelKey, fap.AccountTypeKey, fap.SORKey, fap.ApplicationKey,
                fap.OwnerName, fap.BusinessUnit, fap.TargetRemediationDate, fap.ActualCompletionDate, fap.Notes,
                fap.LastUpdated, fap.ExceptionKey,
                -- D-436: the owner, when it is a directory person.
                fap.OwnerPersonKey, op.DisplayName AS OwnerPersonDisplayName, op.UserPrincipalName AS OwnerPersonUpn,
                op.Email AS OwnerPersonEmail, {OwnerStateSql} AS OwnerDirectoryState,
                ars.ComputedRiskScore, ars.OverrideRiskScore, ars.EffectiveRiskScore, band.BandName AS RiskScoreBandName,
                fa.IsDeleted, fa.IsDeletedInSource, adu.DisplayName AS DeletedByName, ad.DeletedAt, ad.Reason AS DeletionReason,
                dca.InFlaggedSafe AS DecomInFlaggedSafe, dca.NameFlagged AS DecomNameFlagged,
                dca.SafeName AS DecomSafeName, dca.OtherSafes AS DecomOtherSafes,
                CAST(dbo.fn_MatchesNamePattern(isf.SafeName, iac.SafeIgnoreMode, iac.SafeIgnoreValue) AS BIT) AS IsInIgnoredSafe,
                   CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.vw_selfhosted_internal_safe iis WHERE iis.SafeKey = isf.SafeKey) THEN 1 ELSE 0 END AS BIT) AS IsInInternalSafe
            FROM dbo.fact_account_progress fap
            JOIN dbo.fact_account fa ON fa.AccountKey = fap.AccountKey
            LEFT JOIN web.account_deletion ad ON ad.AccountKey = fa.AccountKey
            LEFT JOIN web.app_user adu ON adu.UserKey = ad.DeletedBy
            LEFT JOIN web.account_risk_score ars   ON ars.AccountKey = fa.AccountKey
            LEFT JOIN web.dim_risk_score_band band ON ars.EffectiveRiskScore BETWEEN band.MinScore AND band.MaxScore
            -- D-186: flagged for deletion (safe or account name pattern).
            OUTER APPLY (SELECT TOP 1 v.InFlaggedSafe, v.NameFlagged, v.SafeName, v.OtherSafes
                         FROM web.vw_decom_account v WHERE v.AccountKey = fa.AccountKey) dca
            LEFT JOIN dbo.dim_safe isf ON isf.SafeKey = fa.SafeKey
            LEFT JOIN web.directory_person op ON op.DirectoryPersonKey = fap.OwnerPersonKey
            CROSS JOIN web.app_config iac
            WHERE fap.AccountKey = @AccountKey
            """;
        var detail = await connection.QuerySingleOrDefaultAsync<AccountProgressDetail>(sql, new { AccountKey = accountKey });
        if (detail is not null)
        {
            // D-390: the accounts that use this one as their logon or reconcile account.
            detail.UsedBy = (await connection.QueryAsync<AccountUse>("""
                SELECT au.UseType, ua.AccountKey, ua.AccountName, ua.UserName, ua.Address, us.SafeKey, us.SafeName,
                       CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.fact_account_progress p WHERE p.AccountKey = ua.AccountKey) THEN 1 ELSE 0 END AS BIT) AS HasPage
                FROM dbo.vw_account_use au
                JOIN dbo.fact_account ua ON ua.AccountKey = au.AccountKey
                LEFT JOIN dbo.dim_safe us ON us.SafeKey = ua.SafeKey
                WHERE au.UsedAccountKey = @AccountKey
                ORDER BY CASE au.UseType WHEN N'Logon' THEN 0 ELSE 1 END, us.SafeName, ua.UserName, ua.AccountName, ua.AccountKey
                """, new { AccountKey = accountKey })).AsList();
        }
        return detail;
    }

    /// <summary>
    /// exceptionKey is passed separately from the rest of the request,
    /// rather than read off SaveAccountProgressRequest.ExceptionKey
    /// directly -- the caller (AccountProgressController) validates and
    /// resolves it first (required + must be an Active exception on this
    /// account when status = Risk Accepted / Excluded; cleared otherwise).
    /// </summary>
    /// <remarks>D-298: a person who changes the status off Archived makes the archive rules leave the account alone until
    /// they stop matching it (ArchiveRuleExempt); any status change forgets the rule that archived it.</remarks>
    /// <param name="ownerName">D-436: the owner text to store (the picked person's name), when not request.OwnerName.</param>
    public async Task UpdateAsync(long accountKey, SaveAccountProgressRequest request, int? exceptionKey, string? ownerName = null)
    {
        using var connection = connectionFactory.Create();
        const string sql = """
            DECLARE @Archived INT = (SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = N'Archived');
            UPDATE dbo.fact_account_progress
            SET CurrentStageKey = @CurrentStageKey, CurrentStatusKey = @CurrentStatusKey, RiskLevelKey = @RiskLevelKey,
                AccountTypeKey = @AccountTypeKey, SORKey = @SORKey, ApplicationKey = @ApplicationKey, OwnerName = @OwnerName, BusinessUnit = @BusinessUnit,
                -- D-436: a picked person; else the link stays while the owner text is unchanged, and goes when it changes.
                OwnerPersonKey = CASE WHEN @OwnerPersonKey IS NOT NULL THEN @OwnerPersonKey
                                      WHEN ISNULL(LTRIM(RTRIM(OwnerName)), N'') = ISNULL(LTRIM(RTRIM(@OwnerName)), N'') THEN OwnerPersonKey END,
                TargetRemediationDate = @TargetRemediationDate, ActualCompletionDate = @ActualCompletionDate,
                Notes = @Notes, ExceptionKey = @ExceptionKey, LastUpdated = SYSUTCDATETIME(),
                ArchiveRuleExempt = CASE WHEN CurrentStatusKey = @Archived AND @CurrentStatusKey <> @Archived THEN 1
                                         WHEN @CurrentStatusKey = @Archived THEN 0 ELSE ArchiveRuleExempt END,
                ArchivedByRuleKey = CASE WHEN CurrentStatusKey = @CurrentStatusKey THEN ArchivedByRuleKey END,
                ArchivedAt = CASE WHEN CurrentStatusKey = @CurrentStatusKey THEN ArchivedAt END
            WHERE AccountKey = @AccountKey
            """;
        await connection.ExecuteAsync(sql, new
        {
            AccountKey = accountKey,
            request.CurrentStageKey,
            request.CurrentStatusKey,
            request.RiskLevelKey,
            request.AccountTypeKey,
            request.SORKey,
            request.ApplicationKey,
            OwnerName = ownerName ?? request.OwnerName,
            request.OwnerPersonKey,
            request.BusinessUnit,
            request.TargetRemediationDate,
            request.ActualCompletionDate,
            request.Notes,
            ExceptionKey = exceptionKey
        });
    }

    /// <summary>D-239: whether an application exists (bulk edit validates the one it is given).</summary>
    public async Task<bool> ApplicationExistsAsync(int applicationKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<bool>(
            "SELECT CASE WHEN EXISTS (SELECT 1 FROM web.dim_application WHERE ApplicationKey = @applicationKey) THEN 1 ELSE 0 END",
            new { applicationKey });
    }

    /// <summary>D-51 rule 1: Complete requires ActualCompletionDate -- looked up by name, not a hardcoded key.</summary>
    public async Task<string?> GetStatusNameAsync(int statusKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<string>(
            "SELECT StatusName FROM dbo.dim_progress_status WHERE StatusKey = @StatusKey", new { StatusKey = statusKey });
    }

    /// <summary>D-183: a status's key by its name (the Risk Exceptions import links with "Risk Accepted / Excluded").</summary>
    public async Task<int?> GetStatusKeyAsync(string statusName)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<int?>(
            "SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = @statusName", new { statusName });
    }

    /// <summary>D-51 rule 2: a stage regression (lower StageOrder) requires a Reason.</summary>
    public async Task<int?> GetStageOrderAsync(int stageKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<int?>(
            "SELECT StageOrder FROM dbo.dim_blueprint_stage WHERE StageKey = @StageKey", new { StageKey = stageKey });
    }

    /// <summary>The current override, if any -- read before a Set call so the controller can log a FieldChange diff.</summary>
    public async Task<(int? OverrideRiskScore, string? OverrideReason)> GetRiskScoreOverrideAsync(long accountKey)
    {
        using var connection = connectionFactory.Create();
        var row = await connection.QuerySingleOrDefaultAsync<(int? OverrideRiskScore, string? OverrideReason)?>(
            "SELECT OverrideRiskScore, OverrideReason FROM web.account_risk_score WHERE AccountKey = @AccountKey", new { AccountKey = accountKey });
        return row ?? (null, null);
    }

    /// <summary>
    /// D-101-105 Phase E: an analyst override on top of ComputedRiskScore --
    /// EffectiveRiskScore = COALESCE(OverrideRiskScore, ComputedRiskScore) by
    /// construction, so clearing the override (OverrideRiskScore = NULL)
    /// reverts to the computed value with no extra logic here. Lazily
    /// creates the row (same "insert if missing" convention Phase B/C's
    /// load paths already use) since not every Account has been scored yet.
    /// </summary>
    /// <summary>D-315: which of these keys are accounts that exist.</summary>
    public async Task<IReadOnlyList<long>> GetExistingAccountKeysAsync(IReadOnlyList<long> accountKeys)
    {
        using var connection = connectionFactory.Create();
        return (await connection.QueryAsync<long>("SELECT AccountKey FROM dbo.fact_account WHERE AccountKey IN @accountKeys", new { accountKeys })).AsList();
    }

    public async Task SetRiskScoreOverrideAsync(long accountKey, int? overrideRiskScore, string? reason, int setByUserKey)
    {
        using var connection = connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();

        await connection.ExecuteAsync(
            "INSERT INTO web.account_risk_score (AccountKey, IsRiskScoreStale) SELECT @AccountKey, 1 WHERE NOT EXISTS (SELECT 1 FROM web.account_risk_score WHERE AccountKey = @AccountKey)",
            new { AccountKey = accountKey }, transaction);

        await connection.ExecuteAsync("""
            UPDATE web.account_risk_score
            SET OverrideRiskScore = @OverrideRiskScore, OverrideReason = @Reason,
                OverrideSetBy = @SetByUserKey, OverrideSetDate = SYSUTCDATETIME()
            WHERE AccountKey = @AccountKey
            """, new { AccountKey = accountKey, OverrideRiskScore = overrideRiskScore, Reason = reason, SetByUserKey = setByUserKey }, transaction);

        transaction.Commit();
    }

    /// <summary>
    /// D-131: a per-account "Recalculate" action on the Account Progress
    /// edit screen's Risk Score tab -- usp_RecalculateRiskScoreForAccount
    /// (Database/30) reuses the same usp_CalculateRiskScore dispatcher the
    /// bulk usp_RecalculateRiskScores does, so this produces the identical
    /// number that a full recalculation would for this one account,
    /// regardless of whether it happened to be marked stale.
    /// </summary>
    public async Task RecalculateForAccountAsync(long accountKey)
    {
        using var connection = connectionFactory.Create();
        await connection.ExecuteAsync("EXEC usp_RecalculateRiskScoreForAccount @AccountKey", new { AccountKey = accountKey });
    }

    /// <summary>D-81: Active application-scoped exceptions covering this account, computed live (web.vw_account_application_exception).</summary>
    public async Task<IReadOnlyList<ApplicationScopedException>> GetApplicationScopedExceptionsAsync(long accountKey)
    {
        using var connection = connectionFactory.Create();
        const string sql = """
            SELECT ExceptionKey, ExceptionID, ApplicationKey, ApplicationName, ReviewDate
            FROM web.vw_account_application_exception
            WHERE AccountKey = @AccountKey
            """;
        var rows = await connection.QueryAsync<ApplicationScopedException>(sql, new { AccountKey = accountKey });
        return rows.AsList();
    }
}
