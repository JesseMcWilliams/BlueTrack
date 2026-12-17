using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BlueTrack.Api.Tests.Integration;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>D-383: the Targets list's text filter, and Account Progress's address linking to its target.</summary>
public class TargetSearchAndAddressLinkTests : IClassFixture<BlueTrackWebApplicationFactory>
{
    private readonly BlueTrackWebApplicationFactory _factory;

    public TargetSearchAndAddressLinkTests(BlueTrackWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private HttpClient Client(string user)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, user);
        return client;
    }

    private static async Task<int> CreateTargetAsync(HttpClient client, string name, string? hostname = null)
    {
        var types = await client.GetFromJsonAsync<JsonArray>("/api/admin/targets/target-types");
        var serverTypeKey = types!.Single(t => t!["typeCode"]!.GetValue<string>() == "Server")!["targetTypeKey"]!.GetValue<int>();
        var response = await client.PostAsJsonAsync("/api/admin/targets", new
        {
            targetTypeKey = serverTypeKey,
            targetName = name,
            riskScore = 100,
            identifiers = hostname is null ? Array.Empty<object>() : new object[] { new { identifierType = "Hostname", identifierValue = hostname } }
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!["targetKey"]!.GetValue<int>();
    }

    private static async Task DeleteTargetsAsync(params int[] keys)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("""
            DELETE FROM web.target_link WHERE LinkedTargetKey IN @keys OR PrimaryTargetKey IN @keys;
            DELETE FROM web.account_target_map WHERE TargetKey IN @keys;
            DELETE FROM web.target_identifier WHERE TargetKey IN @keys;
            DELETE FROM web.dim_target WHERE TargetKey IN @keys;
            """, new { keys });
    }

    private static List<int> Keys(JsonArray? rows) => rows!.Select(r => r!["targetKey"]!.GetValue<int>()).Order().ToList();

    [Fact]
    public async Task TargetsList_Search_MatchesTheNameOrAnIdentifier_AndSelectAllMatchesTheSame()
    {
        var client = Client("TestUser.Admin");
        var token = Guid.NewGuid().ToString("N");
        var byName = await CreateTargetAsync(client, $"D383_{token}_alpha");
        var byHost = await CreateTargetAsync(client, $"Other_{token[..8]}", hostname: $"d383-{token}-host");
        try
        {
            var both = await client.GetAsync($"/api/admin/targets?search={token}&pageSize=100");
            Assert.Equal(new[] { byName, byHost }.Order(), Keys(await both.Content.ReadFromJsonAsync<JsonArray>()));
            Assert.Equal("2", both.Headers.GetValues("X-Filtered-Count").Single());

            Assert.Equal([byName], Keys(await client.GetFromJsonAsync<JsonArray>($"/api/admin/targets?search={token}_alpha")));
            Assert.Equal([byHost], Keys(await client.GetFromJsonAsync<JsonArray>($"/api/admin/targets?search=d383-{token}-HOST")));
            // _ and % are literal, not wildcards.
            Assert.Empty(Keys(await client.GetFromJsonAsync<JsonArray>($"/api/admin/targets?search=D383%25{token}")));

            var keys = await client.GetFromJsonAsync<JsonObject>($"/api/admin/targets/keys?search={token}");
            Assert.Equal(2, keys!["matchingCount"]!.GetValue<int>());
            Assert.Equal(new[] { byName, byHost }.Order(), keys["keys"]!.AsArray().Select(k => k!.GetValue<int>()).Order());
        }
        finally
        {
            await DeleteTargetsAsync(byName, byHost);
        }
    }

    [Fact]
    public async Task AccountProgressList_GivesTheAddressesTarget_OrTheTargetItIsLinkedTo()
    {
        var admin = Client("TestUser.Admin");
        var token = Guid.NewGuid().ToString("N");
        var target = await CreateTargetAsync(admin, $"D383_addr_{token}");
        var primary = await CreateTargetAsync(admin, $"D383_primary_{token}");
        long accountKey;
        await using (var connection = new SqlConnection(TestDatabase.ConnectionString))
        {
            accountKey = await connection.QuerySingleAsync<long>(
                "INSERT INTO fact_account (SourceSystemKey, SourceAccountId, AccountName, UserName, Address, IsDeleted) OUTPUT inserted.AccountKey VALUES (1, @id, 'D383 account', @user, @address, 0)",
                new { id = $"ContractTest_{token}", user = $"D383_{token}", address = $"addr-{token}" });
            await connection.ExecuteAsync("""
                INSERT INTO dbo.fact_account_progress (AccountKey, CurrentStageKey, CurrentStatusKey)
                SELECT @accountKey, (SELECT TOP (1) StageKey FROM dbo.dim_blueprint_stage ORDER BY StageOrder),
                       (SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = 'In Progress');
                """, new { accountKey });
        }
        try
        {
            async Task<JsonNode?> AddressTargetKey()
            {
                var rows = await admin.GetFromJsonAsync<JsonArray>($"/api/account-progress?search=D383_{token}");
                return Assert.Single(rows!)!["addressTargetKey"];
            }

            Assert.Null(await AddressTargetKey());   // no address-derived link yet

            await using var connection = new SqlConnection(TestDatabase.ConnectionString);
            await connection.ExecuteAsync("INSERT INTO web.account_target_map (AccountKey, TargetKey, SourceMethod) VALUES (@accountKey, @target, 'AddressDerived')", new { accountKey, target });
            Assert.Equal(target, (await AddressTargetKey())!.GetValue<int>());

            // D-229: linked to another target, the address goes to that one.
            await connection.ExecuteAsync("INSERT INTO web.target_link (LinkedTargetKey, PrimaryTargetKey, LinkMethod) VALUES (@target, @primary, 'MatchReview')", new { target, primary });
            Assert.Equal(primary, (await AddressTargetKey())!.GetValue<int>());
        }
        finally
        {
            await DeleteTargetsAsync(target, primary);
            await using var connection = new SqlConnection(TestDatabase.ConnectionString);
            await connection.ExecuteAsync("""
                DELETE FROM dbo.fact_account_progress_history WHERE AccountKey = @accountKey;
                DELETE FROM dbo.fact_account_progress WHERE AccountKey = @accountKey;
                DELETE FROM web.account_risk_score WHERE AccountKey = @accountKey;
                DELETE FROM fact_account WHERE AccountKey = @accountKey;
                """, new { accountKey });
        }
    }
}
