using BlueTrack.Api.Errors;
using System.Data;
using Dapper;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Data;

/// <summary>
/// web.discovered_account / web.discovered_account_access_group_map (AD
/// Account Discovery feature, 2026-09-16). Backs both
/// AdAccountDiscoveryService's writes (upsert-by-domain+SamAccountName,
/// replace-all-on-save for matched Access Groups -- same convention
/// TargetRepository already uses for a Target's identifiers) and the new
/// read-only Discovered Accounts report.
/// </summary>
public sealed class DiscoveredAccountRepository(IDbConnectionFactory connectionFactory)
{
    /// <summary>
    /// Best-effort "is this AD account already onboarded" match against
    /// dbo.fact_account.UserName/PlatformLogonDomain -- inherently fuzzy
    /// (fact_account has no stored AD objectSid), so this is used to flag a
    /// plausible match for human review (DiscoveredAccountCandidate.
    /// PossibleExistingAccountKey), never to silently exclude a candidate.
    /// Covers the three common logon-name shapes: bare username, DOMAIN\
    /// username, and username@domain.
    /// </summary>
    public async Task<long?> FindPossibleExistingAccountKeyAsync(string domainName, string samAccountName)
    {
        using var connection = connectionFactory.Create();
        const string sql = """
            SELECT TOP 1 AccountKey
            FROM dbo.fact_account
            WHERE IsDeleted = 0
              AND UserName IS NOT NULL
              AND (
                    LOWER(UserName) = LOWER(@SamAccountName)
                 OR LOWER(UserName) = LOWER(@DomainName + '\' + @SamAccountName)
                 OR LOWER(UserName) = LOWER(@SamAccountName + '@' + @DomainName)
                 OR (LOWER(PlatformLogonDomain) = LOWER(@DomainName) AND LOWER(UserName) = LOWER(@SamAccountName))
              )
            """;
        return await connection.QuerySingleOrDefaultAsync<long?>(sql, new { DomainName = domainName, SamAccountName = samAccountName });
    }

    /// <summary>
    /// Database/32's usp_CalculateRiskScoreForAccessGroupSet, the AccessGroupSet variant of the existing engine (Database/23) that never needs an AccountKey/fact_account row.
    /// D-406: a discovery scope's base score is not passed here (the procedure's @ExtraRiskValue from script 83 is no longer used);
    /// see <see cref="AdDiscovery.AdAccountDiscoveryService.CombineScopeScore"/>.
    /// </summary>
    public async Task<int> CalculateRiskScoreAsync(IReadOnlyList<int> accessGroupKeys)
    {
        using var connection = connectionFactory.Create();
        var table = new DataTable();
        table.Columns.Add("AccessGroupKey", typeof(int));
        foreach (var key in accessGroupKeys)
        {
            table.Rows.Add(key);
        }

        var parameters = new DynamicParameters();
        parameters.Add("AccessGroupKeys", table.AsTableValuedParameter("web.AccessGroupKeyList"));
        parameters.Add("Score", dbType: DbType.Int32, direction: ParameterDirection.Output);
        await connection.ExecuteAsync("usp_CalculateRiskScoreForAccessGroupSet", parameters, commandType: CommandType.StoredProcedure);
        return parameters.Get<int>("Score");
    }

