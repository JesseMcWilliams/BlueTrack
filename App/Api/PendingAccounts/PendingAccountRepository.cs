using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using BlueTrack.Api.CyberArkDirect;
using BlueTrack.Api.Data;

namespace BlueTrack.Api.PendingAccounts;

/// <summary>
/// D-391 (87_BlueTrack_PendingAccounts.sql): CyberArk's Pending Accounts list as Self-Hosted Direct last read it
/// (web.pending_account), and tracking its accounts in BlueTrack as the source PENDING, as DNA's are (D-342).
/// </summary>
public sealed class PendingAccountRepository(IDbConnectionFactory connectionFactory)
{
    public const string SourceSystemCode = "PENDING";

    /// <summary>
    /// A pending account's identity, the SourceAccountId of the account tracked from it: user name @ address, in lower
    /// case, as an account inventory feed keys its accounts (AccountInventoryImportService). Used against web.pending_account aliased p.
    /// </summary>
    internal const string IdentitySql = "LEFT(LOWER(LTRIM(RTRIM(p.UserName)) + N'@' + LTRIM(RTRIM(p.Address))), 400)";

    /// <summary>
    /// Replaces the list with <paramref name="rows"/> in one transaction and matches each to the BlueTrack account it
    /// is: its own (source PENDING, the same identity, tracked before; it keeps who tracked it), else an account from
    /// another source, not deleted, with the same user name and address (case ignored), else one whose source ID is the
    /// account's SID (an AD discovered account accepted into BlueTrack is kept by its SID, D-347). Returns how many matched.
    /// </summary>
    public async Task<int> ReplaceAsync(IReadOnlyList<PvwaPendingAccount> rows, DateTime readAt)
    {
        using var connection = (SqlConnection)connectionFactory.Create();
        await connection.OpenAsync();
        using var transaction = connection.BeginTransaction();

        // Who tracked each account, by identity, so a new read keeps it.
        await connection.ExecuteAsync($"""
            SELECT {IdentitySql} AS PendingIdentity, MAX(p.TrackedBy) AS TrackedBy
            INTO #trackedBy
            FROM web.pending_account p
            WHERE p.TrackedBy IS NOT NULL
            GROUP BY {IdentitySql};
            DELETE FROM web.pending_account;
            """, transaction: transaction);

        using (var bulk = new SqlBulkCopy(connection, SqlBulkCopyOptions.Default, transaction) { DestinationTableName = "web.pending_account", BulkCopyTimeout = 600 })
        {
            var columns = Columns(readAt);
            foreach (var column in columns) bulk.ColumnMappings.Add(column.Name, column.Name);
            await using var reader = new ListDataReader<PvwaPendingAccount>(rows, columns);
            await bulk.WriteToServerAsync(reader);
        }

        var matched = await connection.ExecuteScalarAsync<int>($"""
            DECLARE @pending INT = (SELECT SourceSystemKey FROM dbo.dim_source_system WHERE SourceSystemCode = '{SourceSystemCode}');
            UPDATE p SET TrackedAccountKey = COALESCE(own.AccountKey, byName.AccountKey, bySid.AccountKey),
                         TrackedBy = CASE WHEN own.AccountKey IS NOT NULL THEN tb.TrackedBy END
            FROM web.pending_account p
            LEFT JOIN #trackedBy tb ON tb.PendingIdentity = {IdentitySql}
            OUTER APPLY (
                SELECT TOP (1) fa.AccountKey FROM dbo.fact_account fa
                WHERE fa.SourceSystemKey = @pending AND fa.SourceAccountId = {IdentitySql} AND fa.IsDeleted = 0
            ) own
            OUTER APPLY (
                SELECT TOP (1) fa.AccountKey FROM dbo.fact_account fa
                WHERE fa.SourceSystemKey <> @pending AND fa.IsDeleted = 0
                  AND fa.UserName COLLATE Latin1_General_CI_AS = LTRIM(RTRIM(p.UserName)) COLLATE Latin1_General_CI_AS
                  AND fa.Address COLLATE Latin1_General_CI_AS = LTRIM(RTRIM(p.Address)) COLLATE Latin1_General_CI_AS
                ORDER BY fa.AccountKey
            ) byName
            OUTER APPLY (
                SELECT TOP (1) fa.AccountKey FROM dbo.fact_account fa
                WHERE p.Sid IS NOT NULL AND fa.SourceSystemKey <> @pending AND fa.IsDeleted = 0
                  AND fa.SourceAccountId COLLATE Latin1_General_CI_AS = p.Sid COLLATE Latin1_General_CI_AS
                ORDER BY fa.AccountKey
            ) bySid
            WHERE COALESCE(own.AccountKey, byName.AccountKey, bySid.AccountKey) IS NOT NULL;
            SELECT @@ROWCOUNT;
            """, transaction: transaction, commandTimeout: 600);
        transaction.Commit();
        return matched;
    }

