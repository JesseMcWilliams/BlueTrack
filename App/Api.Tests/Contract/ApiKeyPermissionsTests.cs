using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BlueTrack.Api.Tests.Integration;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// D-428: per-key API permissions through the real HTTP pipeline. A new key has only what is chosen for it (its
/// role's view permissions when nothing is chosen), never more than its role and never the never-granted ones; a
/// key made before (LimitPermissions = 0) keeps its role's permissions until it is edited with a choice; rotate
/// copies the choice. Each test makes its own role and keys and removes them.
/// </summary>
public class ApiKeyPermissionsTests : IClassFixture<BlueTrackWebApplicationFactory>, IAsyncLifetime
{
    private readonly BlueTrackWebApplicationFactory _factory;
    private readonly List<int> _keys = [];
    private int _roleKey;

    public ApiKeyPermissionsTests(BlueTrackWebApplicationFactory factory)
    {
        _factory = factory;
    }

    /// <summary>A role with two permissions a key can have, and one it never can.</summary>
    public async Task InitializeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        _roleKey = await connection.QuerySingleAsync<int>("INSERT INTO web.app_role (RoleName) OUTPUT inserted.AppRoleKey VALUES (@name)",
            new { name = $"CT perm role {Guid.NewGuid():N}"[..24] });
        await connection.ExecuteAsync("""
            INSERT INTO web.role_permission (RoleKey, PermissionKey)
            SELECT @roleKey, PermissionKey FROM web.app_permission WHERE PermissionName IN ('ViewDashboard', 'EditAccountProgress', 'ManageApiKeys')
            """, new { roleKey = _roleKey });
    }

    public async Task DisposeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("DELETE FROM web.api_key WHERE ApiKeyKey IN @keys OR AppRoleKey = @roleKey", new { keys = _keys, roleKey = _roleKey });
        await connection.ExecuteAsync("DELETE FROM web.role_permission WHERE RoleKey = @roleKey; DELETE FROM web.app_role WHERE AppRoleKey = @roleKey", new { roleKey = _roleKey });
    }

    private HttpClient Admin()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, "TestUser.Admin");
        return client;
    }

    private sealed record Created(int ApiKeyKey, string ApiKey);

    private async Task<HttpResponseMessage> PostKeyAsync(object? permissions, bool send = true)
    {
        var name = $"CT perm key {Guid.NewGuid():N}"[..24];
        object body = send ? new { displayName = name, appRoleKey = _roleKey, permissions } : new { displayName = name, appRoleKey = _roleKey };
        return await Admin().PostAsJsonAsync("/api/admin/api-keys", body);
    }

    private async Task<Created> CreateAsync(object? permissions, bool send = true)
    {
        var response = await PostKeyAsync(permissions, send);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<Created>())!;
        _keys.Add(created.ApiKeyKey);
        return created;
    }

    /// <summary>What the key may do, as a script with its token sees it (GET /api/me).</summary>
    private async Task<List<string>> PermissionsOfAsync(string apiKey)
    {
        var script = _factory.CreateClient();
        script.DefaultRequestHeaders.Remove(BlueTrack.Api.Security.RequireApiRequestHeaderMiddleware.HeaderName);
        var tokenResponse = await script.PostAsJsonAsync("/api/auth/token", new { apiKey });
        Assert.Equal(HttpStatusCode.OK, tokenResponse.StatusCode);
        var token = (await tokenResponse.Content.ReadFromJsonAsync<JsonObject>())!["access_token"]!.GetValue<string>();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var me = (await (await script.SendAsync(request)).Content.ReadFromJsonAsync<JsonObject>())!;
        return me["permissionNames"]!.AsArray().Select(p => p!.GetValue<string>()).Order(StringComparer.Ordinal).ToList();
    }

    private async Task<JsonObject> DetailAsync(int apiKeyKey) =>
        (await Admin().GetFromJsonAsync<JsonObject>($"/api/admin/api-keys/{apiKeyKey}"))!;

    private object UpdateBody(JsonObject detail, object? permissions) => new
    {
        displayName = detail["displayName"]!.GetValue<string>(),
        appRoleKey = _roleKey,
        expiresOn = (string?)null,
        ownerEmail = (string?)null,
        rateLimitPerMinute = (int?)null,
        permissions
    };

    [Fact]
    public async Task ANewKeyWithNoChoice_IsReadOnly()
    {
        var created = await CreateAsync(null, send: false);

        Assert.Equal(["ViewDashboard"], await PermissionsOfAsync(created.ApiKey));
        var detail = await DetailAsync(created.ApiKeyKey);
        Assert.True(detail["limitPermissions"]!.GetValue<bool>());
        Assert.Equal(1, detail["permissionCount"]!.GetValue<int>());
        Assert.Equal(["ViewDashboard"], detail["permissions"]!.AsArray().Select(p => p!.GetValue<string>()));
    }

    [Fact]
    public async Task AKey_HasWhatIsChosen_AndTheChoiceIsChecked()
    {
        var created = await CreateAsync(new[] { "EditAccountProgress", "ViewDashboard" });
        Assert.Equal(["EditAccountProgress", "ViewDashboard"], await PermissionsOfAsync(created.ApiKey));

        Assert.Equal(HttpStatusCode.BadRequest, (await PostKeyAsync(new[] { "ViewAuditLog" })).StatusCode);          // not in its role
        Assert.Equal(HttpStatusCode.BadRequest, (await PostKeyAsync(new[] { "ManageApiKeys", "ViewDashboard" })).StatusCode);   // never given to a key
        Assert.Equal(HttpStatusCode.BadRequest, (await PostKeyAsync(Array.Empty<string>())).StatusCode);
    }

    [Fact]
    public async Task APermissionTheRoleLoses_IsLostByTheKeyAtOnce()
    {
        var created = await CreateAsync(new[] { "EditAccountProgress", "ViewDashboard" });
        await using (var connection = new SqlConnection(TestDatabase.ConnectionString))
            await connection.ExecuteAsync("""
                DELETE rp FROM web.role_permission rp JOIN web.app_permission p ON p.PermissionKey = rp.PermissionKey
                WHERE rp.RoleKey = @roleKey AND p.PermissionName = 'EditAccountProgress'
                """, new { roleKey = _roleKey });

        Assert.Equal(["ViewDashboard"], await PermissionsOfAsync(created.ApiKey));
        Assert.Equal(1, (await DetailAsync(created.ApiKeyKey))["permissionCount"]!.GetValue<int>());
    }

    [Fact]
    public async Task AnOlderKey_KeepsItsRolesPermissions_UntilEditedWithAChoice()
    {
        var created = await CreateAsync(new[] { "ViewDashboard" });
        await using (var connection = new SqlConnection(TestDatabase.ConnectionString))
            await connection.ExecuteAsync("UPDATE web.api_key SET LimitPermissions = 0 WHERE ApiKeyKey = @key; DELETE FROM web.api_key_permission WHERE ApiKeyKey = @key",
                new { key = created.ApiKeyKey });
        Assert.Equal(["EditAccountProgress", "ViewDashboard"], await PermissionsOfAsync(created.ApiKey));   // never ManageApiKeys
        var detail = await DetailAsync(created.ApiKeyKey);
        Assert.False(detail["limitPermissions"]!.GetValue<bool>());
        Assert.Equal(2, detail["permissionCount"]!.GetValue<int>());

        // An edit without permissions leaves it as it is.
        Assert.Equal(HttpStatusCode.NoContent, (await Admin().PutAsJsonAsync($"/api/admin/api-keys/{created.ApiKeyKey}", UpdateBody(detail, null))).StatusCode);
        Assert.False((await DetailAsync(created.ApiKeyKey))["limitPermissions"]!.GetValue<bool>());

        // An edit with a choice limits it, and the change is audited.
        Assert.Equal(HttpStatusCode.NoContent, (await Admin().PutAsJsonAsync($"/api/admin/api-keys/{created.ApiKeyKey}", UpdateBody(detail, new[] { "ViewDashboard" }))).StatusCode);
        Assert.True((await DetailAsync(created.ApiKeyKey))["limitPermissions"]!.GetValue<bool>());
        Assert.Equal(["ViewDashboard"], await PermissionsOfAsync(created.ApiKey));

        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PutAsJsonAsync($"/api/admin/api-keys/{created.ApiKeyKey}", UpdateBody(detail, new[] { "ManageApiKeys" }))).StatusCode);

        await using var audit = new SqlConnection(TestDatabase.ConnectionString);
        var change = await audit.QuerySingleAsync<(string OldValue, string NewValue)>("""
            SELECT TOP (1) fc.OldValue, fc.NewValue FROM web.audit_field_change fc
            JOIN web.audit_event e ON e.AuditEventKey = fc.AuditEventKey
            JOIN web.dim_audit_event_type t ON t.AuditEventTypeKey = e.AuditEventTypeKey
            WHERE t.EventTypeName = 'ApiKeyChanged' AND e.EntityKey = @key AND fc.FieldName = 'Permissions'
            ORDER BY fc.AuditFieldChangeKey DESC
            """, new { key = created.ApiKeyKey.ToString() });
        Assert.Equal(("EditAccountProgress, ViewDashboard", "ViewDashboard"), change);
    }

    [Fact]
    public async Task Rotate_CopiesTheChosenPermissions()
    {
        var created = await CreateAsync(new[] { "EditAccountProgress" });
        var response = await Admin().PostAsync($"/api/admin/api-keys/{created.ApiKeyKey}/rotate", null);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var rotated = (await response.Content.ReadFromJsonAsync<Created>())!;
        _keys.Add(rotated.ApiKeyKey);

        Assert.Equal(["EditAccountProgress"], await PermissionsOfAsync(rotated.ApiKey));
    }

    [Fact]
    public async Task Options_ListWhatEachRoleCanGiveAKey()
    {
        var options = (await Admin().GetFromJsonAsync<JsonObject>("/api/admin/api-keys/options"))!;
        var role = options["roles"]!.AsArray().Single(r => r!["appRoleKey"]!.GetValue<int>() == _roleKey)!;
        Assert.Equal(["EditAccountProgress", "ViewDashboard"], role["permissionNames"]!.AsArray().Select(p => p!.GetValue<string>()));

        var catalog = options["permissions"]!.AsArray().ToDictionary(p => p!["permissionName"]!.GetValue<string>(), p => p!["defaultForNewKey"]!.GetValue<bool>());
        Assert.True(catalog["ViewDashboard"]);
        Assert.False(catalog["EditAccountProgress"]);
        Assert.False(catalog["ViewDnaSensitiveColumns"]);
        Assert.False(catalog.ContainsKey("ManageApiKeys"));
    }
}