    /// <summary>Insert-or-update by (DomainName, SamAccountName) -- a re-run refreshes LastSeenDate/risk score for an existing candidate rather than duplicating it.</summary>
    public async Task<int> UpsertCandidateAsync(DiscoveredAccountCandidate candidate, int? computedRiskScore)
    {
        using var connection = connectionFactory.Create();
        const string sql = """
            MERGE web.discovered_account AS tgt
            USING (SELECT @DomainName AS DomainName, @SamAccountName AS SamAccountName) AS src
            ON tgt.DomainName = src.DomainName AND tgt.SamAccountName = src.SamAccountName
            WHEN MATCHED THEN
                UPDATE SET DistinguishedName = @DistinguishedName, ObjectSid = @ObjectSid, DisplayName = @DisplayName,
                    IsEnabled = @IsEnabled, ComputedRiskScore = @ComputedRiskScore, RiskScoreCalculatedDate = SYSUTCDATETIME(),
                    LastSeenDate = SYSUTCDATETIME(), PossibleExistingAccountKey = @PossibleExistingAccountKey,
                    -- D-385: how this run found it; WhenCreated only when this run read it.
                    FoundBy = @FoundBy, ScopeKey = @ScopeKey, WhenCreated = COALESCE(@WhenCreated, tgt.WhenCreated),
                    -- D-233: the classification attributes only when this run read them; the override columns never.
                    UserPrincipalName = CASE WHEN @AttributesRead = 1 THEN @UserPrincipalName ELSE tgt.UserPrincipalName END,
                    EmployeeId = CASE WHEN @AttributesRead = 1 THEN @EmployeeId ELSE tgt.EmployeeId END,
                    EmployeeNumber = CASE WHEN @AttributesRead = 1 THEN @EmployeeNumber ELSE tgt.EmployeeNumber END,
                    DirectoryAttributes = CASE WHEN @AttributesRead = 1 THEN @DirectoryAttributes ELSE tgt.DirectoryAttributes END,
                    AttributesReadDate = CASE WHEN @AttributesRead = 1 THEN SYSUTCDATETIME() ELSE tgt.AttributesReadDate END
            WHEN NOT MATCHED THEN
                INSERT (DomainName, SamAccountName, DistinguishedName, ObjectSid, DisplayName, IsEnabled,
                        ComputedRiskScore, RiskScoreCalculatedDate, DiscoveredDate, LastSeenDate, PossibleExistingAccountKey,
                        UserPrincipalName, EmployeeId, EmployeeNumber, DirectoryAttributes, AttributesReadDate, FoundBy, ScopeKey, WhenCreated)
                VALUES (@DomainName, @SamAccountName, @DistinguishedName, @ObjectSid, @DisplayName, @IsEnabled,
                        @ComputedRiskScore, SYSUTCDATETIME(), SYSUTCDATETIME(), SYSUTCDATETIME(), @PossibleExistingAccountKey,
                        @UserPrincipalName, @EmployeeId, @EmployeeNumber, @DirectoryAttributes,
                        CASE WHEN @AttributesRead = 1 THEN SYSUTCDATETIME() END, @FoundBy, @ScopeKey, @WhenCreated)
            OUTPUT INSERTED.DiscoveredAccountKey;
            """;
        return await connection.QuerySingleAsync<int>(sql, new
        {
            candidate.DomainName,
            candidate.SamAccountName,
            candidate.DistinguishedName,
            candidate.ObjectSid,
            candidate.DisplayName,
            candidate.IsEnabled,
            ComputedRiskScore = computedRiskScore,
            candidate.PossibleExistingAccountKey,
            candidate.AttributesRead,
            candidate.UserPrincipalName,
            candidate.EmployeeId,
            candidate.EmployeeNumber,
            candidate.DirectoryAttributes,
            candidate.FoundBy,
            candidate.ScopeKey,
            candidate.WhenCreated
        });
    }

