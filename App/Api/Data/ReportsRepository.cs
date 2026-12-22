using Dapper;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Data;

/// <summary>
/// Backs the Reports sub-pages that need no dedicated permission gate:
/// Overdue/At-Risk Worklist, Stage/Status Funnel Summary, Reconciliation
/// Review Queue, Unresolved Entitlement Members, and the KPI Summary
/// (D-143). Permission-gated reports (Risk Score, Risk Exception SoD,
/// Discovered Accounts) each have their own dedicated repository instead.
/// </summary>
public sealed class ReportsRepository(IDbConnectionFactory connectionFactory)
{
    /// <summary>D-438: <paramref name="scope"/> is the dashboard's filters (none: every account).</summary>
    public async Task<IReadOnlyList<AccountProgressSummary>> GetOverdueAtRiskListAsync(AccountScopeFilter? scope = null)
    {
        using var connection = connectionFactory.Create();
        scope ??= AccountScopeFilter.None;

        var sql = $"""
            SELECT
                fa.AccountKey,
                fa.AccountName,
                stg.StageName,
                sts.StatusName,
                rl.RiskLevelName,
                fap.OwnerName,
                fap.TargetRemediationDate,
                fap.ActualCompletionDate
            FROM dbo.fact_account_progress fap
            JOIN dbo.fact_account fa           ON fa.AccountKey = fap.AccountKey
            JOIN dbo.dim_blueprint_stage stg    ON stg.StageKey = fap.CurrentStageKey
            JOIN dbo.dim_progress_status sts     ON sts.StatusKey = fap.CurrentStatusKey
            LEFT JOIN dbo.dim_risk_level rl         ON rl.RiskLevelKey = fap.RiskLevelKey
            WHERE fa.IsDeleted = 0
              AND NOT EXISTS (SELECT 1 FROM dbo.vw_linked_feed_account l WHERE l.AccountKey = fa.AccountKey)   -- D-212: a linked feed account counts as its CyberArk account
              AND fap.ActualCompletionDate IS NULL
              AND fap.TargetRemediationDate IS NOT NULL
              AND fap.TargetRemediationDate < CAST(SYSUTCDATETIME() AS DATE)
              AND {AccountScopeFilter.Sql("fa", "fap")}
            ORDER BY fap.TargetRemediationDate ASC
            """;

        var rows = await connection.QueryAsync<AccountProgressSummary>(sql, scope.Parameters());
        return rows.AsList();
    }

    /// <summary>D-438: <paramref name="scope"/> is the dashboard's filters; it goes in the fa join, so every cell still has a row.</summary>
    /// <summary>D-438: the dashboard filters' choices (ReportsController.GetScopeFilterOptions).</summary>
    public async Task<ScopeFilterOptions> GetScopeFilterOptionsAsync(IReadOnlyCollection<int> safeKeys)
    {
        using var connection = connectionFactory.Create();
        using var grid = await connection.QueryMultipleAsync("""
            SELECT ApplicationKey, ApplicationName, ApplicationCode FROM web.dim_application ORDER BY ApplicationName;
            SELECT DISTINCT TOP (1000) LTRIM(RTRIM(fap.BusinessUnit)) AS BusinessUnit
            FROM dbo.fact_account_progress fap JOIN dbo.fact_account fa ON fa.AccountKey = fap.AccountKey
            WHERE fa.IsDeleted = 0 AND NULLIF(LTRIM(RTRIM(fap.BusinessUnit)), N'') IS NOT NULL
            ORDER BY BusinessUnit;
            SELECT SafeKey, SafeName FROM dbo.dim_safe
            WHERE SafeKey IN (SELECT CAST(value AS INT) FROM STRING_SPLIT(@safes, ',')) ORDER BY SafeName;
            """, new { safes = string.Join(',', safeKeys.Take(AccountScopeFilter.MaxValues)) });
        return new ScopeFilterOptions(
            (await grid.ReadAsync<ScopeFilterApplication>()).AsList(),
            (await grid.ReadAsync<string>()).AsList(),
            (await grid.ReadAsync<ScopeFilterSafe>()).AsList());
    }

