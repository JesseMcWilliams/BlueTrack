using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BlueTrack.Api.Models;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>D-392: Admin > Database Usage, read from the test database's own catalog views.</summary>
public class DatabaseUsageTests(BlueTrackWebApplicationFactory factory) : IClassFixture<BlueTrackWebApplicationFactory>
{
    private HttpClient Client(string user)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, user);
        return client;
    }

    [Fact]
    public async Task TheUsage_HasTheFiles_TheRecoveryModel_AndEveryTable_LargestFirst_ByArea()
    {
        var body = (await Client("TestUser.Admin").GetFromJsonAsync<JsonObject>("/api/admin/database-usage"))!;

        var summary = body["summary"]!.AsObject();
        Assert.False(string.IsNullOrEmpty(summary["databaseName"]!.GetValue<string>()));
        Assert.Contains(summary["recoveryModel"]!.GetValue<string>(), new[] { "FULL", "SIMPLE", "BULK_LOGGED" });
        Assert.True(summary["dataBytes"]!.GetValue<long>() > 0);
        Assert.True(summary["logBytes"]!.GetValue<long>() > 0);

        var tables = body["tables"]!.AsArray().Select(t => t!.AsObject()).ToList();
        var account = tables.Single(t => t["schemaName"]!.GetValue<string>() == "dbo" && t["tableName"]!.GetValue<string>() == "fact_account");
        Assert.Equal(DatabaseUsageAreas.Accounts, account["area"]!.GetValue<string>());
        Assert.Equal(DatabaseUsageAreas.History,
            tables.Single(t => t["tableName"]!.GetValue<string>() == "fact_account_progress_history")["area"]!.GetValue<string>());
        var sizes = tables.Select(t => t["reservedBytes"]!.GetValue<long>()).ToList();
        Assert.Equal(sizes.OrderByDescending(s => s), sizes);
        Assert.All(tables, t => Assert.Equal(t["reservedBytes"]!.GetValue<long>(),
            t["dataBytes"]!.GetValue<long>() + t["indexBytes"]!.GetValue<long>() + t["unusedBytes"]!.GetValue<long>()));

        var areas = body["areas"]!.AsArray().Select(a => a!.AsObject()).ToList();
        Assert.Equal(tables.Count, areas.Sum(a => a["tableCount"]!.GetValue<int>()));
        Assert.Equal(tables.Sum(t => t["reservedBytes"]!.GetValue<long>()), areas.Sum(a => a["reservedBytes"]!.GetValue<long>()));
    }

    [Fact]
    public async Task TheUsage_NeedsViewDeploymentInfo_AndExportsTheTables()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await Client("TestUser.Viewer").GetAsync("/api/admin/database-usage")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client("TestUser.Viewer").GetAsync("/api/admin/database-usage/export?format=csv")).StatusCode);

        var csv = await Client("TestUser.Admin").GetStringAsync("/api/admin/database-usage/export?format=csv");
        Assert.Contains("Table,Area,Rows,Size (bytes),Data (bytes),Indexes (bytes),Unused (bytes)", csv);
        Assert.Contains("dbo.fact_account,", csv);
    }
}
