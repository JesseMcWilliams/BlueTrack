using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BlueTrack.Api.Tests.Integration;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>D-425: an access group's page lists its targets and its members.</summary>
public class AccessGroupRelationsTests : IClassFixture<BlueTrackWebApplicationFactory>
{
    private readonly BlueTrackWebApplicationFactory _factory;

    public AccessGroupRelationsTests(BlueTrackWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private HttpClient Client(string user)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, user);
        return client;
    }

    [Fact]
    public async Task Relations_ListTheGroupsTargetsAndTrackedAccounts_WithTotals()
    {
        var admin = Client("TestUser.Admin");
        var tag = Guid.NewGuid().ToString("N")[..8];
        var types = await admin.GetFromJsonAsync<JsonArray>("/api/admin/targets/target-types");
        var serverTypeKey = types!.Single(t => t!["typeCode"]!.GetValue<string>() == "Server")!["targetTypeKey"]!.GetValue<int>();
        var targetKey = (await (await admin.PostAsJsonAsync("/api/admin/targets", new
        {
            targetTypeKey = serverTypeKey, targetName = $"RelTarget{tag}", riskScore = 100,
            identifiers = new[] { new { identifierType = "Hostname", identifierValue = $"rel-{tag}" } }
        })).Content.ReadFromJsonAsync<JsonObject>())!["targetKey"]!.GetValue<int>();
        var groupKey = (await (await admin.PostAsJsonAsync("/api/admin/access-groups", new
        {
            groupName = $"RelGroup{tag}", groupIdentifier = $"rel-{tag}", groupScope = "Domain", baseRiskScore = 100
        })).Content.ReadFromJsonAsync<JsonObject>())!["accessGroupKey"]!.GetValue<int>();
        var accountKey = await TestAccounts.GetAccountKeyAsync("TestAccount03");
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        try
        {
            await connection.ExecuteAsync("""
                INSERT INTO web.access_group_target_map (AccessGroupKey, TargetKey) VALUES (@groupKey, @targetKey);
                INSERT INTO web.account_access_group_map (AccountKey, AccessGroupKey) VALUES (@accountKey, @groupKey);
                """, new { groupKey, targetKey, accountKey });

            var relations = (await admin.GetFromJsonAsync<JsonObject>($"/api/admin/access-groups/{groupKey}/relations"))!;
            Assert.Equal(1, relations["targetTotal"]!.GetValue<int>());
            Assert.Equal(targetKey, relations["targets"]![0]!["targetKey"]!.GetValue<int>());
            Assert.Equal(1, relations["accountTotal"]!.GetValue<int>());
            Assert.Equal(accountKey, relations["accounts"]![0]!["accountKey"]!.GetValue<long>());
            Assert.NotNull(relations["accounts"]![0]!["safeKey"]);
            Assert.Equal(0, relations["discoveredAccountTotal"]!.GetValue<int>());

            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/admin/access-groups/0/relations")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Client("TestUser.Viewer").GetAsync($"/api/admin/access-groups/{groupKey}/relations")).StatusCode);
        }
        finally
        {
            await connection.ExecuteAsync("""
                DELETE FROM web.access_group_target_map WHERE AccessGroupKey = @groupKey;
                DELETE FROM web.account_access_group_map WHERE AccessGroupKey = @groupKey;
                """, new { groupKey });
            await admin.DeleteAsync($"/api/admin/access-groups/{groupKey}");
            await admin.DeleteAsync($"/api/admin/targets/{targetKey}");
        }
    }
}
