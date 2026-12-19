using System.Data;
using Dapper;
using BlueTrack.Api.Models;
using BlueTrack.Api.RiskScoring;

namespace BlueTrack.Api.Data;

/// <summary>Backs the new Access Groups admin page (Design_Risk-Scoring.md, D-101-105, Phase A).</summary>
public sealed class AccessGroupRepository(IDbConnectionFactory connectionFactory)
{
    // D-121: sort field whitelist -- the requested field comes straight off
    // the query string, so this guards against SQL injection in the ORDER
    // BY clause (same pattern as AccountProgressRepository/RiskExceptionRepository).
    private static readonly IReadOnlyDictionary<string, string> SortableColumns = new Dictionary<string, string>
    {
        ["groupName"] = "g.GroupName",
        ["groupIdentifier"] = "g.GroupIdentifier",
        ["groupScope"] = "g.GroupScope",
        ["sorTypeName"] = "st.SorTypeName",
        ["baseRiskScore"] = "g.BaseRiskScore",
        ["computedRiskScore"] = "g.ComputedRiskScore",
        ["modifiedDate"] = "g.ModifiedDate"
    };

    private const string SelectSql = """
        SELECT g.AccessGroupKey, g.GroupName, g.GroupIdentifier, g.GroupScope, g.FoundOnTargetKey,
               t.TargetName AS FoundOnTargetName, g.DiscoverySource, g.SorTypeKey, st.SorTypeName, g.SorAddress,
               g.BaseRiskScore, g.ComputedRiskScore, g.IsRiskScoreStale, g.Description, g.ModifiedDate,
               g.AdMissingSince, ads.DistinguishedName AS AdScopeDistinguishedName
        FROM web.dim_access_group g
        LEFT JOIN web.dim_target t ON t.TargetKey = g.FoundOnTargetKey
        LEFT JOIN web.dim_sor_type st ON st.SorTypeKey = g.SorTypeKey
        LEFT JOIN web.ad_discovery_scope ads ON ads.AdDiscoveryScopeKey = g.AdScopeKey
        """;

    // D-124 Phase 3: shared between GetAllAsync and GetFilteredCountAsync so
    // the filtered-count query mirrors the list query's own WHERE clause
    // exactly -- the only real difference is paging/ORDER BY, which a COUNT
    // doesn't need.
    private const string FilterWhereSql = """
        WHERE (@GroupScope IS NULL OR g.GroupScope = @GroupScope)
          AND (@SorTypeName IS NULL OR st.SorTypeName = @SorTypeName)
          -- D-409: one tag.
          AND (@Tag IS NULL OR EXISTS (SELECT 1 FROM web.access_group_tag fgt JOIN web.tag ftg ON ftg.TagKey = fgt.TagKey WHERE fgt.AccessGroupKey = g.AccessGroupKey AND ftg.TagName = @Tag))
        """;

    /// <summary>D-121: stacked filters (scope/SOR type) plus multi-column sort, same pattern as the D-42 pages. D-124 Phase 3: page/pageSize add SQL Server OFFSET/FETCH paging after the ORDER BY.</summary>
    public async Task<IReadOnlyList<AccessGroupSummary>> GetAllAsync(
        string? groupScope = null,
        string? sorTypeName = null,
        IReadOnlyList<(string Field, bool Descending)>? sortBy = null,
        int? page = null,
        int? pageSize = null,
        string? tag = null,
        int? exportLimit = null)
    {
        using var connection = connectionFactory.Create();
        var (normalizedPage, normalizedPageSize) = PagingParams.Normalize(page, pageSize);
        // D-420: an export reads every matching row from the first, up to its row limit, not one page.
        if (exportLimit is { } limit) (normalizedPage, normalizedPageSize) = (1, limit);
        var sql = $"""
            {SelectSql}
            {FilterWhereSql}
            ORDER BY {BuildOrderByClause(sortBy)}
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY
            """;
        var rows = await connection.QueryAsync<AccessGroupSummary>(sql, new
        {
            GroupScope = groupScope,
            SorTypeName = sorTypeName,
            Tag = TargetRepository.NormalizeTag(tag),
            Offset = PagingParams.Offset(normalizedPage, normalizedPageSize),
            PageSize = normalizedPageSize
        });
        return rows.AsList();
    }