    private static string? Clip(string? value, int length) => value is null || value.Length <= length ? value : value[..length];

    private static ListDataColumn<PvwaPendingAccount>[] Columns(DateTime readAt) =>
    [
        new("PendingId", typeof(string), r => Clip(r.Id, 100)), new("FileName", typeof(string), r => Clip(r.FileName, 500)),
        new("UserName", typeof(string), r => Clip(r.UserName, 300)), new("Address", typeof(string), r => Clip(r.Address, 300)),
        new("Domain", typeof(string), r => Clip(r.Domain, 300)), new("PlatformType", typeof(string), r => Clip(r.PlatformType, 100)),
        new("AccountType", typeof(string), r => Clip(r.AccountType, 100)), new("IsPrivileged", typeof(bool), r => r.IsPrivileged),
        new("PrivilegedCriteria", typeof(string), r => Clip(r.PrivilegedCriteria, 1000)), new("IsEnabled", typeof(bool), r => r.IsEnabled),
        new("OsGroups", typeof(string), r => Clip(r.OsGroups, 2000)), new("OsVersion", typeof(string), r => Clip(r.OsVersion, 300)),
        new("OsFamily", typeof(string), r => Clip(r.OsFamily, 50)), new("UserDisplayName", typeof(string), r => Clip(r.UserDisplayName, 300)),
        new("Description", typeof(string), r => Clip(r.Description, 1000)), new("OrganizationalUnit", typeof(string), r => Clip(r.OrganizationalUnit, 1000)),
        new("Sid", typeof(string), r => Clip(r.Sid, 200)), new("DiscoveredAt", typeof(DateTime), r => r.DiscoveredAt),
        new("LastLogonAt", typeof(DateTime), r => r.LastLogonAt), new("PasswordLastSetAt", typeof(DateTime), r => r.PasswordLastSetAt),
        new("PasswordExpiresAt", typeof(DateTime), r => r.PasswordExpiresAt), new("PasswordNeverExpires", typeof(bool), r => r.PasswordNeverExpires),
        new("DependencyCount", typeof(int), r => r.DependencyCount), new("ReadAt", typeof(DateTime), _ => readAt)
    ];

