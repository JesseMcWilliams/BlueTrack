using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BlueTrack.Api.Tests.Integration;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>D-423: the Safes list -- its counts against the tables, its filters, sort, paging, export and permission.</summary>
public class SafeListTests : IClassFixture<BlueTrackWebApplicationFactory>
{
    private readonly BlueTrackWebApplicationFactory _factory;

    public SafeListTests(BlueTrackWebApplicationFactory factory)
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
    public async Task List_CountsEachSafesAccountsAndMembers_AsTheTablesHoldThem()
    {
        var viewer = Client("TestUser.Viewer");
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var expected = (await connection.QueryAsync<(int SafeKey, int Accounts, int Members)>("""
            SELECT ds.SafeKey,
                   (SELECT COUNT(*) FROM dbo.fact_account fa WHERE fa.SafeKey = ds.SafeKey AND fa.IsDeleted = 0),
                   (SELECT COUNT(*) FROM dbo.fact_safe_entitlement fse WHERE fse.SafeKey = ds.SafeKey
                      AND NOT (fse.MemberType = 'User' AND ISNULL(fse.IsPredefinedUser, 0) = 1))
            FROM dbo.dim_safe ds
            """)).ToDictionary(r => r.SafeKey);
        Assert.NotEmpty(expected);

        var response = await viewer.GetAsync("/api/safe-list?pageSize=500");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected.Count.ToString(), response.Headers.GetValues("X-Total-Count").Single());
        var rows = (await response.Content.ReadFromJsonAsync<JsonArray>())!;
        Assert.NotEmpty(rows);
        foreach (var row in rows)
        {
            var key = row!["safeKey"]!.GetValue<int>();
            Assert.Equal(expected[key].Accounts, row["accountCount"]!.GetValue<int>());
            Assert.Equal(expected[key].Members, row["memberCount"]!.GetValue<int>());
            Assert.Contains(row["policyResult"]!.GetValue<string>(), new[] { "Compliant", "Failing", "NoPolicy", "NotChecked" });
        }
    }

    [Fact]
    public async Task Filters_Sort_AndPaging_NarrowAndOrderTheList()
    {
        var viewer = Client("TestUser.Viewer");
        var all = await ListPages.GetAllAsync(viewer, "/api/safe-list?sort=accountCount:desc");
        var counts = all.Select(r => r!["accountCount"]!.GetValue<int>()).ToList();
        Assert.Equal(counts.OrderByDescending(c => c), counts);
        Assert.Equal(all.Count, all.Select(r => r!["safeKey"]!.GetValue<int>()).Distinct().Count());   // paging repeats and skips nothing

        var first = all[0]!["safeName"]!.GetValue<string>();
        var searched = await ListPages.GetAllAsync(viewer, $"/api/safe-list?search={Uri.EscapeDataString(first)}");
        Assert.Contains(searched, r => r!["safeName"]!.GetValue<string>() == first);
        Assert.All(searched, r => Assert.Contains(first, r!["safeName"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase));

        var unassigned = await ListPages.GetAllAsync(viewer, "/api/safe-list?unassigned=true");
        Assert.All(unassigned, r => Assert.Null(r!["applicationKey"]));
        Assert.Equal(all.Count(r => r!["applicationKey"] is null), unassigned.Count);

        var notChecked = await ListPages.GetAllAsync(viewer, "/api/safe-list?policyResult=NotChecked");
        Assert.All(notChecked, r => Assert.Equal("NotChecked", r!["policyResult"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.BadRequest, (await viewer.GetAsync("/api/safe-list?policyResult=Maybe")).StatusCode);

        var sources = (await viewer.GetFromJsonAsync<JsonArray>("/api/safe-list/sources"))!.Select(s => s!.GetValue<string>()).ToList();
        Assert.NotEmpty(sources);
        var fromFirstSource = await ListPages.GetAllAsync(viewer, $"/api/safe-list?source={sources[0]}");
        Assert.All(fromFirstSource, r => Assert.Equal(sources[0], r!["source"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Export_HoldsEveryMatchingSafe_AndTheListNeedsViewDashboard()
    {
        var viewer = Client("TestUser.Viewer");
        var csv = await viewer.GetStringAsync("/api/safe-list/export?format=csv&unassigned=true");
        var lines = csv.TrimStart('﻿').Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Safe,Source,Application,Accounts,Highest risk score,Risk band,CPM,Members,Safe Access Policy,Policy result", lines[0]);
        var matching = await viewer.GetAsync("/api/safe-list?unassigned=true&pageSize=1");
        Assert.Equal(int.Parse(matching.Headers.GetValues("X-Filtered-Count").Single()), lines.Length - 1);

        Assert.Equal(HttpStatusCode.Forbidden, (await Client("TestUser.DoesNotExist").GetAsync("/api/safe-list")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client("TestUser.DoesNotExist").GetAsync("/api/safe-list/export?format=csv")).StatusCode);
    }
}
