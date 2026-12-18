using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// D-408 (script 89): a Target's domain is the one set by hand, else what follows the first dot of its FQDN identifier.
/// It is shown, sortable, found by the search, set by the edit page (blank clears it) and by bulk edit.
/// </summary>
public class TargetDomainTests : IClassFixture<BlueTrackWebApplicationFactory>
{
    private readonly BlueTrackWebApplicationFactory _factory;

    public TargetDomainTests(BlueTrackWebApplicationFactory factory) => _factory = factory;

    private sealed record Row(int TargetKey, string TargetName, string? DomainName, string? Domain);
    private sealed record Created(int TargetKey);
    private sealed record TargetType(int TargetTypeKey, string TypeCode);

    private HttpClient AdminClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, "TestUser.Admin");
        return client;
    }

    [Fact]
    public async Task TheDomain_IsSetByHandOrReadFromTheFqdn_SortableAndSearchable()
    {
        var client = AdminClient();
        var types = await client.GetFromJsonAsync<List<TargetType>>("/api/admin/targets/target-types");
        var server = Assert.Single(types!, t => t.TypeCode == "Server").TargetTypeKey;
        var tag = Guid.NewGuid().ToString("N")[..10];
        var keys = new List<int>();

        async Task<int> Create(string name, string? domainName, string? fqdn)
        {
            var response = await client.PostAsJsonAsync("/api/admin/targets", new
            {
                targetTypeKey = server, targetName = $"DomainTest_{tag}_{name}", riskScore = 100, domainName,
                identifiers = fqdn is null ? Array.Empty<object>() : new object[] { new { identifierType = "FQDN", identifierValue = fqdn } }
            });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var key = (await response.Content.ReadFromJsonAsync<Created>())!.TargetKey;
            keys.Add(key);
            return key;
        }

        try
        {
            var fromFqdn = await Create("a", null, $"web01.Zeta-{tag}.Example.com");
            var byHand = await Create("b", $" Alpha-{tag}.Corp. ", $"db01.zeta-{tag}.example.com");
            var none = await Create("c", null, null);

            var rows = (await client.GetFromJsonAsync<List<Row>>($"/api/admin/targets?search=DomainTest_{tag}_&sort=domain:asc"))!;
            Assert.Equal([none, byHand, fromFqdn], rows.Select(r => r.TargetKey));   // no domain first, then alphabetical
            Assert.Equal((null, null), (rows[0].DomainName, rows[0].Domain));
            Assert.Equal(($"alpha-{tag}.corp", $"alpha-{tag}.corp"), (rows[1].DomainName, rows[1].Domain));
            Assert.Equal((null, $"zeta-{tag}.example.com"), (rows[2].DomainName, rows[2].Domain));

            // The search finds a domain set by hand (one read from the FQDN is found by the FQDN already).
            var found = (await client.GetFromJsonAsync<List<Row>>($"/api/admin/targets?search=alpha-{tag}"))!;
            Assert.Equal([byHand], found.Select(r => r.TargetKey));

            // An edit without it clears it: the domain is read from the FQDN again.
            var put = await client.PutAsJsonAsync($"/api/admin/targets/{byHand}", new
            {
                targetTypeKey = server, targetName = $"DomainTest_{tag}_b", riskScore = 100,
                identifiers = new[] { new { identifierType = "FQDN", identifierValue = $"db01.zeta-{tag}.example.com" } }
            });
            Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
            var cleared = (await client.GetFromJsonAsync<Row>($"/api/admin/targets/{byHand}"))!;
            Assert.Equal((null, $"zeta-{tag}.example.com"), (cleared.DomainName, cleared.Domain));

            // Bulk edit sets it on several at once.
            var bulk = await client.PostAsJsonAsync("/api/admin/targets/bulk-edit", new { keys = new[] { fromFqdn, none }, fields = new[] { "DomainName" }, domainName = "Lab.Local" });
            Assert.Equal(HttpStatusCode.OK, bulk.StatusCode);
            Assert.Equal("lab.local", (await client.GetFromJsonAsync<Row>($"/api/admin/targets/{none}"))!.Domain);
            Assert.Equal("lab.local", (await client.GetFromJsonAsync<Row>($"/api/admin/targets/{fromFqdn}"))!.DomainName);

            // What isn't a domain is refused.
            var bad = await client.PutAsJsonAsync($"/api/admin/targets/{none}", new { targetTypeKey = server, targetName = $"DomainTest_{tag}_c", riskScore = 100, domainName = "not a domain", identifiers = Array.Empty<object>() });
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
            var badBulk = await client.PostAsJsonAsync("/api/admin/targets/bulk-edit", new { keys = new[] { none }, fields = new[] { "DomainName" }, domainName = "a..b" });
            Assert.Equal(HttpStatusCode.BadRequest, badBulk.StatusCode);
        }
        finally
        {
            foreach (var key in keys) await client.DeleteAsync($"/api/admin/targets/{key}");
        }
    }
}
