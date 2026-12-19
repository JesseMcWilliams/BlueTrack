using Dapper;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Data;

/// <summary>
/// Backs the Group → Role Mapping admin page. Only the WindowsIntegrated
/// provider is functional (AuthenticationExtensions.cs) -- create/resolve
/// hardcode it, matching UserRightsResolver/CurrentUserResolver's own
/// hardcoding, rather than exposing a provider picker for providers that
/// don't actually authenticate anyone yet.
/// </summary>
public sealed class GroupRoleMappingRepository(IDbConnectionFactory connectionFactory)
{
    private const string SummarySelect = """
        SELECT igrm.MappingKey, igrm.ProviderKey, ipc.ProviderType, ipc.DisplayName AS ProviderDisplayName, igrm.IdentityGroupName, r.RoleName
        FROM web.identity_group_role_map igrm
        JOIN web.identity_provider_config ipc ON ipc.ProviderKey = igrm.ProviderKey
        JOIN web.app_role r                    ON r.AppRoleKey = igrm.AppRoleKey
        """;

    public async Task<IReadOnlyList<GroupRoleMappingSummary>> GetAllAsync()
    {
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<GroupRoleMappingSummary>(SummarySelect + " ORDER BY ipc.DisplayOrder, ipc.ProviderType, r.RoleName");
        return rows.AsList();
    }

    public async Task<GroupRoleMappingSummary?> GetAsync(int mappingKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<GroupRoleMappingSummary>(SummarySelect + " WHERE igrm.MappingKey = @mappingKey", new { mappingKey });
    }

    /// <summary>D-422: whether the group already has this role through another mapping (UQ_identity_group_role_map).</summary>
    public async Task<bool> OtherMappingHasRoleAsync(int mappingKey, int providerKey, string identityGroupName, int roleKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<bool>("""
            SELECT CASE WHEN EXISTS (SELECT 1 FROM web.identity_group_role_map
                                     WHERE ProviderKey = @providerKey AND IdentityGroupName = @identityGroupName AND AppRoleKey = @roleKey
                                       AND MappingKey <> @mappingKey) THEN 1 ELSE 0 END
            """, new { mappingKey, providerKey, identityGroupName, roleKey });
    }

    /// <summary>D-422: changes the role a mapping gives; false when the mapping is gone.</summary>
    public async Task<bool> UpdateRoleAsync(int mappingKey, int roleKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.ExecuteAsync("UPDATE web.identity_group_role_map SET AppRoleKey = @roleKey WHERE MappingKey = @mappingKey",
            new { mappingKey, roleKey }) > 0;
    }

    public async Task<int> CreateAsync(int providerKey, string sid, int roleKey)
    {
        using var connection = connectionFactory.Create();
        const string sql = """
            INSERT INTO web.identity_group_role_map (ProviderKey, IdentityGroupName, AppRoleKey)
            OUTPUT inserted.MappingKey
            VALUES (@ProviderKey, @Sid, @RoleKey)
            """;
        return await connection.QuerySingleAsync<int>(sql, new { ProviderKey = providerKey, Sid = sid, RoleKey = roleKey });
    }

    public async Task DeleteAsync(int mappingKey)
    {
        using var connection = connectionFactory.Create();
        const string sql = "DELETE FROM web.identity_group_role_map WHERE MappingKey = @MappingKey";
        await connection.ExecuteAsync(sql, new { MappingKey = mappingKey });
    }

    public async Task<int?> GetRoleKeyByNameAsync(string roleName)
    {
        using var connection = connectionFactory.Create();
        const string sql = "SELECT AppRoleKey FROM web.app_role WHERE RoleName = @RoleName";
        return await connection.QuerySingleOrDefaultAsync<int?>(sql, new { RoleName = roleName });
    }
}
