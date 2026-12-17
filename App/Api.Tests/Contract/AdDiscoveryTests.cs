using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BlueTrack.Api.AdDiscovery;
using BlueTrack.Api.Tests.Integration;
using BlueTrack.Api.Models;
using Dapper;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>D-317: AD Account Discovery on Data Sources: its run time, Run now, and the run log.</summary>
// One at a time with the other "AdDiscoveryRuns" tests: a discovery run reads every LDAP domain in the database, so
// Run now would read the domains these tests add, and the new-account email reads the latest run, whichever test made it.
[Collection("AdDiscoveryRuns")]
public class AdDiscoveryTests(BlueTrackWebApplicationFactory factory) : IClassFixture<BlueTrackWebApplicationFactory>
{
    private HttpClient Client(string user)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, user);
        return client;
    }

    [Fact]
    public async Task RunTime_IsSavedAsHHmm_AndABadOneIsRefused()
    {
        var client = Client("TestUser.Admin");
        var before = (await client.GetFromJsonAsync<JsonObject>("/api/admin/ad-discovery"))!["runTime"]!.GetValue<string>();
        try
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/admin/ad-discovery/settings", new { runTime = "25:00" })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync("/api/admin/ad-discovery/settings", new { runTime = "05:15" })).StatusCode);
            Assert.Equal("05:15", (await client.GetFromJsonAsync<JsonObject>("/api/admin/ad-discovery"))!["runTime"]!.GetValue<string>());
        }
        finally
        {
            await client.PutAsJsonAsync("/api/admin/ad-discovery/settings", new { runTime = before });
        }
    }

    // The test database has no LDAP domain, so a run has nothing to do and says so.
    [Fact]
    public async Task RunNow_IsRecorded_WithWhoStartedIt_AndWhyItHadNothingToDo()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var before = await connection.QuerySingleAsync<int>("SELECT ISNULL(MAX(AdDiscoveryRunKey), 0) FROM web.ad_discovery_run");

        var response = await Client("TestUser.Admin").PostAsync("/api/admin/ad-discovery/run", null);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        (string Status, string TriggeredBy, string? Message)? run = null;
        for (var i = 0; i < 100 && run is not { Status: not "Running" }; i++)
        {
            await Task.Delay(100);
            run = await connection.QuerySingleOrDefaultAsync<(string, string, string?)?>(
                "SELECT TOP (1) Status, TriggeredBy, Message FROM web.ad_discovery_run WHERE AdDiscoveryRunKey > @before ORDER BY AdDiscoveryRunKey", new { before });
        }

        Assert.NotNull(run);
        Assert.Equal("Skipped", run.Value.Status);
        Assert.Contains("TestUser.Admin", run.Value.TriggeredBy);
        Assert.Contains("No enabled LDAP domain is used as a data source", run.Value.Message);
        var recent = (await Client("TestUser.Admin").GetFromJsonAsync<JsonObject>("/api/admin/ad-discovery"))!["recentRuns"]!.AsArray();
        Assert.Contains(recent, r => r!["status"]!.GetValue<string>() == "Skipped");
    }

    // D-324: Data Sources turns a domain's use as a data source on and off, and lists the domains with it.
    [Fact]
    public async Task ADomainsUseAsADataSource_IsSetFromDataSources()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var domain = $"ct-flag-{Guid.NewGuid():N}"[..20] + ".local";
        var key = await connection.QuerySingleAsync<int>(
            "INSERT INTO web.ldap_config (DomainName, IsEnabled, UseTrustedConnection, UseSsl) OUTPUT inserted.LdapConfigKey VALUES (@domain, 1, 1, 0)", new { domain });
        try
        {
            var client = Client("TestUser.Admin");
            Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/admin/ad-discovery/domains/{key}", new { useAsDataSource = false })).StatusCode);
            Assert.False(await connection.QuerySingleAsync<bool>("SELECT UseAsDataSource FROM web.ldap_config WHERE LdapConfigKey = @key", new { key }));

            var domains = (await client.GetFromJsonAsync<JsonObject>("/api/admin/ad-discovery"))!["domains"]!.AsArray();
            Assert.Contains(domains, d => d!["domainName"]!.GetValue<string>() == domain && !d["useAsDataSource"]!.GetValue<bool>());
            Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync("/api/admin/ad-discovery/domains/2147483647", new { useAsDataSource = true })).StatusCode);
        }
        finally
        {
            await connection.ExecuteAsync("DELETE FROM web.ldap_config WHERE LdapConfigKey = @key", new { key });
        }
    }

    // D-385: a scope is checked against the directory when added (and when its OU changes), validated, audited, and
    // listed with the domains; a missing OU, a duplicate and a bad score are refused.
    [Fact]
    public async Task Scopes_AreCheckedAgainstTheDirectory_AddedChangedAndDeleted()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var domain = $"ct-scope-{Guid.NewGuid():N}"[..20] + ".local";
        const string ou = "OU=Svc,DC=ct,DC=local";
        var ldapConfigKey = await connection.QuerySingleAsync<int>(
            "INSERT INTO web.ldap_config (DomainName, IsEnabled, UseTrustedConnection, UseSsl) OUTPUT inserted.LdapConfigKey VALUES (@domain, 1, 1, 0)", new { domain });
        var directory = new FakeAdDirectory(new() { [domain] = [] }, otherContainers: [ou, "OU=Other,DC=ct,DC=local"]);
        using var withFake = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddScoped<IAdDirectory>(_ => directory)));
        var client = withFake.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, "TestUser.Admin");
        try
        {
            var check = await (await client.PostAsJsonAsync("/api/admin/ad-discovery/scopes/check", new { ldapConfigKey, distinguishedName = "OU=Missing,DC=ct,DC=local" })).Content.ReadFromJsonAsync<JsonObject>();
            Assert.False(check!["ok"]!.GetValue<bool>());
            Assert.Contains("no such object", check["error"]!.GetValue<string>());

            var missing = await client.PostAsJsonAsync("/api/admin/ad-discovery/scopes", new { ldapConfigKey, distinguishedName = "OU=Missing,DC=ct,DC=local", baseRiskScore = 600 });
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/admin/ad-discovery/scopes", new { ldapConfigKey, distinguishedName = ou, baseRiskScore = 1001 })).StatusCode);

            var created = await client.PostAsJsonAsync("/api/admin/ad-discovery/scopes", new { ldapConfigKey, distinguishedName = " OU=Svc , DC=ct,DC=local", baseRiskScore = 600, assignClass = "Service" });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var scopeKey = (await created.Content.ReadFromJsonAsync<JsonObject>())!["adDiscoveryScopeKey"]!.GetValue<int>();
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/admin/ad-discovery/scopes", new { ldapConfigKey, distinguishedName = ou })).StatusCode);

            var scopes = (await client.GetFromJsonAsync<JsonObject>("/api/admin/ad-discovery"))!["scopes"]!.AsArray();
            var listed = Assert.Single(scopes, s => s!["adDiscoveryScopeKey"]!.GetValue<int>() == scopeKey)!;
            Assert.Equal((ou, domain, 600, "Service", true), (listed["distinguishedName"]!.GetValue<string>(), listed["domainName"]!.GetValue<string>(),
                listed["baseRiskScore"]!.GetValue<int>(), listed["assignClass"]!.GetValue<string>(), listed["includeSubtree"]!.GetValue<bool>()));
            // D-386: users by default, not computers.
            Assert.Equal((true, false, false), (listed["findUsers"]!.GetValue<bool>(), listed["findComputers"]!.GetValue<bool>(), listed["findGroups"]!.GetValue<bool>()));

            // Turning it off doesn't need the directory; moving it to a missing OU is refused.
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/admin/ad-discovery/scopes/{scopeKey}",
                new { distinguishedName = ou, findUsers = false, findComputers = false })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/admin/ad-discovery/scopes/{scopeKey}",
                new { distinguishedName = ou, isEnabled = false, includeSubtree = false, baseRiskScore = 700, findUsers = false, findComputers = true, findGroups = true })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/admin/ad-discovery/scopes/{scopeKey}",
                new { distinguishedName = "OU=Missing,DC=ct,DC=local", isEnabled = true })).StatusCode);
            var saved = await connection.QuerySingleAsync<(bool IsEnabled, bool IncludeSubtree, int BaseRiskScore, string? AssignClass, bool FindUsers, bool FindComputers, bool FindGroups)>(
                "SELECT IsEnabled, IncludeSubtree, BaseRiskScore, AssignClass, FindUsers, FindComputers, FindGroups FROM web.ad_discovery_scope WHERE AdDiscoveryScopeKey = @scopeKey", new { scopeKey });
            Assert.Equal((false, false, 700, (string?)null, false, true, true), saved);

            Assert.True(await connection.QuerySingleAsync<int>("""
                SELECT COUNT(*) FROM web.audit_event e JOIN web.dim_audit_event_type t ON t.AuditEventTypeKey = e.AuditEventTypeKey
                WHERE t.EventTypeName = 'AdDiscoveryScopeChanged' AND e.EntityName = 'ad_discovery_scope' AND e.EntityKey = @key
                """, new { key = scopeKey.ToString() }) >= 2);

            Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/admin/ad-discovery/scopes/{scopeKey}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/admin/ad-discovery/scopes/{scopeKey}")).StatusCode);
        }
        finally
        {
            await connection.ExecuteAsync("DELETE FROM web.ldap_config WHERE LdapConfigKey = @ldapConfigKey", new { ldapConfigKey });
        }
    }

    [Fact]
    public async Task Viewer_IsForbidden()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await Client("TestUser.Viewer").GetAsync("/api/admin/ad-discovery")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client("TestUser.Viewer").PostAsync("/api/admin/ad-discovery/run", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client("TestUser.Viewer").PostAsJsonAsync("/api/admin/ad-discovery/scopes", new { ldapConfigKey = 1, distinguishedName = "OU=A,DC=b" })).StatusCode);
    }

    [Theory]
    [InlineData(2, 2, 0, "Succeeded")]
    [InlineData(2, 1, 1, "Partial")]
    [InlineData(2, 0, 2, "Failed")]
    public void Summary_Status_FollowsTheDomainsRead(int domains, int read, int problems, string expected)
    {
        var summary = new AdDiscoveryRunSummary(domains, read, 5, Enumerable.Repeat("x", problems).ToList(), null);
        Assert.Equal(expected, summary.Status);
        Assert.Equal("Skipped", AdDiscoveryRunSummary.Skip("nothing").Status);
    }
}