    /// <summary>
    /// D-124 Phase 4: a single Access Group by key -- backs the new routed
    /// Access Group Edit page (App/Web/src/views/AccessGroupEdit.vue), which
    /// needs to load one specific row directly rather than relying on an
    /// already-loaded list page, the way GetByKeyAsync already exists on
    /// RiskExceptionRepository for the same reason. Unlike GetAllAsync, this
    /// is never paginated -- a lookup by its own primary key needs no
    /// OFFSET/FETCH at all.
    /// </summary>
    public async Task<AccessGroupSummary?> GetByKeyAsync(int accessGroupKey)
    {
        using var connection = connectionFactory.Create();
        var sql = $"""
            {SelectSql}
            WHERE g.AccessGroupKey = @AccessGroupKey
            """;
        return await connection.QuerySingleOrDefaultAsync<AccessGroupSummary>(sql, new { AccessGroupKey = accessGroupKey });
    }

    /// <summary>
    /// AD Account Discovery feature (2026-09-16): every Access Group's
    /// AccessGroupKey/GroupName/GroupIdentifier, unpaginated -- GetAllAsync
    /// pages by design (D-124 Phase 3), which would silently truncate the set
    /// AdAccountDiscoveryService needs to bind every AD group in AD, not just
    /// one page of them.
    /// </summary>
    /// <summary>D-387: the discovery source of an Access Group AD discovery creates.</summary>
    public const string AdDiscoverySource = "AD discovery";

    /// <summary>
    /// D-387: a group AD discovery found under <paramref name="scope"/>. An existing Domain-scope Access Group is the
    /// same group when its identifier is the group's SID or DN; or its sAMAccountName, alone or after the domain's DNS
    /// or first-label name and a backslash, unless another domain's scope already found it. A match keeps its name,
    /// identifier, score and description (discovery repeats nightly) and is marked found by the scope. Otherwise a new
    /// Access Group: identifier the SID (else the DN), name the sAMAccountName, scope Domain, SOR type Domain at the
    /// domain, the scope's base risk score, the AD description, source "AD discovery". Returns whether it was created.
    /// </summary>
    public async Task<bool> MatchOrCreateFromDirectoryAsync(AdDiscovery.DirectoryGroup group, string domainName, AdDiscovery.AdDiscoveryScope scope, DateTime foundAt)
    {
        using var connection = connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();
        var firstLabel = domainName.Split('.')[0];
        var existing = await connection.QuerySingleOrDefaultAsync<int?>("""
            SELECT TOP (1) g.AccessGroupKey
            FROM web.dim_access_group g WITH (UPDLOCK, HOLDLOCK)
            LEFT JOIN web.ad_discovery_scope s ON s.AdDiscoveryScopeKey = g.AdScopeKey
            WHERE g.GroupScope = 'Domain' AND g.FoundOnTargetKey IS NULL
              AND ((@Sid IS NOT NULL AND g.GroupIdentifier = @Sid)
                OR (@Dn IS NOT NULL AND g.GroupIdentifier = @Dn)
                OR (g.GroupIdentifier IN (@Sam, @DomainSam, @LabelSam) AND (s.LdapConfigKey IS NULL OR s.LdapConfigKey = @LdapConfigKey)))
            ORDER BY CASE WHEN g.GroupIdentifier = @Sid THEN 0 WHEN g.GroupIdentifier = @Dn THEN 1 ELSE 2 END, g.AccessGroupKey
            """, new
            {
                Sid = group.ObjectSid, Dn = group.DistinguishedName, Sam = group.SamAccountName,
                DomainSam = $"{domainName}\\{group.SamAccountName}", LabelSam = $"{firstLabel}\\{group.SamAccountName}", scope.LdapConfigKey
            }, transaction);

        if (existing is { } key)
        {
            var update = new DynamicParameters(new { ScopeKey = scope.AdDiscoveryScopeKey, key });
            update.Add("foundAt", foundAt, DbType.DateTime2);
            await connection.ExecuteAsync(
                "UPDATE web.dim_access_group SET AdScopeKey = @ScopeKey, AdLastFoundAt = @foundAt, AdMissingSince = NULL WHERE AccessGroupKey = @key",
                update, transaction);
            transaction.Commit();
            return false;
        }

        await connection.ExecuteAsync("""
            INSERT INTO web.dim_access_group (GroupName, GroupIdentifier, GroupScope, DiscoverySource, BaseRiskScore, Description,
                                              SorTypeKey, SorAddress, AdScopeKey, AdLastFoundAt)
            VALUES (@GroupName, @GroupIdentifier, 'Domain', @Source, @BaseRiskScore, @Description,
                    (SELECT SorTypeKey FROM web.dim_sor_type WHERE SorTypeName = 'Domain'), @domainName, @ScopeKey, @foundAt)
            """, new
            {
                GroupName = group.SamAccountName,
                GroupIdentifier = group.ObjectSid ?? group.DistinguishedName ?? group.SamAccountName,
                Source = AdDiscoverySource,
                scope.BaseRiskScore,
                Description = string.IsNullOrWhiteSpace(group.Description) ? null : group.Description.Trim()[..Math.Min(group.Description.Trim().Length, 1000)],
                domainName,
                ScopeKey = scope.AdDiscoveryScopeKey
            }.WithDateTime2("foundAt", foundAt), transaction);
        transaction.Commit();
        return true;
    }