    /// <summary>Empties the list (a pull while the option is off). Accounts tracked in BlueTrack stay. Returns the rows deleted.</summary>
    public async Task<int> ClearAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.ExecuteAsync("DELETE FROM web.pending_account;");
    }

    /// <summary>
    /// Tracks the chosen pending accounts in BlueTrack: each one not matched yet becomes an account (source PENDING) at
    /// the first stage, Not Started, unless one with the same identity exists, and the rows link to it. Returns how many
    /// rows were newly linked.
    /// </summary>
    public async Task<int> TrackAsync(IReadOnlyCollection<int> pendingAccountKeys, string trackedBy)
    {
        if (pendingAccountKeys.Count == 0) return 0;
        using var connection = (SqlConnection)connectionFactory.Create();
        await connection.OpenAsync();
        using var transaction = connection.BeginTransaction();
        await connection.ExecuteAsync("CREATE TABLE #keys (PendingAccountKey INT PRIMARY KEY);", transaction: transaction);
        var keys = new DataTable();
        keys.Columns.Add("PendingAccountKey", typeof(int));
        foreach (var k in pendingAccountKeys.Distinct()) keys.Rows.Add(k);
        using (var bulk = new SqlBulkCopy(connection, SqlBulkCopyOptions.Default, transaction) { DestinationTableName = "#keys" })
        {
            await bulk.WriteToServerAsync(keys);
        }
        var linked = await connection.ExecuteScalarAsync<int>($"""
            DECLARE @pending INT = (SELECT SourceSystemKey FROM dbo.dim_source_system WHERE SourceSystemCode = '{SourceSystemCode}');
            DECLARE @stage INT = dbo.fn_StartStageKey();
            DECLARE @status INT = (SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = N'Not Started');
            IF @pending IS NULL THROW 50000, 'The PENDING source system is missing (Database/87).', 1;

            SELECT p.PendingAccountKey, {IdentitySql} AS SourceId, LTRIM(RTRIM(p.UserName)) AS UserName, LTRIM(RTRIM(p.Address)) AS Address,
                   LEFT(p.Domain, 200) AS Domain, LEFT(LTRIM(RTRIM(p.UserName)) + N'@' + LTRIM(RTRIM(p.Address)), 500) AS AccountName
            INTO #c
            FROM web.pending_account p
            JOIN #keys k ON k.PendingAccountKey = p.PendingAccountKey
            WHERE p.TrackedAccountKey IS NULL;

            -- One tracked before keeps its account; if that was deleted in BlueTrack since, the row isn't linked (undelete it on its page).
            INSERT INTO dbo.fact_account (SourceSystemKey, SourceAccountId, AccountName, UserName, Address, PlatformLogonDomain, IsDeleted, IsDeletedInSource, CreatedDate)
            SELECT @pending, c.SourceId, MAX(c.AccountName), MAX(c.UserName), MAX(c.Address), MAX(c.Domain), 0, 0, CAST(SYSUTCDATETIME() AS DATE)
            FROM #c c
            WHERE NOT EXISTS (SELECT 1 FROM dbo.fact_account fa WHERE fa.SourceSystemKey = @pending AND fa.SourceAccountId = c.SourceId)
            GROUP BY c.SourceId;

            INSERT INTO dbo.fact_account_progress (AccountKey, CurrentStageKey, CurrentStatusKey)
            SELECT fa.AccountKey, @stage, @status
            FROM dbo.fact_account fa
            WHERE fa.SourceSystemKey = @pending AND fa.SourceAccountId IN (SELECT SourceId FROM #c)
              AND NOT EXISTS (SELECT 1 FROM dbo.fact_account_progress pr WHERE pr.AccountKey = fa.AccountKey);

            UPDATE p SET TrackedAccountKey = fa.AccountKey, TrackedBy = @trackedBy
            FROM web.pending_account p
            JOIN #c c ON c.PendingAccountKey = p.PendingAccountKey
            JOIN dbo.fact_account fa ON fa.SourceSystemKey = @pending AND fa.SourceAccountId = c.SourceId AND fa.IsDeleted = 0;
            SELECT @@ROWCOUNT;
            """, new { trackedBy = trackedBy.Length > 250 ? trackedBy[..250] : trackedBy }, transaction, commandTimeout: 600);
        transaction.Commit();
        return linked;
    }

    /// <summary>
    /// dbo.usp_Link_FeedAccounts for the PENDING source: a tracked pending account that CyberArk now has (same user name
    /// and address, after the Load) is linked to it and moves from the first stage to Onboarded. Returns (linked, moved).
    /// </summary>
    public async Task<(int Linked, int Moved)> LinkOnboardedAsync(int userKey)
    {
        using var connection = connectionFactory.Create();
        var sourceSystemKey = await connection.ExecuteScalarAsync<int?>(
            "SELECT SourceSystemKey FROM dbo.dim_source_system WHERE SourceSystemCode = @SourceSystemCode", new { SourceSystemCode });
        if (sourceSystemKey is null) return (0, 0);
        return await connection.QuerySingleAsync<(int, int)>("dbo.usp_Link_FeedAccounts",
            new { PerformedByUserKey = userKey, SourceSystemKey = sourceSystemKey }, commandType: CommandType.StoredProcedure, commandTimeout: 600);
    }

    /// <summary>When the list was last read, how many it holds and how many are tracked, and its platform types for the page's filter.</summary>
    public async Task<PendingAccountSummary> GetSummaryAsync()
    {
        using var connection = connectionFactory.Create();
        using var multi = await connection.QueryMultipleAsync("""
            SELECT MAX(ReadAt) AS ReadAt, COUNT(*) AS AccountCount, COUNT(TrackedAccountKey) AS TrackedCount FROM web.pending_account;
            SELECT PlatformType FROM web.pending_account WHERE PlatformType IS NOT NULL GROUP BY PlatformType ORDER BY PlatformType;
            SELECT TOP (1) ReadPendingAccounts FROM web.cyberark_source_config WHERE CyberArkSourceConfigKey = 1;
            """);
        var head = await multi.ReadSingleAsync<(DateTime? ReadAt, int AccountCount, int TrackedCount)>();
        var types = (await multi.ReadAsync<string>()).AsList();
        var on = await multi.ReadSingleOrDefaultAsync<bool?>() ?? false;
        return new PendingAccountSummary
        {
            ReadAt = head.ReadAt, AccountCount = head.AccountCount, TrackedCount = head.TrackedCount, PlatformTypes = types, IsOn = on
        };
    }

    /// <summary>The page's sortable columns.</summary>
    public static readonly IReadOnlyDictionary<string, string> Sortable = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["PlatformType"] = "p.PlatformType", ["Address"] = "p.Address", ["UserName"] = "p.UserName",
        ["IsPrivileged"] = "p.IsPrivileged", ["IsEnabled"] = "p.IsEnabled", ["OsGroups"] = "p.OsGroups",
        ["LastLogonAt"] = "p.LastLogonAt", ["PasswordLastSetAt"] = "p.PasswordLastSetAt", ["DiscoveredAt"] = "p.DiscoveredAt",
        ["DependencyCount"] = "p.DependencyCount", ["Tracked"] = "CASE WHEN p.TrackedAccountKey IS NULL THEN 0 ELSE 1 END"
    };

    /// <summary>
    /// One page of the list (<paramref name="pageSize"/> null: every match), filtered by platform type, privileged,
    /// enabled and tracked, and searched in user name, address, display name, groups and OU; sorted by
    /// <paramref name="sort"/> (field:asc|desc from <see cref="Sortable"/>), then address and user name.
    /// </summary>
    public async Task<(IReadOnlyList<PendingAccount> Rows, int Matching, int Total)> GetPageAsync(PendingAccountFilter filter, int page, int? pageSize)
    {
        using var connection = connectionFactory.Create();
        var chosen = SortParser.Parse(filter.Sort)
            .Where(s => Sortable.ContainsKey(s.Field))
            .Select(s => (Sql: Sortable[s.Field], s.Descending))
            .DistinctBy(s => s.Sql)
            .ToList();
        var order = string.Join(", ", chosen.Select(s => s.Sql + (s.Descending ? " DESC" : " ASC"))
            .Concat(new[] { "p.Address", "p.UserName", "p.PendingAccountKey" }.Where(c => chosen.All(s => s.Sql != c))));
        const string where = """
            FROM web.pending_account p
            LEFT JOIN dbo.fact_account fa ON fa.AccountKey = p.TrackedAccountKey
            LEFT JOIN dbo.dim_source_system ss ON ss.SourceSystemKey = fa.SourceSystemKey
            WHERE (@platformType IS NULL OR p.PlatformType = @platformType)
              AND (@privileged IS NULL OR p.IsPrivileged = @privileged)
              AND (@enabled IS NULL OR p.IsEnabled = @enabled)
              AND (@tracked IS NULL OR (@tracked = 1 AND p.TrackedAccountKey IS NOT NULL) OR (@tracked = 0 AND p.TrackedAccountKey IS NULL))
              AND (@search IS NULL OR p.UserName LIKE @search OR p.Address LIKE @search OR p.UserDisplayName LIKE @search
                   OR p.OsGroups LIKE @search OR p.OrganizationalUnit LIKE @search)
            """;
        var paging = pageSize is null ? "" : "OFFSET @offset ROWS FETCH NEXT @pageSize ROWS ONLY";
        using var multi = await connection.QueryMultipleAsync($"""
            SELECT p.PendingAccountKey, p.PendingId, p.UserName, p.Address, p.Domain, p.PlatformType, p.AccountType, p.IsPrivileged,
                   p.PrivilegedCriteria, p.IsEnabled, p.OsGroups, p.OsVersion, p.OsFamily, p.UserDisplayName, p.Description,
                   p.OrganizationalUnit, p.Sid, p.DiscoveredAt, p.LastLogonAt, p.PasswordLastSetAt, p.PasswordExpiresAt,
                   p.PasswordNeverExpires, p.DependencyCount, p.ReadAt, p.TrackedAccountKey, fa.AccountName AS TrackedAccountName,
                   ss.SourceSystemName AS TrackedSource, p.TrackedBy
            {where}
            ORDER BY {order}
            {paging};
            SELECT COUNT(*) {where};
            SELECT COUNT(*) FROM web.pending_account;
            """,
            new
            {
                platformType = string.IsNullOrWhiteSpace(filter.PlatformType) ? null : filter.PlatformType.Trim(),
                privileged = filter.Privileged, enabled = filter.Enabled, tracked = filter.Tracked,
                search = string.IsNullOrWhiteSpace(filter.Search) ? null : "%" + filter.Search.Trim().Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%",
                offset = (page - 1) * (pageSize ?? 0),
                pageSize
            });
        var rows = (await multi.ReadAsync<PendingAccount>()).AsList();
        return (rows, await multi.ReadSingleAsync<int>(), await multi.ReadSingleAsync<int>());
    }
}