    public async Task<IReadOnlyList<StageStatusFunnelRow>> GetStageStatusFunnelSummaryAsync(AccountScopeFilter? scope = null)
    {
        scope ??= AccountScopeFilter.None;
        using var connection = connectionFactory.Create();

        // Anchored on dim_blueprint_stage CROSS JOIN dim_progress_status
        // (every combination that could exist, not just ones some account
        // currently occupies) with fact_account_progress/fact_account left
        // outer -- a (stage, status) cell with zero accounts still gets a
        // row with AccountCount = 0, instead of silently vanishing from the
        // result set. Found 2026-09-06: the previous inner-join-only query
        // meant an empty stage disappeared entirely from both this report
        // and the Dashboard's "Accounts by Stage" card (which sums these
        // same rows), rather than showing as 0. fa.IsDeleted = 0 moved into
        // the LEFT JOIN's own ON clause (not a WHERE clause, which would
        // silently turn this back into an inner join by discarding the
        // NULL-fa rows this zero-fill depends on) -- a deleted account's
        // fap row just fails to match fa, so COUNT(fa.AccountKey) doesn't
        // count it, without eliminating the (stage, status) row itself.
        var sql = $"""
            SELECT
                stg.StageOrder,
                stg.StageName,
                sts.StatusName,
                COUNT(fa.AccountKey) AS AccountCount
            FROM dbo.dim_blueprint_stage stg
            CROSS JOIN dbo.dim_progress_status sts
            LEFT JOIN dbo.fact_account_progress fap ON fap.CurrentStageKey = stg.StageKey AND fap.CurrentStatusKey = sts.StatusKey
            LEFT JOIN dbo.fact_account fa ON fa.AccountKey = fap.AccountKey AND fa.IsDeleted = 0
                AND NOT EXISTS (SELECT 1 FROM dbo.vw_linked_feed_account l WHERE l.AccountKey = fa.AccountKey)   -- D-212
                AND {AccountScopeFilter.Sql("fa", "fap")}
            GROUP BY stg.StageOrder, stg.StageName, sts.StatusName
            ORDER BY stg.StageOrder, sts.StatusName
            """;

        var rows = await connection.QueryAsync<StageStatusFunnelRow>(sql, scope.Parameters());
        return rows.AsList();
    }

    public async Task<IReadOnlyList<ReconciliationReviewItem>> GetReconciliationReviewQueueAsync()
    {
        using var connection = connectionFactory.Create();

        const string sql = """
            SELECT * FROM dbo.vw_reconciliation_review_queue
            ORDER BY ReviewPriority, MatchedDate
            """;

        var rows = await connection.QueryAsync<ReconciliationReviewItem>(sql);
        return rows.AsList();
    }

    /// <summary>D-232: unresolved rows only (ResolutionMethod null), or with showResolved also those resolved by name, by hand or labelled external.</summary>
    public async Task<IReadOnlyList<UnresolvedEntitlementMember>> GetUnresolvedEntitlementMembersAsync(bool showResolved = false)
    {
        using var connection = connectionFactory.Create();

        const string sql = """
            SELECT v.EntitlementKey, v.SafeKey, v.SafeName, v.MemberType, v.UnresolvedMemberId, v.MemberName, v.ResolutionMethod,
                   v.UserKey, v.GroupKey, v.ResolvedToName, v.ResolutionNote, v.ResolvedByName, v.ResolvedDate,
                   v.MembershipExpirationDate, v.SnapshotDate, ss.SourceSystemCode, ss.SourceSystemName
            FROM dbo.vw_unresolved_entitlement_members v
            JOIN dbo.dim_source_system ss ON ss.SourceSystemKey = v.SourceSystemKey
            WHERE @ShowResolved = 1 OR v.ResolutionMethod IS NULL
            ORDER BY SafeName, MemberType, MemberName, UnresolvedMemberId
            """;

        var rows = await connection.QueryAsync<UnresolvedEntitlementMember>(sql, new { ShowResolved = showResolved });
        return rows.AsList();
    }