    /// <summary>
    /// Requested directly (2026-09-16): the workflow for moving a discovered
    /// account into onboarding tracking. Inserts (or finds an existing) real
    /// dbo.fact_account row under the 'DISCOVERY' source (already present in
    /// dim_source_system -- confirmed directly, just never wired to a load
    /// procedure before now), keyed on ObjectSid -- a stable, already-known
    /// unique value, giving this natural idempotency: re-accepting an
    /// already-accepted candidate is a no-op, not a duplicate-key error.
    /// Creates its fact_account_progress row synchronously (Stage
    /// "Discovered" / Status "Not Started", mirroring
    /// usp_Load_FactAccountProgress's own shape -- AccountTypeKey/SORKey
    /// left NULL, same as any account with no PlatformKey yet) rather than
    /// waiting for the next nightly Load, so it shows up in the Account
    /// Progress list immediately. Relies on usp_Load_AccountProgressAutoAdvance
    /// (Database/02_BlueTrack_Baseline_EtlLoads.sql) skipping DISCOVERY-sourced
    /// accounts -- otherwise the next nightly Load would wrongly auto-promote
    /// this account straight to "Onboarded to Vault" (see the comment above
    /// that procedure).
    /// </summary>
    public async Task<long> AcceptAsync(int discoveredAccountKey, int reviewedByUserKey)
    {
        using var connection = connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();

        var candidate = await connection.QuerySingleOrDefaultAsync<(string DomainName, string SamAccountName, string? DisplayName, string? ObjectSid, string Status, long? ResolvedAccountKey)>(
            "SELECT DomainName, SamAccountName, DisplayName, ObjectSid, Status, ResolvedAccountKey FROM web.discovered_account WHERE DiscoveredAccountKey = @DiscoveredAccountKey",
            new { DiscoveredAccountKey = discoveredAccountKey }, transaction);
        if (candidate.Status is null)
        {
            throw ApiProblemException.NotFound($"Discovered account {discoveredAccountKey} doesn't exist.");
        }

        if (candidate.Status == "Accepted" && candidate.ResolvedAccountKey is not null)
        {
            transaction.Commit();
            return candidate.ResolvedAccountKey.Value;
        }

        if (string.IsNullOrWhiteSpace(candidate.ObjectSid))
        {
            // D-194: 409 -- the record itself (not the request) lacks what accepting needs.
            throw ApiProblemException.Conflict("This discovered account has no SID recorded, so it can't be accepted without a stable unique identifier.");
        }

        var accountName = string.IsNullOrWhiteSpace(candidate.DisplayName)
            ? $"{candidate.SamAccountName} ({candidate.DomainName})"
            : $"{candidate.DisplayName} ({candidate.DomainName})";

        const string acceptSql = """
            DECLARE @DiscoveryKey INT = (SELECT SourceSystemKey FROM dbo.dim_source_system WHERE SourceSystemCode = 'DISCOVERY');
            DECLARE @DiscoveredStageKey INT = dbo.fn_StartStageKey();   -- D-284
            DECLARE @NotStartedStatusKey INT = (SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = 'Not Started');
            DECLARE @AccountKey BIGINT;

            SELECT @AccountKey = AccountKey FROM dbo.fact_account WHERE SourceSystemKey = @DiscoveryKey AND SourceAccountId = @ObjectSid;

            IF @AccountKey IS NULL
            BEGIN
                INSERT INTO dbo.fact_account (SourceSystemKey, SourceAccountId, AccountName, UserName, PlatformLogonDomain, IsDeleted, CreatedDate)
                VALUES (@DiscoveryKey, @ObjectSid, @AccountName, @SamAccountName, @DomainName, 0, CAST(SYSUTCDATETIME() AS DATE));
                SET @AccountKey = SCOPE_IDENTITY();
            END

            IF NOT EXISTS (SELECT 1 FROM dbo.fact_account_progress WHERE AccountKey = @AccountKey)
            BEGIN
                INSERT INTO dbo.fact_account_progress (AccountKey, CurrentStageKey, CurrentStatusKey)
                VALUES (@AccountKey, @DiscoveredStageKey, @NotStartedStatusKey);
            END

            SELECT @AccountKey;
            """;

        var accountKey = await connection.QuerySingleAsync<long>(acceptSql, new
        {
            candidate.ObjectSid,
            AccountName = accountName,
            candidate.SamAccountName,
            candidate.DomainName
        }, transaction);

        await connection.ExecuteAsync(
            """
            UPDATE web.discovered_account
            SET Status = 'Accepted', ResolvedAccountKey = @AccountKey, ReviewedBy = @ReviewedByUserKey, ReviewedDate = SYSUTCDATETIME()
            WHERE DiscoveredAccountKey = @DiscoveredAccountKey
            """,
            new { AccountKey = accountKey, ReviewedByUserKey = reviewedByUserKey, DiscoveredAccountKey = discoveredAccountKey }, transaction);

        transaction.Commit();
        return accountKey;
    }

    /// <summary>Marks a candidate resolved with no dbo.fact_account write -- false positives, or the already-onboarded case (PossibleExistingAccountKey already flags that for the reviewer).</summary>
    public async Task DismissAsync(int discoveredAccountKey, int reviewedByUserKey)
    {
        using var connection = connectionFactory.Create();
        // D-194: an Accepted candidate already has an account in tracking, so dismissing it is a 409; a missing one is 404.
        var status = await connection.QuerySingleOrDefaultAsync<string?>(
            """
            DECLARE @Status NVARCHAR(50) = (SELECT Status FROM web.discovered_account WHERE DiscoveredAccountKey = @DiscoveredAccountKey);
            UPDATE web.discovered_account
            SET Status = 'Dismissed', ReviewedBy = @ReviewedByUserKey, ReviewedDate = SYSUTCDATETIME()
            WHERE DiscoveredAccountKey = @DiscoveredAccountKey AND Status <> 'Accepted';
            SELECT @Status;
            """,
            new { ReviewedByUserKey = reviewedByUserKey, DiscoveredAccountKey = discoveredAccountKey });
        if (status is null) throw ApiProblemException.NotFound($"Discovered account {discoveredAccountKey} doesn't exist.");
        if (status == "Accepted") throw ApiProblemException.Conflict("This discovered account was already accepted into tracking, so it can't be dismissed.");
    }

