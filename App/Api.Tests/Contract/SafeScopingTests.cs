using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json.Nodes;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Tests.Integration;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// D-429: scoping by Safe membership through the real HTTP pipeline and row-level security. The Analyst role is
/// turned to "only its users' Safes", and TestUser.Analyst is made a Vault user with List accounts on
/// TestSafe01_Pending only. Everything is put back afterwards (the test database has every role seeing all data,
/// Database/Test/08).
/// </summary>
public class SafeScopingTests : IClassFixture<BlueTrackWebApplicationFactory>, IAsyncLifetime
{
    private const string PendingSafe = "TestSafe01_Pending";
    private const string OtherSafe = "TestSafe01";

    private readonly BlueTrackWebApplicationFactory _factory;
    private int _vaultUserKey;
    private int _vaultGroupKey;
    private readonly List<long> _entitlements = [];
    private readonly List<int> _roles = [];

    public SafeScopingTests(BlueTrackWebApplicationFactory factory)
    {
        _factory = factory;
    }

    public async Task InitializeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        _vaultUserKey = await connection.QuerySingleAsync<int>("""
            INSERT INTO dbo.dim_user (SourceSystemKey, SourceUserId, Username)
            OUTPUT inserted.UserKey
            SELECT SourceSystemKey, CONCAT('ct-scope-', NEWID()), 'TestUser.Analyst' FROM dbo.dim_safe WHERE SafeName = @safe
            """, new { safe = PendingSafe });
        _entitlements.Add(await AddEntitlementAsync(connection, PendingSafe, "User", userKey: _vaultUserKey, listAccounts: true));
        // A Safe where the user may only retrieve, not list: not in scope.
        _entitlements.Add(await AddEntitlementAsync(connection, OtherSafe, "User", userKey: _vaultUserKey, listAccounts: false));
        await SetSeesAllDataAsync("Analyst", false);
    }

    public async Task DisposeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("""
            DELETE FROM dbo.bridge_entitlement_permission WHERE EntitlementKey IN @ents;
            DELETE FROM dbo.fact_safe_entitlement WHERE EntitlementKey IN @ents;
            DELETE FROM dbo.ad_group_member WHERE GroupKey = @group;
            DELETE FROM dbo.bridge_group_membership WHERE GroupKey = @group;
            DELETE FROM dbo.dim_group WHERE GroupKey = @group;
            DELETE FROM dbo.dim_user WHERE UserKey = @user;
            UPDATE web.app_role SET SeesAllData = 1 WHERE RoleName IN ('Analyst', 'Viewer');
            """, new { ents = _entitlements, group = _vaultGroupKey, user = _vaultUserKey });
        foreach (var role in _roles)
        {
            await connection.ExecuteAsync("DELETE FROM web.role_permission WHERE RoleKey = @role; DELETE FROM web.app_role WHERE AppRoleKey = @role", new { role });
        }
        Scope().ForgetAll();
    }

    private SafeScopeResolver Scope() => _factory.Services.GetRequiredService<SafeScopeResolver>();

    private async Task SetSeesAllDataAsync(string roleName, bool seesAll)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("UPDATE web.app_role SET SeesAllData = @seesAll WHERE RoleName = @roleName", new { seesAll, roleName });
        Scope().ForgetAll();
    }

    private static async Task<long> AddEntitlementAsync(SqlConnection connection, string safeName, string memberType,
        int? userKey = null, int? groupKey = null, bool listAccounts = true)
    {
        var key = await connection.QuerySingleAsync<long>("""
            INSERT INTO dbo.fact_safe_entitlement (SafeKey, MemberType, UserKey, GroupKey, SnapshotDate)
            OUTPUT inserted.EntitlementKey
            SELECT SafeKey, @memberType, @userKey, @groupKey, CAST(SYSUTCDATETIME() AS DATE) FROM dbo.dim_safe WHERE SafeName = @safeName
            """, new { safeName, memberType, userKey, groupKey });
        await connection.ExecuteAsync("""
            INSERT INTO dbo.bridge_entitlement_permission (EntitlementKey, PermissionKey, IsGranted)
            SELECT @key, PermissionKey, 1 FROM dbo.dim_permission WHERE PermissionName = @permission
            """, new { key, permission = listAccounts ? "ListAccounts" : "RetrieveAccounts" });
        return key;
    }

    private HttpClient Client(string user)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, user);
        return client;
    }

    private static async Task<List<string>> SafesListedAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/account-progress?deleted=Show&linked=Show&pageSize=500");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rows = (await response.Content.ReadFromJsonAsync<JsonArray>())!;
        return rows.Select(r => r!["safeName"]!.GetValue<string>()).Distinct().Order().ToList();
    }

    private static async Task<long> AccountKeyInAsync(string safeName)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        return await connection.QueryFirstAsync<long>(
            "SELECT TOP 1 a.AccountKey FROM dbo.fact_account a JOIN dbo.dim_safe s ON s.SafeKey = a.SafeKey WHERE s.SafeName = @safeName ORDER BY a.AccountKey",
            new { safeName });
    }

    [Fact]
    public async Task ScopedUser_SeesOnlyTheirSafes_AndAnUnscopedUserStillSeesAll()
    {
        Assert.Equal([PendingSafe], await SafesListedAsync(Client("TestUser.Analyst")));

        // The pooled connection the scoped request used is reset: the next, unscoped request sees everything.
        var viewer = await SafesListedAsync(Client("TestUser.Viewer"));
        Assert.Contains(PendingSafe, viewer);
        Assert.Contains(OtherSafe, viewer);

        Assert.Equal([PendingSafe], await SafesListedAsync(Client("TestUser.Analyst")));
    }

    [Fact]
    public async Task ScopedUser_GetsNotFound_ForAnAccountOutsideTheirSafes()
    {
        var analyst = Client("TestUser.Analyst");

        Assert.Equal(HttpStatusCode.NotFound, (await analyst.GetAsync($"/api/account-progress/{await AccountKeyInAsync(OtherSafe)}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await analyst.GetAsync($"/api/account-progress/{await AccountKeyInAsync(PendingSafe)}")).StatusCode);

        // D-442: and for its History.
        Assert.Equal(HttpStatusCode.NotFound, (await analyst.GetAsync($"/api/history/account/{await AccountKeyInAsync(OtherSafe)}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await analyst.GetAsync($"/api/history/account/{await AccountKeyInAsync(PendingSafe)}")).StatusCode);
    }

    [Fact]
    public async Task Me_SaysWhetherTheUserSeesAllData()
    {
        var analyst = (await Client("TestUser.Analyst").GetFromJsonAsync<JsonObject>("/api/me"))!;
        Assert.False(analyst["seesAllData"]!.GetValue<bool>());
        Assert.Equal(1, analyst["scopedSafeCount"]!.GetValue<int>());

        var viewer = (await Client("TestUser.Viewer").GetFromJsonAsync<JsonObject>("/api/me"))!;
        Assert.True(viewer["seesAllData"]!.GetValue<bool>());
        Assert.Null(viewer["scopedSafeCount"]);
    }

    [Fact]
    public async Task ScopedUser_WithNoVaultIdentity_SeesNothing()
    {
        await SetSeesAllDataAsync("Viewer", false);

        Assert.Empty(await SafesListedAsync(Client("TestUser.Viewer")));
    }

    [Fact]
    public async Task TurningSeesAllDataOnInTheRolesPage_AppliesAtOnce()
    {
        Assert.Equal([PendingSafe], await SafesListedAsync(Client("TestUser.Analyst")));

        var admin = Client("TestUser.Admin");
        var roles = (await admin.GetFromJsonAsync<JsonArray>("/api/admin/roles"))!;
        var analyst = roles.Single(r => r!["roleName"]!.GetValue<string>() == "Analyst")!;
        Assert.False(analyst["seesAllData"]!.GetValue<bool>());

        var response = await admin.PutAsJsonAsync($"/api/admin/roles/{analyst["appRoleKey"]!.GetValue<int>()}", new
        {
            roleName = "Analyst",
            description = analyst["description"]?.GetValue<string>(),
            notificationEmail = analyst["notificationEmail"]?.GetValue<string>(),
            permissionNames = analyst["permissionNames"]!.AsArray().Select(p => p!.GetValue<string>()).ToList(),
            seesAllData = true
        });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        Assert.Contains(OtherSafe, await SafesListedAsync(Client("TestUser.Analyst")));
    }

    [Fact]
    public async Task Roles_ANewRoleIsScopedUnlessChosen_AndAnEditWithoutTheFieldKeepsIt()
    {
        var admin = Client("TestUser.Admin");
        var name = $"CT scope {Guid.NewGuid():N}"[..20];
        var created = await admin.PostAsJsonAsync("/api/admin/roles", new { roleName = name, permissionNames = new[] { "ViewDashboard" } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var roleKey = (await created.Content.ReadFromJsonAsync<JsonObject>())!["roleKey"]!.GetValue<int>();
        _roles.Add(roleKey);

        async Task<bool> SeesAllAsync() => (await admin.GetFromJsonAsync<JsonArray>("/api/admin/roles"))!
            .Single(r => r!["appRoleKey"]!.GetValue<int>() == roleKey)!["seesAllData"]!.GetValue<bool>();

        Assert.False(await SeesAllAsync());
        await admin.PutAsJsonAsync($"/api/admin/roles/{roleKey}", new { roleName = name, permissionNames = new[] { "ViewDashboard" }, seesAllData = true });
        Assert.True(await SeesAllAsync());
        await admin.PutAsJsonAsync($"/api/admin/roles/{roleKey}", new { roleName = name, permissionNames = new[] { "ViewDashboard" } });
        Assert.True(await SeesAllAsync());
    }

    [Fact]
    public async Task Refresh_MatchesAdGroupMembersBySid_AndSkipsAVaultGroupThatAdHasRead()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var appUserKey = await connection.QuerySingleAsync<int>("SELECT TOP 1 UserKey FROM web.app_user ORDER BY UserKey");
        _vaultGroupKey = await connection.QuerySingleAsync<int>("""
            INSERT INTO dbo.dim_group (SourceSystemKey, SourceGroupId, GroupName)
            OUTPUT inserted.GroupKey
            SELECT SourceSystemKey, CONCAT('ct-scope-', NEWID()), 'CT scope group' FROM dbo.dim_safe WHERE SafeName = @safe
            """, new { safe = OtherSafe });
        _entitlements.Add(await AddEntitlementAsync(connection, OtherSafe, "Group", groupKey: _vaultGroupKey));
        await connection.ExecuteAsync("""
            INSERT INTO dbo.ad_group_member (GroupKey, DomainName, SamAccountName, ObjectSid, IsEnabled)
            VALUES (@group, 'CORP', 'ct.scope', 'S-1-5-21-1-2-3-4242', 1)
            """, new { group = _vaultGroupKey });

        async Task<int> SafesForAsync(string? sid, string? accountName, string? names) =>
            await connection.QuerySingleAsync<int>("web.usp_Refresh_UserSafeScope",
                new { UserKey = appUserKey, Sid = sid, AccountName = accountName, Names = names }, commandType: System.Data.CommandType.StoredProcedure);

        try
        {
            Assert.Equal(1, await SafesForAsync("S-1-5-21-1-2-3-4242", null, null));
            Assert.Equal(1, await SafesForAsync(null, @"CORP\ct.scope", null));
            Assert.Equal(0, await SafesForAsync("S-1-5-21-1-2-3-9999", @"CORP\someone.else", "someone.else"));

            // A Vault group's own members count only until AD Discovery has read the group.
            await connection.ExecuteAsync("INSERT INTO dbo.bridge_group_membership (GroupKey, UserKey, SnapshotDate) VALUES (@group, @user, CAST(SYSUTCDATETIME() AS DATE))",
                new { group = _vaultGroupKey, user = _vaultUserKey });
            Assert.Equal(2, await SafesForAsync(null, null, "TestUser.Analyst"));
            await connection.ExecuteAsync("INSERT INTO dbo.ad_group_read (GroupKey, MatchedBy, Status, LastAttemptAt, LastFoundAt) VALUES (@group, N'Name', N'Found', SYSUTCDATETIME(), SYSUTCDATETIME())", new { group = _vaultGroupKey });
            Assert.Equal(1, await SafesForAsync(null, null, "TestUser.Analyst"));
        }
        finally
        {
            await connection.ExecuteAsync("""
                DELETE FROM dbo.ad_group_read WHERE GroupKey = @group;
                DELETE FROM web.user_safe_scope WHERE UserKey = @user;
                DELETE FROM web.user_scope_identity WHERE UserKey = @user;
                """, new { group = _vaultGroupKey, user = appUserKey });
        }
    }

    [Fact]
    public void IdentityOf_CollectsTheNamesAndSidToMatch()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, @"CORP\jdoe"),
            new Claim(ClaimTypes.Upn, "jdoe@corp.example"),
            new Claim(ClaimTypes.Email, "John.Doe@corp.example"),
            new Claim("onprem_sid", "S-1-5-21-9")
        ], "Test"));

        var identity = SafeScopeResolver.IdentityOf(principal);

        Assert.Equal("S-1-5-21-9", identity.Sid);
        Assert.Equal(@"CORP\jdoe", identity.AccountName);
        Assert.Equal([@"CORP\jdoe", "jdoe", "jdoe@corp.example", "John.Doe@corp.example"], identity.Names);
    }
}