    /// <summary>
    /// D-143: five nested counts -- Total >= InScope >= Onboarded >= Managed
    /// >= Compliant -- so the four requested ratios (InScope/Total,
    /// Onboarded/InScope, Managed/Onboarded, Compliant/Managed) can be
    /// computed directly from this one row. "In scope" reuses the existing
    /// Risk Accepted / Excluded status (D-19/D-59) rather than a new
    /// exception type -- an account only leaves scope through that same,
    /// already-enforced accepted-exception mechanism, or (D-298) by being
    /// Archived, which is also counted on its own. Onboarded/Managed count
    /// accounts at or past the stage marked with that milestone (D-284; were
    /// fixed positions 3 and 4), and both are additionally restricted to
    /// accounts still in scope so the funnel stays strictly nested; Compliant
    /// requires both the Compliant stage (or later) AND status Complete
    /// specifically (an account can reach it while still Blocked/In Progress
    /// on some final step).
    /// </summary>
    /// <summary>D-438: with the dashboard's filters (<paramref name="scope"/>) the untracked AD and DNA counts are 0: they aren't accounts with an Application, Safe or owner.</summary>
    public async Task<KpiSummary> GetKpiSummaryAsync(AccountScopeFilter? scope = null, int compareDays = 0)
    {
        using var connection = connectionFactory.Create();
        scope ??= AccountScopeFilter.None;

        var sql = $"""
            DECLARE @Onboarded INT = dbo.fn_MilestoneStageOrder(N'Onboarded'), @Managed INT = dbo.fn_MilestoneStageOrder(N'Managed'),
                    @Compliant INT = dbo.fn_MilestoneStageOrder(N'Compliant');
            WITH scope AS (
                SELECT
                    fa.AccountKey,
                    stg.StageOrder,
                    sts.StatusName
                FROM dbo.fact_account fa
                LEFT JOIN dbo.fact_account_progress fap ON fap.AccountKey = fa.AccountKey
                LEFT JOIN dbo.dim_blueprint_stage stg ON stg.StageKey = fap.CurrentStageKey
                LEFT JOIN dbo.dim_progress_status sts ON sts.StatusKey = fap.CurrentStatusKey
                WHERE fa.IsDeleted = 0
                  AND NOT EXISTS (SELECT 1 FROM dbo.vw_linked_feed_account l WHERE l.AccountKey = fa.AccountKey)   -- D-212
                  AND {AccountScopeFilter.Sql("fa", "fap")}
            )
            SELECT
                COUNT(*) AS TotalAccounts,
                SUM(CASE WHEN ISNULL(StatusName, '') NOT IN ('Risk Accepted / Excluded', 'Archived') THEN 1 ELSE 0 END) AS InScopeAccounts,
                SUM(CASE WHEN ISNULL(StatusName, '') NOT IN ('Risk Accepted / Excluded', 'Archived') AND StageOrder >= @Onboarded THEN 1 ELSE 0 END) AS OnboardedAccounts,
                SUM(CASE WHEN ISNULL(StatusName, '') NOT IN ('Risk Accepted / Excluded', 'Archived') AND StageOrder >= @Managed THEN 1 ELSE 0 END) AS ManagedAccounts,
                SUM(CASE WHEN StageOrder >= @Compliant AND StatusName = 'Complete' THEN 1 ELSE 0 END) AS CompliantAccounts,
                SUM(CASE WHEN StatusName = 'Archived' THEN 1 ELSE 0 END) AS ArchivedAccounts,   -- D-298
                -- D-326: what is discovered but not tracked: AD candidates (not accepted, no possible tracked match; dismissed
                -- ones count, D-329) and DNA accounts no tracked account matched, each once (a domain account by name; a
                -- local or database one by machine, instance and name). D-329: a DNA domain account that is also an
                -- untracked AD candidate (the same name, a DOMAIN\ prefix ignored) is counted with the AD candidates only.
                CASE WHEN @ScopeActive = 1 THEN 0 ELSE (SELECT COUNT(*) FROM web.discovered_account d
                 WHERE d.Status <> 'Accepted' AND d.ResolvedAccountKey IS NULL AND d.PossibleExistingAccountKey IS NULL) END AS UntrackedAdCandidates,
                CASE WHEN @ScopeActive = 1 THEN 0 ELSE (SELECT COUNT(DISTINCT CONCAT(CASE WHEN n.IsDomainAccount = 1 THEN N'' ELSE ISNULL(n.MachineName, N'') END, N'|', ISNULL(n.InstanceName, N''), N'|', n.AccountName))
                 FROM web.dna_account n
                 WHERE n.TrackedAccountKey IS NULL
                   AND NOT (n.IsDomainAccount = 1 AND EXISTS (
                       SELECT 1 FROM web.discovered_account d
                       WHERE d.Status <> 'Accepted' AND d.ResolvedAccountKey IS NULL AND d.PossibleExistingAccountKey IS NULL
                         AND d.SamAccountName = CASE WHEN CHARINDEX(N'\', n.AccountName) > 0
                                                     THEN SUBSTRING(n.AccountName, CHARINDEX(N'\', n.AccountName) + 1, 300) ELSE n.AccountName END))) END AS UntrackedDnaAccounts
            FROM scope
            """;

        var result = await connection.QuerySingleAsync<KpiSummary>(sql, scope.Parameters());
        if (compareDays > 0) result.Comparison = await GetKpiComparisonAsync(connection, scope, compareDays);
        return result;
    }

