using BlueTrack.Api.Data;
using Dapper;

namespace BlueTrack.Api.ApiAccess;

/// <summary>
/// D-428: LimitPermissions false = the key has its role's permissions (a key made before per-key permissions, until
/// it is edited); true = only its chosen ones that its role also has. PermissionCount: how many it has now.
/// Permissions: filled only for one key (GET /api/admin/api-keys/{key}).
/// </summary>
public sealed record ApiKeySummary(
    int ApiKeyKey, string DisplayName, string KeyPrefix, int AppRoleKey, string RoleName,
    DateTime ExpiresAt, bool IsEnabled, DateTime CreatedAt, string? CreatedByName, DateTime? LastUsedAt, string? LastUsedFrom,
    string? OwnerEmail, int? RateLimitPerMinute, bool LimitPermissions, int PermissionCount)
{
    public IReadOnlyList<string>? Permissions { get; init; }
}

/// <summary>What a token request needs: the stored hash and whether the key may be used now.</summary>
public sealed record ApiKeyCredential(int ApiKeyKey, string DisplayName, byte[] KeyHash, DateTime ExpiresAt, bool IsEnabled);

public sealed record ApiKeyState(bool IsEnabled, DateTime ExpiresAt, string DisplayName, int? RateLimitPerMinute);

public sealed record ApiKeyRights(string RoleName, IReadOnlyList<string> PermissionNames);

/// <summary>D-243: web.api_key. The key itself is never stored, only its hash.</summary>
public sealed class ApiKeyRepository(IDbConnectionFactory connectionFactory)
{
    // D-428: PermissionCount is what GetRightsAsync gives: the role's permissions, or for a limited key its chosen ones
    // the role also has, never the never-granted ones (their names are fixed in code, so they are written into the SQL).
    private static readonly string NeverGrantedSqlList = string.Join(", ", ApiAccessRules.NeverGranted.Order(StringComparer.Ordinal).Select(n => $"N'{n}'"));

    private static readonly string SummarySelect = $"""
        SELECT k.ApiKeyKey, k.DisplayName, k.KeyPrefix, k.AppRoleKey, r.RoleName, k.ExpiresAt, k.IsEnabled, k.CreatedAt,
               u.DisplayName AS CreatedByName, k.LastUsedAt, k.LastUsedFrom, k.OwnerEmail, k.RateLimitPerMinute, k.LimitPermissions,
               (SELECT COUNT(*) FROM web.role_permission rp JOIN web.app_permission ap ON ap.PermissionKey = rp.PermissionKey
                WHERE rp.RoleKey = k.AppRoleKey AND ap.PermissionName NOT IN ({NeverGrantedSqlList})
                  AND (k.LimitPermissions = 0 OR EXISTS (SELECT 1 FROM web.api_key_permission kp WHERE kp.ApiKeyKey = k.ApiKeyKey AND kp.PermissionKey = rp.PermissionKey))) AS PermissionCount
        FROM web.api_key k
        JOIN web.app_role r ON r.AppRoleKey = k.AppRoleKey
        LEFT JOIN web.app_user u ON u.UserKey = k.CreatedBy
        """;

    public async Task<IReadOnlyList<ApiKeySummary>> ListAsync()
    {
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<ApiKeySummary>(SummarySelect + " ORDER BY k.DisplayName");
        return rows.AsList();
    }

    /// <summary>Enabled keys that expire after <paramref name="nowUtc"/> and within <paramref name="withinDays"/> days of it (for the expiry emails).</summary>
    public async Task<IReadOnlyList<ApiKeySummary>> ListExpiringAsync(DateTime nowUtc, int withinDays)
    {
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<ApiKeySummary>(
            SummarySelect + " WHERE k.IsEnabled = 1 AND k.ExpiresAt > @nowUtc AND k.ExpiresAt <= DATEADD(DAY, @withinDays, @nowUtc) ORDER BY k.ExpiresAt",
            new { nowUtc, withinDays });
        return rows.AsList();
    }

    /// <summary>Enabled keys that expired within the last <paramref name="sinceDays"/> days before <paramref name="nowUtc"/> (for the expiry emails).</summary>
    public async Task<IReadOnlyList<ApiKeySummary>> ListRecentlyExpiredAsync(DateTime nowUtc, int sinceDays)
    {
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<ApiKeySummary>(
            SummarySelect + " WHERE k.IsEnabled = 1 AND k.ExpiresAt <= @nowUtc AND k.ExpiresAt > DATEADD(DAY, -@sinceDays, @nowUtc) ORDER BY k.ExpiresAt",
            new { nowUtc, sinceDays });
        return rows.AsList();
    }