    /// <summary>UI review W5-4: undoes a dismiss -- a Dismissed candidate is New again. 404 when it doesn't exist, 409 when it isn't dismissed.</summary>
    public async Task RestoreAsync(int discoveredAccountKey, int reviewedByUserKey)
    {
        using var connection = connectionFactory.Create();
        var status = await connection.QuerySingleOrDefaultAsync<string?>(
            """
            DECLARE @Status NVARCHAR(50) = (SELECT Status FROM web.discovered_account WHERE DiscoveredAccountKey = @DiscoveredAccountKey);
            UPDATE web.discovered_account
            SET Status = 'New', ReviewedBy = @ReviewedByUserKey, ReviewedDate = SYSUTCDATETIME()
            WHERE DiscoveredAccountKey = @DiscoveredAccountKey AND Status = 'Dismissed';
            SELECT @Status;
            """,
            new { ReviewedByUserKey = reviewedByUserKey, DiscoveredAccountKey = discoveredAccountKey });
        if (status is null) throw ApiProblemException.NotFound($"Discovered account {discoveredAccountKey} doesn't exist.");
        if (status != "Dismissed") throw ApiProblemException.Conflict("This discovered account isn't dismissed, so there is nothing to restore.");
    }

    /// <summary>Replace-all-on-save -- mirrors TargetRepository's own convention for a Target's identifiers (small nested collection, no incremental diffing).</summary>
    public async Task ReplaceAccessGroupMappingsAsync(int discoveredAccountKey, IReadOnlyList<int> accessGroupKeys)
    {
        using var connection = connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();

        await connection.ExecuteAsync(
            "DELETE FROM web.discovered_account_access_group_map WHERE DiscoveredAccountKey = @DiscoveredAccountKey",
            new { DiscoveredAccountKey = discoveredAccountKey }, transaction);

        if (accessGroupKeys.Count > 0)
        {
            await connection.ExecuteAsync(
                "INSERT INTO web.discovered_account_access_group_map (DiscoveredAccountKey, AccessGroupKey) VALUES (@DiscoveredAccountKey, @AccessGroupKey)",
                accessGroupKeys.Select(key => new { DiscoveredAccountKey = discoveredAccountKey, AccessGroupKey = key }), transaction);
        }

        transaction.Commit();
    }

    private static readonly IReadOnlyDictionary<string, string> SortableColumns = new Dictionary<string, string>
    {
        ["domainName"] = "da.DomainName",
        ["samAccountName"] = "da.SamAccountName",
        ["computedRiskScore"] = "da.ComputedRiskScore",
        ["discoveredDate"] = "da.DiscoveredDate",
        ["lastSeenDate"] = "da.LastSeenDate",
        ["accountClass"] = "da.AccountClass",
        ["ownerSamAccountName"] = "da.OwnerSamAccountName",
        ["foundBy"] = "da.FoundBy",           // D-385
        ["whenCreated"] = "da.WhenCreated"    // D-385
    };

