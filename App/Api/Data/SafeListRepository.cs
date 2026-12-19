using Dapper;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Data;

/// <summary>D-423: the Safes list -- every Safe with its accounts, risk, members and policy result; filter, sort, paging.</summary>
public sealed class SafeListRepository(IDbConnectionFactory connectionFactory)
{
    public static readonly string[] PolicyResults = ["Compliant", "Failing", "NoPolicy", "NotChecked"];

    // The requested sort field comes off the query string: only these columns reach the ORDER BY.
    private static readonly IReadOnlyDictionary<string, string> SortableColumns = new Dictionary<string, string>
    {
        ["safeName"] = "s.SafeName",
        ["source"] = "s.Source",
        ["applicationCode"] = "s.ApplicationCode",
        ["accountCount"] = "s.AccountCount",
        ["highestRiskScore"] = "s.HighestRiskScore",
        ["managingCPM"] = "s.ManagingCPM",
        ["memberCount"] = "s.MemberCount",
        ["policyResult"] = "s.PolicyResult"
    };

    // Accounts and members are counted once per Safe, then joined, so a sort on a count doesn't recount per row.
    private const string BaseSql = """
        WITH acct AS (
            SELECT fa.SafeKey, COUNT(*) AS AccountCount, MAX(ars.EffectiveRiskScore) AS HighestRiskScore
            FROM dbo.fact_account fa
            LEFT JOIN web.account_risk_score ars ON ars.AccountKey = fa.AccountKey
            WHERE fa.IsDeleted = 0
            GROUP BY fa.SafeKey
        ), mem AS (
            -- Direct members: users, groups and unresolved members, not CyberArk's built-in users.
            SELECT SafeKey, COUNT(*) AS MemberCount
            FROM dbo.fact_safe_entitlement
            WHERE NOT (MemberType = 'User' AND ISNULL(IsPredefinedUser, 0) = 1)
            GROUP BY SafeKey
        ), s AS (
            SELECT ds.SafeKey, ds.SafeName, ss.SourceSystemCode AS Source, ds.ApplicationKey, da.ApplicationCode, da.ApplicationName,
                   ISNULL(acct.AccountCount, 0) AS AccountCount, acct.HighestRiskScore, band.BandName AS HighestRiskBandName,
                   ds.ManagingCPM, ISNULL(mem.MemberCount, 0) AS MemberCount, p.PolicyName,
                   CASE WHEN r.SafeKey IS NULL THEN 'NotChecked' WHEN r.IsCompliant IS NULL THEN 'NoPolicy'
                        WHEN r.IsCompliant = 1 THEN 'Compliant' ELSE 'Failing' END AS PolicyResult
            FROM dbo.dim_safe ds
            JOIN dbo.dim_source_system ss ON ss.SourceSystemKey = ds.SourceSystemKey
            LEFT JOIN web.dim_application da ON da.ApplicationKey = ds.ApplicationKey
            LEFT JOIN acct ON acct.SafeKey = ds.SafeKey
            LEFT JOIN mem ON mem.SafeKey = ds.SafeKey
            LEFT JOIN web.dim_risk_score_band band ON acct.HighestRiskScore BETWEEN band.MinScore AND band.MaxScore
            LEFT JOIN dbo.safe_access_result r ON r.SafeKey = ds.SafeKey
            LEFT JOIN web.safe_access_policy p ON p.SafeAccessPolicyKey = r.SafeAccessPolicyKey
        )
        """;

    private const string FilterWhereSql = """
        WHERE (@Search IS NULL OR s.SafeName LIKE '%' + @Search + '%' ESCAPE '\')
          AND (@Source IS NULL OR s.Source = @Source)
          AND (@PolicyResult IS NULL OR s.PolicyResult = @PolicyResult)
          AND (@Unassigned = 0 OR s.ApplicationKey IS NULL)
          AND (@ApplicationKey IS NULL OR s.ApplicationKey = @ApplicationKey)
        """;

    public sealed record Filter(string? Search, string? Source, string? PolicyResult, bool Unassigned, int? ApplicationKey);

    public async Task<IReadOnlyList<SafeListRow>> GetAsync(Filter filter, IReadOnlyList<(string Field, bool Descending)>? sortBy,
        int? page, int? pageSize, int? exportLimit = null)
    {
        using var connection = connectionFactory.Create();
        var (normalizedPage, normalizedPageSize) = PagingParams.Normalize(page, pageSize);
        if (exportLimit is { } limit) (normalizedPage, normalizedPageSize) = (1, limit);
        var sql = $"""
            {BaseSql}
            SELECT s.* FROM s
            {FilterWhereSql}
            ORDER BY {BuildOrderByClause(sortBy)}
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY
            """;
        var parameters = Parameters(filter);
        parameters.Add("Offset", PagingParams.Offset(normalizedPage, normalizedPageSize));
        parameters.Add("PageSize", normalizedPageSize);
        return (await connection.QueryAsync<SafeListRow>(sql, parameters, commandTimeout: 120)).AsList();
    }

    public async Task<int> CountAsync(Filter filter)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<int>($"{BaseSql} SELECT COUNT(*) FROM s {FilterWhereSql}", Parameters(filter), commandTimeout: 120);
    }

    public async Task<int> TotalCountAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<int>("SELECT COUNT(*) FROM dbo.dim_safe");
    }

    /// <summary>The sources Safes come from, for the Source filter.</summary>
    public async Task<IReadOnlyList<string>> GetSourcesAsync()
    {
        using var connection = connectionFactory.Create();
        return (await connection.QueryAsync<string>("""
            SELECT DISTINCT ss.SourceSystemCode FROM dbo.dim_safe ds
            JOIN dbo.dim_source_system ss ON ss.SourceSystemKey = ds.SourceSystemKey
            ORDER BY ss.SourceSystemCode
            """)).AsList();
    }

    private static DynamicParameters Parameters(Filter filter)
    {
        var search = string.IsNullOrWhiteSpace(filter.Search) ? null
            : filter.Search.Trim().Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_").Replace("[", @"\[");
        var parameters = new DynamicParameters();
        parameters.Add("Search", search);
        parameters.Add("Source", string.IsNullOrWhiteSpace(filter.Source) ? null : filter.Source);
        parameters.Add("PolicyResult", string.IsNullOrWhiteSpace(filter.PolicyResult) ? null : filter.PolicyResult);
        parameters.Add("Unassigned", filter.Unassigned);
        parameters.Add("ApplicationKey", filter.ApplicationKey);
        return parameters;
    }

    private static string BuildOrderByClause(IReadOnlyList<(string Field, bool Descending)>? sortBy)
    {
        var clauses = (sortBy ?? [])
            .Where(s => SortableColumns.ContainsKey(s.Field))
            .Select(s => $"{SortableColumns[s.Field]} {(s.Descending ? "DESC" : "ASC")}")
            .ToList();
        // The Safe key last, so paging is stable when the sort has ties.
        clauses.Add(clauses.Count == 0 ? "s.SafeName ASC, s.SafeKey ASC" : "s.SafeKey ASC");
        return string.Join(", ", clauses);
    }
}