    // The KPI expressions over one snapshot's stage and status. Joining fact_account keeps the Safe scoping (D-429).
    private static async Task<KpiComparison?> GetKpiComparisonAsync(System.Data.IDbConnection connection, AccountScopeFilter scope, int days)
    {
        var sql = $"""
            DECLARE @Onboarded INT = dbo.fn_MilestoneStageOrder(N'Onboarded'), @Managed INT = dbo.fn_MilestoneStageOrder(N'Managed'),
                    @Compliant INT = dbo.fn_MilestoneStageOrder(N'Compliant');
            DECLARE @SnapshotKey INT = (SELECT MAX(SnapshotDateKey) FROM dbo.fact_account_progress_history
                                        WHERE SnapshotDateKey <= CAST(FORMAT(DATEADD(DAY, -@Days, GETDATE()), 'yyyyMMdd') AS INT));
            SELECT
                (SELECT FullDate FROM dbo.dim_date WHERE DateKey = @SnapshotKey) AS SnapshotDate,
                COUNT(*) AS TotalAccounts,
                SUM(CASE WHEN ISNULL(sts.StatusName, '') NOT IN ('Risk Accepted / Excluded', 'Archived') THEN 1 ELSE 0 END) AS InScopeAccounts,
                SUM(CASE WHEN ISNULL(sts.StatusName, '') NOT IN ('Risk Accepted / Excluded', 'Archived') AND stg.StageOrder >= @Onboarded THEN 1 ELSE 0 END) AS OnboardedAccounts,
                SUM(CASE WHEN ISNULL(sts.StatusName, '') NOT IN ('Risk Accepted / Excluded', 'Archived') AND stg.StageOrder >= @Managed THEN 1 ELSE 0 END) AS ManagedAccounts,
                SUM(CASE WHEN stg.StageOrder >= @Compliant AND sts.StatusName = 'Complete' THEN 1 ELSE 0 END) AS CompliantAccounts,
                SUM(CASE WHEN sts.StatusName = 'Archived' THEN 1 ELSE 0 END) AS ArchivedAccounts
            FROM dbo.fact_account_progress_history h
            JOIN dbo.fact_account fa ON fa.AccountKey = h.AccountKey
            LEFT JOIN dbo.fact_account_progress fap ON fap.AccountKey = fa.AccountKey
            JOIN dbo.dim_blueprint_stage stg ON stg.StageKey = h.StageKey
            JOIN dbo.dim_progress_status sts ON sts.StatusKey = h.StatusKey
            WHERE h.SnapshotDateKey = @SnapshotKey
              AND {AccountScopeFilter.Sql("fa", "fap")}
            OPTION (RECOMPILE);
            """;
        var row = await connection.QuerySingleOrDefaultAsync<ComparisonRow>(sql, scope.Parameters(new { Days = days }));
        // No snapshot that old: the aggregate still gives one row, with no date.
        return row?.SnapshotDate is not { } snapshotDate ? null : new KpiComparison
        {
            Days = days,
            SnapshotDate = DateOnly.FromDateTime(snapshotDate),
            TotalAccounts = row.TotalAccounts,
            InScopeAccounts = row.InScopeAccounts ?? 0,
            OnboardedAccounts = row.OnboardedAccounts ?? 0,
            ManagedAccounts = row.ManagedAccounts ?? 0,
            CompliantAccounts = row.CompliantAccounts ?? 0,
            ArchivedAccounts = row.ArchivedAccounts ?? 0
        };
    }

    private sealed class ComparisonRow
    {
        public DateTime? SnapshotDate { get; init; }
        public int TotalAccounts { get; init; }
        public int? InScopeAccounts { get; init; }
        public int? OnboardedAccounts { get; init; }
        public int? ManagedAccounts { get; init; }
        public int? CompliantAccounts { get; init; }
        public int? ArchivedAccounts { get; init; }
    }

    public const string ByApplication = "application";
    public const string ByBusinessUnit = "businessUnit";