    private const string SelectSql = """
        SELECT
            da.DiscoveredAccountKey, da.DomainName, da.SamAccountName, da.DistinguishedName, da.ObjectSid,
            da.DisplayName, da.IsEnabled, da.ComputedRiskScore, da.RiskScoreCalculatedDate,
            da.DiscoveredDate, da.LastSeenDate, da.PossibleExistingAccountKey,
            fa.AccountName AS PossibleExistingAccountName,
            band.BandName AS RiskScoreBandName,
            da.Status, da.ResolvedAccountKey, da.ReviewedBy, da.ReviewedDate,
            da.AccountClass, da.ClassSource, da.ClassRuleKey,
            cr.RuleType AS ClassRuleType, cr.AttributeName AS ClassRuleAttributeName, cr.Operator AS ClassRuleOperator, cr.Value AS ClassRuleValue,
            da.OwnerSamAccountName, da.OwnerDisplayName, da.OwnerSource,
            da.ClassOverride, da.OwnerOverrideSamAccountName, overrideBy.DisplayName AS OverrideByName, da.OverrideDate,
            da.UserPrincipalName, da.EmployeeId,
            da.FoundBy, da.ScopeKey, scope.DistinguishedName AS ScopeDistinguishedName, da.WhenCreated
        FROM web.discovered_account da
        LEFT JOIN web.ad_discovery_scope scope ON scope.AdDiscoveryScopeKey = da.ScopeKey
        LEFT JOIN dbo.fact_account fa ON fa.AccountKey = da.PossibleExistingAccountKey
        LEFT JOIN web.account_classification_rule cr ON cr.AccountClassificationRuleKey = da.ClassRuleKey
        LEFT JOIN web.app_user overrideBy ON overrideBy.UserKey = da.OverrideBy
        LEFT JOIN web.dim_risk_score_band band ON da.ComputedRiskScore BETWEEN band.MinScore AND band.MaxScore
        """;

    /// <summary>Backs the Discovered Accounts report -- defaults to Status='New' only (Accepted/Dismissed rows stay in the table for audit history, not deleted, just filtered out of the default view); pass a null status to see every row regardless of status, for a possible future audit view. D-124 Phase 3-style paging.</summary>
    public async Task<IReadOnlyList<DiscoveredAccount>> GetListAsync(
        IReadOnlyList<(string Field, bool Descending)>? sortBy = null,
        int? page = null,
        int? pageSize = null,
        string? status = "New",
        string? accountClass = null,
        DiscoveredAccountFilter? filter = null)
    {
        var (normalizedPage, normalizedPageSize) = PagingParams.Normalize(page, pageSize);
        return await QueryListAsync(sortBy, status, accountClass, filter, PagingParams.Offset(normalizedPage, normalizedPageSize), normalizedPageSize);
    }

    /// <summary>D-220: every row of the report (all pages, same order and Status filter), up to maxRows -- for the export.</summary>
    public Task<IReadOnlyList<DiscoveredAccount>> GetExportRowsAsync(IReadOnlyList<(string Field, bool Descending)>? sortBy, int maxRows, string? status = "New", string? accountClass = null,
        DiscoveredAccountFilter? filter = null) =>
        QueryListAsync(sortBy, status, accountClass, filter, 0, maxRows);

    /// <summary>
    /// D-233: the report's Class filter (Primary/Secondary/Admin/Service/Unknown; null: every row). D-385: Found by
    /// (Group/OU/Both), New in the last N days (by the AD account's WhenCreated), and Not seen in the last run (Last
    /// seen before the start of the latest discovery run that read at least one domain).
    /// </summary>
    private const string FilterSql = """
        (@Status IS NULL OR da.Status = @Status)
        AND (@AccountClass IS NULL OR da.AccountClass = @AccountClass)
        AND (@FoundBy IS NULL OR da.FoundBy = @FoundBy)
        AND (@NewWithinDays IS NULL OR da.WhenCreated >= DATEADD(DAY, -@NewWithinDays, SYSUTCDATETIME()))
        AND (@NotSeenInLastRun = 0 OR da.LastSeenDate < (
            SELECT MAX(r.StartedAt) FROM web.ad_discovery_run r WHERE r.Status IN ('Succeeded', 'Partial')))
        """;

    private static object FilterParameters(string? status, string? accountClass, DiscoveredAccountFilter? filter) => new
    {
        Status = status,
        AccountClass = accountClass,
        filter?.FoundBy,
        filter?.NewWithinDays,
        NotSeenInLastRun = filter?.NotSeenInLastRun ?? false
    };

    private async Task<IReadOnlyList<DiscoveredAccount>> QueryListAsync(IReadOnlyList<(string Field, bool Descending)>? sortBy, string? status, string? accountClass,
        DiscoveredAccountFilter? filter, int offset, int fetch)
    {
        using var connection = connectionFactory.Create();
        var sql = $"""
            {SelectSql}
            WHERE {FilterSql}
            ORDER BY {BuildOrderByClause(sortBy)}
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY
            """;
        var parameters = new DynamicParameters(FilterParameters(status, accountClass, filter));
        parameters.Add("Offset", offset);
        parameters.Add("PageSize", fetch);
        var rows = await connection.QueryAsync<DiscoveredAccount>(sql, parameters);
        return rows.AsList();
    }