    /// <summary>
    /// D-387: after a domain's group searches finished, every Access Group last found by one of <paramref name="scopeKeys"/>
    /// before <paramref name="runStartedAt"/> is no longer found there: it is flagged (AdMissingSince, kept from the first
    /// run that missed it), never deleted. Returns how many such groups there are.
    /// </summary>
    public async Task<int> FlagMissingFromDirectoryAsync(IReadOnlyCollection<int> scopeKeys, DateTime runStartedAt)
    {
        if (scopeKeys.Count == 0) return 0;
        using var connection = connectionFactory.Create();
        return await connection.ExecuteAsync("""
            UPDATE web.dim_access_group SET AdMissingSince = COALESCE(AdMissingSince, SYSUTCDATETIME())
            WHERE AdScopeKey IN @scopeKeys AND (AdLastFoundAt IS NULL OR AdLastFoundAt < @runStartedAt)
            """, new { scopeKeys }.WithDateTime2("runStartedAt", runStartedAt));
    }

    public async Task<IReadOnlyList<(int AccessGroupKey, string GroupName, string GroupIdentifier)>> GetAllIdentifiersAsync()
    {
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<(int, string, string)>(
            "SELECT AccessGroupKey, GroupName, GroupIdentifier FROM web.dim_access_group");
        return rows.AsList();
    }

