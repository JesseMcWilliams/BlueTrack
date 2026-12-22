using System.Net;
using System.Net.Http.Json;
using BlueTrack.Api.Models;
using BlueTrack.Api.Tests.Integration;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// D-440: saved views. Private to their owner unless shared; sharing needs ShareViews (Analyst and Admin, not Viewer);
/// a shared view is changed or deleted by its owner or an admin; the default goes with a view that is unshared or deleted.
/// </summary>
public class SavedViewsTests : IClassFixture<BlueTrackWebApplicationFactory>, IAsyncLifetime
{
    private readonly BlueTrackWebApplicationFactory _factory;
    private readonly string _tag = $"sv{Guid.NewGuid():N}"[..12];

    public SavedViewsTests(BlueTrackWebApplicationFactory factory) => _factory = factory;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("DELETE FROM web.saved_view WHERE ViewName LIKE @tag", new { tag = $"%{_tag}%" });
    }

    private HttpClient Client(string user)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, user);
        return client;
    }

    private static object Body(string name, bool shared = false, string list = "accounts") => new
    {
        list,
        name,
        query = new Dictionary<string, string[]> { ["stage"] = ["Discovery"], ["application"] = ["5", "6"], ["page"] = ["3"], ["search"] = [""] },
        isShared = shared
    };

    private async Task<SavedViewList> ListAsync(string user, string list = "accounts") =>
        (await Client(user).GetFromJsonAsync<SavedViewList>($"/api/saved-views?list={list}"))!;

    [Fact]
    public async Task A_PrivateView_IsSeenOnlyByItsOwner_WithoutThePageNumber()
    {
        var response = await Client("TestUser.Viewer").PostAsJsonAsync("/api/saved-views", Body($"Mine {_tag}"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var view = (await response.Content.ReadFromJsonAsync<SavedView>())!;
        Assert.Equal(["application", "stage"], view.Query.Keys.Order());   // page and the empty search are left out
        Assert.Equal(["5", "6"], view.Query["application"]);
        Assert.True(view.IsMine);
        Assert.True(view.CanEdit);

        Assert.Contains((await ListAsync("TestUser.Viewer")).Views, v => v.SavedViewKey == view.SavedViewKey);
        Assert.DoesNotContain((await ListAsync("TestUser.Analyst")).Views, v => v.SavedViewKey == view.SavedViewKey);
        Assert.DoesNotContain((await ListAsync("TestUser.Viewer", "safes")).Views, v => v.SavedViewKey == view.SavedViewKey);
        Assert.Equal(HttpStatusCode.NotFound, (await Client("TestUser.Analyst").DeleteAsync($"/api/saved-views/{view.SavedViewKey}")).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict, (await Client("TestUser.Viewer").PostAsJsonAsync("/api/saved-views", Body($"Mine {_tag}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client("TestUser.Viewer").PostAsJsonAsync("/api/saved-views", Body($"Share {_tag}", shared: true))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Client("TestUser.Viewer").PostAsJsonAsync("/api/saved-views", Body($"X {_tag}", list: "audit-log"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Client("TestUser.Viewer").PostAsJsonAsync("/api/saved-views",
            new { list = "accounts", name = $"Bad {_tag}", query = new Dictionary<string, string[]> { ["bad key"] = ["1"] } })).StatusCode);
    }

    [Fact]
    public async Task A_SharedView_IsSeenByEveryone_ChangedByItsOwnerOrAnAdmin_AndUnsharingDropsOthersDefaults()
    {
        var response = await Client("TestUser.Analyst").PostAsJsonAsync("/api/saved-views", Body($"Team {_tag}", shared: true));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var key = (await response.Content.ReadFromJsonAsync<SavedView>())!.SavedViewKey;

        var seen = Assert.Single((await ListAsync("TestUser.Viewer")).Views, v => v.SavedViewKey == key);
        Assert.False(seen.IsMine);
        Assert.False(seen.CanEdit);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client("TestUser.Viewer").DeleteAsync($"/api/saved-views/{key}")).StatusCode);

        // The Viewer opens the list with it.
        Assert.Equal(HttpStatusCode.NoContent, (await Client("TestUser.Viewer").PutAsJsonAsync("/api/saved-views/default", new { list = "accounts", savedViewKey = key })).StatusCode);
        Assert.Equal(key, (await ListAsync("TestUser.Viewer")).DefaultViewKey);
        Assert.Equal(HttpStatusCode.NotFound, (await Client("TestUser.Viewer").PutAsJsonAsync("/api/saved-views/default", new { list = "safes", savedViewKey = key })).StatusCode);

        // Unshared: gone from the Viewer's list and default; the owner keeps it.
        var update = await Client("TestUser.Analyst").PutAsJsonAsync($"/api/saved-views/{key}", Body($"Team {_tag}"));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var viewer = await ListAsync("TestUser.Viewer");
        Assert.DoesNotContain(viewer.Views, v => v.SavedViewKey == key);
        Assert.Null(viewer.DefaultViewKey);
        Assert.Contains((await ListAsync("TestUser.Analyst")).Views, v => v.SavedViewKey == key);

        // Shared again, an admin may delete it.
        Assert.Equal(HttpStatusCode.OK, (await Client("TestUser.Analyst").PutAsJsonAsync($"/api/saved-views/{key}", Body($"Team {_tag}", shared: true))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Client("TestUser.Admin").DeleteAsync($"/api/saved-views/{key}")).StatusCode);
        Assert.DoesNotContain((await ListAsync("TestUser.Analyst")).Views, v => v.SavedViewKey == key);

        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var events = (await connection.QueryAsync<string>("""
            SELECT e.Detail FROM web.audit_event e JOIN web.dim_audit_event_type t ON t.AuditEventTypeKey = e.AuditEventTypeKey
            WHERE t.EventTypeName = 'SharedView' AND e.EntityKey = @key ORDER BY e.AuditEventKey
            """, new { key = key.ToString() })).AsList();
        Assert.Equal(4, events.Count);   // saved, unshared, shared, deleted
        Assert.Contains("deleted", events[^1]);
    }

    // D-441: a list's columns are a preference of up to 2,000 characters (script 105), not audited.
    [Fact]
    public async Task ListColumns_AreKeptAsALongPreference_WithoutAnAuditRow()
    {
        var client = Client("TestUser.Viewer");
        var columns = System.Text.Json.JsonSerializer.Serialize(Enumerable.Range(1, 60).Select(i => $"column{i:D2}{_tag}"));
        Assert.True(columns.Length > 200);
        var put = await client.PutAsJsonAsync("/api/me/preferences/Columns.accounts", new { value = columns });
        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        try
        {
            await using var connection = new SqlConnection(TestDatabase.ConnectionString);
            Assert.Equal(columns, await connection.QuerySingleAsync<string>("""
                SELECT p.PreferenceValue FROM web.user_preference p JOIN web.app_user u ON u.UserKey = p.UserKey
                WHERE u.ExternalIdentifier = 'TestUser.Viewer' AND p.PreferenceKey = 'Columns.accounts'
                """));
            Assert.Equal(0, await connection.QuerySingleAsync<int>(
                "SELECT COUNT(*) FROM web.audit_event WHERE EntityName = 'user_preference' AND EntityKey = 'Columns.accounts'"));
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/me/preferences/Columns.accounts", new { value = new string('x', 2001) })).StatusCode);
        }
        finally
        {
            await client.DeleteAsync("/api/me/preferences/Columns.accounts");
        }
    }
}