    /// <summary>Grand total regardless of Status, matching this app's own GetTotalCountAsync convention elsewhere (e.g. AccessGroupRepository) -- GetFilteredCountAsync below is what actually matches the default Status='New' view.</summary>
    public async Task<int> GetTotalCountAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<int>("SELECT COUNT(*) FROM web.discovered_account");
    }

    public async Task<int> GetFilteredCountAsync(string? status = "New", string? accountClass = null, DiscoveredAccountFilter? filter = null)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<int>(
            $"SELECT COUNT(*) FROM web.discovered_account da WHERE {FilterSql}",
            FilterParameters(status, accountClass, filter));
    }

    /// <summary>
    /// D-385: the accounts found by OU (alone or with a group) that were first seen during the given discovery run,
    /// newest first, at most <paramref name="max"/>, and how many there are in all. Backs the New account found in a
    /// discovery OU notification.
    /// </summary>
    public async Task<(IReadOnlyList<DiscoveredAccount> Accounts, int Total)> GetFirstSeenByOuAsync(DateTime runStartedAt, DateTime runFinishedAt, int max)
    {
        using var connection = connectionFactory.Create();
        const string where = """
            da.FoundBy IN ('OU', 'Both') AND da.DiscoveredDate >= @runStartedAt AND da.DiscoveredDate <= @runFinishedAt
            """;
        using var grid = await connection.QueryMultipleAsync($"""
            {SelectSql}
            WHERE {where}
            ORDER BY da.ComputedRiskScore DESC, da.DomainName, da.SamAccountName
            OFFSET 0 ROWS FETCH NEXT @max ROWS ONLY;
            SELECT COUNT(*) FROM web.discovered_account da WHERE {where};
            """, FirstSeenParameters(runStartedAt, runFinishedAt, max));
        var accounts = (await grid.ReadAsync<DiscoveredAccount>()).AsList();
        var total = await grid.ReadSingleAsync<int>();
        return (accounts, total);
    }

    /// <summary>
    /// The run's times go as datetime2, like the columns they bound: as Dapper's default datetime (1/300 s) the
    /// start could round up past an account the run saw in its first milliseconds, and the end round down
    /// before one it saw in its last, leaving them out of the notification (D-387's rounding, here in D-385).
    /// </summary>
    internal static DynamicParameters FirstSeenParameters(DateTime runStartedAt, DateTime runFinishedAt, int max)
    {
        var parameters = new DynamicParameters(new { max });
        parameters.Add(nameof(runStartedAt), runStartedAt, DbType.DateTime2);
        parameters.Add(nameof(runFinishedAt), runFinishedAt, DbType.DateTime2);
        return parameters;
    }

    private static string BuildOrderByClause(IReadOnlyList<(string Field, bool Descending)>? sortBy)
    {
        if (sortBy is not { Count: > 0 })
        {
            return "da.ComputedRiskScore DESC";
        }

        var clauses = sortBy
            .Where(s => SortableColumns.ContainsKey(s.Field))
            .Select(s => $"{SortableColumns[s.Field]} {(s.Descending ? "DESC" : "ASC")}")
            .ToList();

        return clauses.Count > 0 ? string.Join(", ", clauses) : "da.ComputedRiskScore DESC";
    }

    /// <summary>Every AccessGroupKey a discovered account matched -- App/Api/AdDiscovery reads dim_access_group directly for the candidate list; this is what the report needs to show which groups drove the score.</summary>
    public async Task<IReadOnlyList<(int AccessGroupKey, string GroupName)>> GetMatchedAccessGroupsAsync(int discoveredAccountKey)
    {
        using var connection = connectionFactory.Create();
        const string sql = """
            SELECT ag.AccessGroupKey, ag.GroupName
            FROM web.discovered_account_access_group_map m
            JOIN web.dim_access_group ag ON ag.AccessGroupKey = m.AccessGroupKey
            WHERE m.DiscoveredAccountKey = @DiscoveredAccountKey
            ORDER BY ag.GroupName
            """;
        var rows = await connection.QueryAsync<(int, string)>(sql, new { DiscoveredAccountKey = discoveredAccountKey });
        return rows.AsList();
    }
}