    /// <summary>Keys (enabled or not) that expired before <paramref name="cutoffUtc"/>.</summary>
    public async Task<IReadOnlyList<ApiKeySummary>> ListExpiredBeforeAsync(DateTime cutoffUtc)
    {
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<ApiKeySummary>(SummarySelect + " WHERE k.ExpiresAt < @cutoffUtc ORDER BY k.ExpiresAt", new { cutoffUtc });
        return rows.AsList();
    }

    public async Task<int> GetExpiredRetentionDaysAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<int>("SELECT ApiKeyExpiredRetentionDays FROM web.app_config");
    }

    public async Task<int> GetReminderLeadDaysAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<int>("SELECT ApiKeyReminderLeadDays FROM web.app_config");
    }

    public async Task<ApiKeySummary?> GetAsync(int apiKeyKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<ApiKeySummary>(SummarySelect + " WHERE k.ApiKeyKey = @apiKeyKey", new { apiKeyKey });
    }

    public async Task<ApiKeyCredential?> FindByPrefixAsync(string keyPrefix)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<ApiKeyCredential>(
            "SELECT ApiKeyKey, DisplayName, KeyHash, ExpiresAt, IsEnabled FROM web.api_key WHERE KeyPrefix = @keyPrefix", new { keyPrefix });
    }

    public async Task<ApiKeyState?> GetStateAsync(int apiKeyKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<ApiKeyState>(
            "SELECT IsEnabled, ExpiresAt, DisplayName, RateLimitPerMinute FROM web.api_key WHERE ApiKeyKey = @apiKeyKey", new { apiKeyKey });
    }

    /// <summary>
    /// The new key's number. A duplicate name is a unique-constraint error (the caller checks first). D-428: with
    /// <paramref name="permissions"/> the key has only those (LimitPermissions); null gives it its role's, as before.
    /// </summary>
    public async Task<int> CreateAsync(string displayName, string keyPrefix, byte[] keyHash, int appRoleKey, DateTime expiresAt, int createdBy,
        string? ownerEmail = null, int? rateLimitPerMinute = null, IReadOnlyCollection<string>? permissions = null)
    {
        using var connection = connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();
        var apiKeyKey = await connection.QuerySingleAsync<int>("""
            INSERT INTO web.api_key (DisplayName, KeyPrefix, KeyHash, AppRoleKey, ExpiresAt, CreatedBy, OwnerEmail, RateLimitPerMinute, LimitPermissions)
            OUTPUT inserted.ApiKeyKey
            VALUES (@displayName, @keyPrefix, @keyHash, @appRoleKey, @expiresAt, @createdBy, @ownerEmail, @rateLimitPerMinute, @limit)
            """, new { displayName, keyPrefix, keyHash, appRoleKey, expiresAt, createdBy, ownerEmail, rateLimitPerMinute, limit = permissions is not null }, transaction);
        if (permissions is not null) await ReplacePermissionsAsync(connection, transaction, apiKeyKey, permissions);
        transaction.Commit();
        return apiKeyKey;
    }

    /// <summary>
    /// Changes a key's name, role, owner email and rate limit, and its expiry when <paramref name="expiresAt"/> is given.
    /// D-428: with <paramref name="permissions"/>, the key has only those from now on; null leaves them as they are.
    /// </summary>
    public async Task UpdateAsync(int apiKeyKey, string displayName, int appRoleKey, DateTime? expiresAt, string? ownerEmail, int? rateLimitPerMinute,
        IReadOnlyCollection<string>? permissions = null)
    {
        using var connection = connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();
        await connection.ExecuteAsync("""
            UPDATE web.api_key
            SET DisplayName = @displayName, AppRoleKey = @appRoleKey, ExpiresAt = COALESCE(@expiresAt, ExpiresAt),
                OwnerEmail = @ownerEmail, RateLimitPerMinute = @rateLimitPerMinute,
                LimitPermissions = CASE WHEN @limit = 1 THEN 1 ELSE LimitPermissions END
            WHERE ApiKeyKey = @apiKeyKey
            """, new { apiKeyKey, displayName, appRoleKey, expiresAt, ownerEmail, rateLimitPerMinute, limit = permissions is not null }, transaction);
        if (permissions is not null) await ReplacePermissionsAsync(connection, transaction, apiKeyKey, permissions);
        transaction.Commit();
    }

    private static async Task ReplacePermissionsAsync(System.Data.IDbConnection connection, System.Data.IDbTransaction transaction, int apiKeyKey, IReadOnlyCollection<string> permissions)
    {
        await connection.ExecuteAsync("DELETE FROM web.api_key_permission WHERE ApiKeyKey = @apiKeyKey", new { apiKeyKey }, transaction);
        if (permissions.Count == 0) return;
        await connection.ExecuteAsync("""
            INSERT INTO web.api_key_permission (ApiKeyKey, PermissionKey)
            SELECT @apiKeyKey, PermissionKey FROM web.app_permission WHERE PermissionName IN @permissions
            """, new { apiKeyKey, permissions }, transaction);
    }

    /// <summary>D-428: the permissions chosen for a key (web.api_key_permission), whether or not its role still has them.</summary>
    public async Task<IReadOnlyList<string>> GetChosenPermissionsAsync(int apiKeyKey)
    {
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<string>("""
            SELECT p.PermissionName FROM web.api_key_permission kp JOIN web.app_permission p ON p.PermissionKey = kp.PermissionKey
            WHERE kp.ApiKeyKey = @apiKeyKey ORDER BY p.PermissionName
            """, new { apiKeyKey });
        return rows.AsList();
    }

    public async Task<bool> NameExistsAsync(string displayName)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<bool>(
            "SELECT CASE WHEN EXISTS (SELECT 1 FROM web.api_key WHERE DisplayName = @displayName) THEN 1 ELSE 0 END", new { displayName });
    }

    public async Task<bool> SetEnabledAsync(int apiKeyKey, bool isEnabled)
    {
        using var connection = connectionFactory.Create();
        return await connection.ExecuteAsync("UPDATE web.api_key SET IsEnabled = @isEnabled WHERE ApiKeyKey = @apiKeyKey", new { apiKeyKey, isEnabled }) > 0;
    }

    public async Task<bool> DeleteAsync(int apiKeyKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.ExecuteAsync("DELETE FROM web.api_key WHERE ApiKeyKey = @apiKeyKey", new { apiKeyKey }) > 0;
    }

    public async Task TouchLastUsedAsync(int apiKeyKey, string? from)
    {
        using var connection = connectionFactory.Create();
        await connection.ExecuteAsync("UPDATE web.api_key SET LastUsedAt = SYSUTCDATETIME(), LastUsedFrom = @from WHERE ApiKeyKey = @apiKeyKey",
            new { apiKeyKey, from = from is { Length: > 64 } ? from[..64] : from });
    }

    public async Task<int> GetDefaultLifetimeDaysAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<int>("SELECT ApiKeyDefaultLifetimeDays FROM web.app_config");
    }

    public async Task<string?> GetRoleNameAsync(int appRoleKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<string>("SELECT RoleName FROM web.app_role WHERE AppRoleKey = @appRoleKey", new { appRoleKey });
    }

    /// <summary>
    /// The key's role and that role's permissions minus <see cref="ApiAccessRules.NeverGranted"/>; D-428: for a key with
    /// LimitPermissions, only those also chosen for it. Null if the key is gone.
    /// </summary>
    public async Task<ApiKeyRights?> GetRightsAsync(int apiKeyKey)
    {
        using var connection = connectionFactory.Create();
        var roleName = await connection.QuerySingleOrDefaultAsync<string>("""
            SELECT r.RoleName FROM web.api_key k JOIN web.app_role r ON r.AppRoleKey = k.AppRoleKey WHERE k.ApiKeyKey = @apiKeyKey
            """, new { apiKeyKey });
        if (roleName is null) return null;

        var permissions = await connection.QueryAsync<string>("""
            SELECT DISTINCT p.PermissionName
            FROM web.api_key k
            JOIN web.role_permission rp ON rp.RoleKey = k.AppRoleKey
            JOIN web.app_permission p ON p.PermissionKey = rp.PermissionKey
            WHERE k.ApiKeyKey = @apiKeyKey
              AND (k.LimitPermissions = 0
                   OR EXISTS (SELECT 1 FROM web.api_key_permission kp WHERE kp.ApiKeyKey = k.ApiKeyKey AND kp.PermissionKey = rp.PermissionKey))
            """, new { apiKeyKey });
        return new ApiKeyRights(roleName, permissions.Where(p => !ApiAccessRules.NeverGranted.Contains(p)).OrderBy(p => p, StringComparer.Ordinal).ToList());
    }

    /// <summary>The 'BlueTrack API access (system)' user that a refused token request for an unknown key is attributed to.</summary>
    public async Task<int?> GetSystemUserKeyAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<int?>("""
            SELECT u.UserKey
            FROM web.app_user u
            JOIN web.identity_provider_config p ON p.ProviderKey = u.ProviderKey AND p.ProviderType = 'ApiAccess'
            WHERE u.ExternalIdentifier = 'apikey-system'
            """);
    }
}