    /// <summary>D-121: the grand total row count under the same base (no filter) condition -- backs the X-Total-Count response header.</summary>
    public async Task<int> GetTotalCountAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<int>("SELECT COUNT(*) FROM web.dim_access_group");
    }

    /// <summary>D-124 Phase 3: how many rows match the current filter (ignoring paging) -- backs the new X-Filtered-Count header, distinct from GetTotalCountAsync's unfiltered grand total.</summary>
    public async Task<int> GetFilteredCountAsync(string? groupScope = null, string? sorTypeName = null, string? tag = null)
    {
        using var connection = connectionFactory.Create();
        var sql = $"""
            SELECT COUNT(*)
            FROM web.dim_access_group g
            LEFT JOIN web.dim_sor_type st ON st.SorTypeKey = g.SorTypeKey
            {FilterWhereSql}
            """;
        return await connection.QuerySingleAsync<int>(sql, new { GroupScope = groupScope, SorTypeName = sorTypeName, Tag = TargetRepository.NormalizeTag(tag) });
    }

    private static string BuildOrderByClause(IReadOnlyList<(string Field, bool Descending)>? sortBy)
    {
        if (sortBy is not { Count: > 0 })
        {
            return "g.GroupName ASC";
        }

        var clauses = sortBy
            .Where(s => SortableColumns.ContainsKey(s.Field))
            .Select(s => $"{SortableColumns[s.Field]} {(s.Descending ? "DESC" : "ASC")}")
            .ToList();

        return clauses.Count > 0 ? string.Join(", ", clauses) : "g.GroupName ASC";
    }

    /// <summary>D-425: the group's targets, tracked accounts and discovered AD accounts, the first <paramref name="limit"/> of each with its total; null when there's no such group.</summary>
    public async Task<AccessGroupRelations?> GetRelationsAsync(int accessGroupKey, int limit)
    {
        using var connection = connectionFactory.Create();
        using var multi = await connection.QueryMultipleAsync("""
            SELECT COUNT(*) FROM web.dim_access_group WHERE AccessGroupKey = @accessGroupKey;

            SELECT TOP (@limit) t.TargetKey, t.TargetName, dtt.DisplayName AS TargetTypeName
            FROM web.access_group_target_map m
            JOIN web.dim_target t ON t.TargetKey = m.TargetKey
            JOIN web.dim_target_type dtt ON dtt.TargetTypeKey = t.TargetTypeKey
            WHERE m.AccessGroupKey = @accessGroupKey
            ORDER BY t.TargetName, t.TargetKey;
            SELECT COUNT(*) FROM web.access_group_target_map WHERE AccessGroupKey = @accessGroupKey;

            SELECT TOP (@limit) fa.AccountKey, fa.AccountName, fa.UserName, fa.Address, ds.SafeKey, ds.SafeName
            FROM web.account_access_group_map m
            JOIN dbo.fact_account fa ON fa.AccountKey = m.AccountKey
            LEFT JOIN dbo.dim_safe ds ON ds.SafeKey = fa.SafeKey
            WHERE m.AccessGroupKey = @accessGroupKey AND fa.IsDeleted = 0
            ORDER BY COALESCE(fa.UserName, fa.AccountName), fa.AccountKey;
            SELECT COUNT(*) FROM web.account_access_group_map m JOIN dbo.fact_account fa ON fa.AccountKey = m.AccountKey
            WHERE m.AccessGroupKey = @accessGroupKey AND fa.IsDeleted = 0;

            SELECT TOP (@limit) d.DiscoveredAccountKey, d.DomainName, d.SamAccountName, d.DisplayName, d.ResolvedAccountKey
            FROM web.discovered_account_access_group_map m
            JOIN web.discovered_account d ON d.DiscoveredAccountKey = m.DiscoveredAccountKey
            WHERE m.AccessGroupKey = @accessGroupKey
            ORDER BY d.DomainName, d.SamAccountName;
            SELECT COUNT(*) FROM web.discovered_account_access_group_map WHERE AccessGroupKey = @accessGroupKey;
            """, new { accessGroupKey, limit });
        if (await multi.ReadSingleAsync<int>() == 0) return null;
        var targets = (await multi.ReadAsync<AccessGroupTarget>()).AsList();
        var targetTotal = await multi.ReadSingleAsync<int>();
        var accounts = (await multi.ReadAsync<AccessGroupAccount>()).AsList();
        var accountTotal = await multi.ReadSingleAsync<int>();
        var discovered = (await multi.ReadAsync<AccessGroupDiscoveredAccount>()).AsList();
        var discoveredTotal = await multi.ReadSingleAsync<int>();
        return new AccessGroupRelations
        {
            Limit = limit, Targets = targets, TargetTotal = targetTotal, Accounts = accounts, AccountTotal = accountTotal,
            DiscoveredAccounts = discovered, DiscoveredAccountTotal = discoveredTotal
        };
    }

    /// <summary>D-121: web.dim_sor_type reference data for the SOR Type dropdown, mirroring TargetRepository.GetIdentifierTypesAsync()'s shape.</summary>
    public async Task<IReadOnlyList<SorTypeSummary>> GetSorTypesAsync()
    {
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<SorTypeSummary>("SELECT SorTypeKey, SorTypeName FROM web.dim_sor_type ORDER BY SorTypeName");
        return rows.AsList();
    }

    public async Task<int> CreateAsync(SaveAccessGroupRequest request, int? modifiedByUserKey)
    {
        using var connection = connectionFactory.Create();
        await EnsureNoDuplicateAsync(connection, request, excludingAccessGroupKey: null);
        const string sql = """
            INSERT INTO web.dim_access_group
                (GroupName, GroupIdentifier, GroupScope, FoundOnTargetKey, DiscoverySource, SorTypeKey, SorAddress, BaseRiskScore, Description,
                 IsRiskScoreStale, CreatedBy, ModifiedBy, ModifiedDate)
            OUTPUT inserted.AccessGroupKey
            VALUES
                (@GroupName, @GroupIdentifier, @GroupScope, @FoundOnTargetKey, @DiscoverySource, @SorTypeKey, @SorAddress, @BaseRiskScore, @Description,
                 1, @ModifiedBy, @ModifiedBy, SYSUTCDATETIME())
            """;
        return await connection.QuerySingleAsync<int>(sql, new
        {
            request.GroupName,
            request.GroupIdentifier,
            request.GroupScope,
            request.FoundOnTargetKey,
            request.DiscoverySource,
            request.SorTypeKey,
            request.SorAddress,
            request.BaseRiskScore,
            request.Description,
            ModifiedBy = modifiedByUserKey
        });
    }

    public async Task UpdateAsync(int accessGroupKey, SaveAccessGroupRequest request, int? modifiedByUserKey)
    {
        using var connection = connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();

        await EnsureNoDuplicateAsync(connection, request, excludingAccessGroupKey: accessGroupKey, transaction);

        var previous = await connection.QuerySingleAsync<(int BaseRiskScore, string GroupScope, int? FoundOnTargetKey)>(
            "SELECT BaseRiskScore, GroupScope, FoundOnTargetKey FROM web.dim_access_group WHERE AccessGroupKey = @AccessGroupKey",
            new { AccessGroupKey = accessGroupKey }, transaction);

        // BaseRiskScore feeds directly into ComputedRiskScore -- any edit here
        // marks the score stale, same explicit-staleness convention Phase D's
        // load procedures will also follow for ETL-driven changes.
        const string sql = """
            UPDATE web.dim_access_group
            SET GroupName = @GroupName, GroupIdentifier = @GroupIdentifier, GroupScope = @GroupScope,
                FoundOnTargetKey = @FoundOnTargetKey, DiscoverySource = @DiscoverySource, SorTypeKey = @SorTypeKey,
                SorAddress = @SorAddress, BaseRiskScore = @BaseRiskScore,
                Description = @Description, IsRiskScoreStale = 1, ModifiedBy = @ModifiedBy, ModifiedDate = SYSUTCDATETIME()
            WHERE AccessGroupKey = @AccessGroupKey
            """;
        await connection.ExecuteAsync(sql, new
        {
            AccessGroupKey = accessGroupKey,
            request.GroupName,
            request.GroupIdentifier,
            request.GroupScope,
            request.FoundOnTargetKey,
            request.DiscoverySource,
            request.SorTypeKey,
            request.SorAddress,
            request.BaseRiskScore,
            request.Description,
            ModifiedBy = modifiedByUserKey
        }, transaction);

        // BaseRiskScore, GroupScope and FoundOnTargetKey all feed into what a
        // member Account reaches per ufn_ReachableRiskValues -- any of the
        // three changing means every current member Account needs restaling,
        // not just this Access Group's own row (already marked above).
        if (request.BaseRiskScore != previous.BaseRiskScore || request.GroupScope != previous.GroupScope || request.FoundOnTargetKey != previous.FoundOnTargetKey)
        {
            await RiskScoreStalenessPropagator.MarkEntitiesReachingAccessGroupStaleAsync(connection, transaction, accessGroupKey);
        }

        transaction.Commit();
    }

    public async Task DeleteAsync(int accessGroupKey)
    {
        using var connection = connectionFactory.Create();
        await connection.ExecuteAsync("DELETE FROM web.dim_access_group WHERE AccessGroupKey = @AccessGroupKey", new { AccessGroupKey = accessGroupKey });
    }

    /// <summary>D-190: "Select all matching" -- the keys of access groups matching the list's filters, at most <paramref name="limit"/>.</summary>
    public async Task<IReadOnlyList<int>> GetFilteredKeysAsync(string? groupScope, string? sorTypeName, int limit, string? tag = null)
    {
        using var connection = connectionFactory.Create();
        var sql = $"SELECT TOP (@Limit) g.AccessGroupKey FROM web.dim_access_group g\nLEFT JOIN web.dim_sor_type st ON st.SorTypeKey = g.SorTypeKey\n{FilterWhereSql}\nORDER BY g.GroupName, g.AccessGroupKey";
        return (await connection.QueryAsync<int>(sql, new { GroupScope = groupScope, SorTypeName = sorTypeName, Limit = limit, Tag = TargetRepository.NormalizeTag(tag) })).AsList();
    }

    /// <summary>
    /// D-122: uniqueness is (GroupName, GroupIdentifier, FoundOnTargetKey),
    /// NOT GroupIdentifier alone -- a Local group's SID (e.g. BUILTIN\
    /// Administrators, S-1-5-32-544) is identical on every server, so the
    /// same name+SID legitimately repeats once per distinct FoundOnTargetKey.
    /// FoundOnTargetKey is NULL for Domain-scope groups, and NULL <> NULL in
    /// SQL, so a naive equality check would let a Domain group duplicate
    /// silently -- the OR clause below treats two NULLs as equal for this
    /// comparison, matching the NULL-safe DB constraint
    /// (FoundOnTargetKeyForUniqueness, 04_BlueTrack_Baseline_WebSchema.sql).
    /// </summary>
    private static async Task EnsureNoDuplicateAsync(IDbConnection connection, SaveAccessGroupRequest request, int? excludingAccessGroupKey, IDbTransaction? transaction = null)
    {
        const string sql = """
            SELECT 1 FROM web.dim_access_group
            WHERE (@ExcludingAccessGroupKey IS NULL OR AccessGroupKey <> @ExcludingAccessGroupKey)
              AND GroupName = @GroupName
              AND GroupIdentifier = @GroupIdentifier
              AND (FoundOnTargetKey = @FoundOnTargetKey OR (FoundOnTargetKey IS NULL AND @FoundOnTargetKey IS NULL))
            """;
        var duplicate = await connection.QuerySingleOrDefaultAsync<int?>(sql, new
        {
            request.GroupName,
            request.GroupIdentifier,
            request.FoundOnTargetKey,
            ExcludingAccessGroupKey = excludingAccessGroupKey
        }, transaction);

        if (duplicate is not null)
        {
            var foundOnDescription = request.FoundOnTargetKey is null ? "no Target (Domain scope)" : $"Target #{request.FoundOnTargetKey}";
            throw new DuplicateAccessGroupException(
                $"An Access Group named '{request.GroupName}' with identifier '{request.GroupIdentifier}' already exists for {foundOnDescription}.");
        }
    }
}

/// <summary>D-387: Dapper sends a DateTime as SQL datetime (1/300 s); these times are compared with each other, so they go as datetime2.</summary>
internal static class DateTime2Parameters
{
    public static DynamicParameters WithDateTime2(this object values, string name, DateTime value)
    {
        var parameters = new DynamicParameters(values);
        parameters.Add(name, value, DbType.DateTime2);
        return parameters;
    }
}