public sealed record PendingAccountFilter(string? PlatformType, bool? Privileged, bool? Enabled, bool? Tracked, string? Search, string? Sort);

public sealed class PendingAccountSummary
{
    public DateTime? ReadAt { get; init; }
    public int AccountCount { get; init; }
    public int TrackedCount { get; init; }
    public IReadOnlyList<string> PlatformTypes { get; init; } = [];
    /// <summary>Whether Self-Hosted Direct is set to read the list (Edit CyberArk sources).</summary>
    public bool IsOn { get; init; }
}

/// <summary>D-391: one account of the Pending Accounts list (web.pending_account).</summary>
public sealed class PendingAccount
{
    public int PendingAccountKey { get; init; }
    public required string PendingId { get; init; }
    public required string UserName { get; init; }
    public required string Address { get; init; }
    public string? Domain { get; init; }
    public string? PlatformType { get; init; }
    public string? AccountType { get; init; }
    public bool? IsPrivileged { get; init; }
    public string? PrivilegedCriteria { get; init; }
    public bool? IsEnabled { get; init; }
    public string? OsGroups { get; init; }
    public string? OsVersion { get; init; }
    public string? OsFamily { get; init; }
    public string? UserDisplayName { get; init; }
    public string? Description { get; init; }
    public string? OrganizationalUnit { get; init; }
    public string? Sid { get; init; }
    public DateTime? DiscoveredAt { get; init; }
    public DateTime? LastLogonAt { get; init; }
    public DateTime? PasswordLastSetAt { get; init; }
    public DateTime? PasswordExpiresAt { get; init; }
    public bool? PasswordNeverExpires { get; init; }
    public int? DependencyCount { get; init; }
    public DateTime ReadAt { get; init; }
    public long? TrackedAccountKey { get; init; }
    public string? TrackedAccountName { get; init; }
    /// <summary>The source of the BlueTrack account it is (CyberArk Pending Accounts when tracked from here).</summary>
    public string? TrackedSource { get; init; }
    /// <summary>Who tracked it; null when it matched a BlueTrack account by itself.</summary>
    public string? TrackedBy { get; init; }
}