    /// <summary>
    /// D-438 (step 14b): the KPI counts per Application (the account's own, else its Safe's) or per business unit
    /// (trimmed), with the dashboard filters; most accounts first, then by name; the group with none last.
    /// </summary>
    public async Task<IReadOnlyList<KpiBreakdownRow>> GetKpiBreakdownAsync(string by, AccountScopeFilter? scope = null)
    {
        using var connection = connectionFactory.Create();
        scope ??= AccountScopeFilter.None;
        var byApplication = by == ByApplication;
        var groupExpression = byApplication
            ? "CAST(COALESCE(fap.ApplicationKey, ds.ApplicationKey) AS NVARCHAR(20))"
            : "NULLIF(LTRIM(RTRIM(fap.BusinessUnit)), N'')";
        var nameExpression = byApplication
            ? "(SELECT a.ApplicationName FROM web.dim_application a WHERE CAST(a.ApplicationKey AS NVARCHAR(20)) = g.GroupKey)"
            : "g.GroupKey";

        var sql = $"""
            DECLARE @Onboarded INT = dbo.fn_MilestoneStageOrder(N'Onboarded'), @Managed INT = dbo.fn_MilestoneStageOrder(N'Managed'),
                    @Compliant INT = dbo.fn_MilestoneStageOrder(N'Compliant');
            WITH accounts AS (
                SELECT {groupExpression} AS GroupKey, stg.StageOrder, sts.StatusName
                FROM dbo.fact_account fa
                LEFT JOIN dbo.fact_account_progress fap ON fap.AccountKey = fa.AccountKey
                LEFT JOIN dbo.dim_safe ds ON ds.SafeKey = fa.SafeKey
                LEFT JOIN dbo.dim_blueprint_stage stg ON stg.StageKey = fap.CurrentStageKey
                LEFT JOIN dbo.dim_progress_status sts ON sts.StatusKey = fap.CurrentStatusKey
                WHERE fa.IsDeleted = 0
                  AND NOT EXISTS (SELECT 1 FROM dbo.vw_linked_feed_account l WHERE l.AccountKey = fa.AccountKey)   -- D-212
                  AND {AccountScopeFilter.Sql("fa", "fap")}
            ), g AS (
                SELECT GroupKey,
                    COUNT(*) AS TotalAccounts,
                    SUM(CASE WHEN ISNULL(StatusName, '') NOT IN ('Risk Accepted / Excluded', 'Archived') THEN 1 ELSE 0 END) AS InScopeAccounts,
                    SUM(CASE WHEN ISNULL(StatusName, '') NOT IN ('Risk Accepted / Excluded', 'Archived') AND StageOrder >= @Onboarded THEN 1 ELSE 0 END) AS OnboardedAccounts,
                    SUM(CASE WHEN ISNULL(StatusName, '') NOT IN ('Risk Accepted / Excluded', 'Archived') AND StageOrder >= @Managed THEN 1 ELSE 0 END) AS ManagedAccounts,
                    SUM(CASE WHEN StageOrder >= @Compliant AND StatusName = 'Complete' THEN 1 ELSE 0 END) AS CompliantAccounts,
                    SUM(CASE WHEN StatusName = 'Archived' THEN 1 ELSE 0 END) AS ArchivedAccounts
                FROM accounts GROUP BY GroupKey
            )
            SELECT g.GroupKey AS [Key], {nameExpression} AS Name, g.TotalAccounts, g.InScopeAccounts, g.OnboardedAccounts,
                   g.ManagedAccounts, g.CompliantAccounts, g.ArchivedAccounts
            FROM g
            ORDER BY CASE WHEN g.GroupKey IS NULL THEN 1 ELSE 0 END, g.TotalAccounts DESC, Name
            OPTION (RECOMPILE);
            """;
        return (await connection.QueryAsync<KpiBreakdownRow>(sql, scope.Parameters())).AsList();
    }
}

/// <summary>D-438: the dashboard filters' choices.</summary>
public sealed record ScopeFilterOptions(IReadOnlyList<ScopeFilterApplication> Applications, IReadOnlyList<string> BusinessUnits, IReadOnlyList<ScopeFilterSafe> Safes);
public sealed record ScopeFilterApplication(int ApplicationKey, string ApplicationName, string? ApplicationCode);
public sealed record ScopeFilterSafe(int SafeKey, string SafeName);
