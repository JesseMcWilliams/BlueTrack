using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// D-409 (script 90): tags on Targets and Access Groups -- saved with the item (null leaves them), shared names (case
/// ignored, first spelling kept), the Tag filter on the list and on Select all, bulk add and remove, the list of tags
/// in use, and a tag nothing uses any more is gone.
/// </summary>
public class TagsTests : IClassFixture<BlueTrackWebApplicationFactory>
{
    private readonly BlueTrackWebApplicationFactory _factory;

    public TagsTests(BlueTrackWebApplicationFactory factory) => _factory = factory;

    private sealed record TargetRow(int TargetKey, List<string> Tags);
    private sealed record GroupRow(int AccessGroupKey, List<string> Tags);
    private sealed record Created(int TargetKey, int AccessGroupKey);
    private sealed record TargetType(int TargetTypeKey, string TypeCode);
    private sealed record TagUse(string TagName, int TargetCount, int AccessGroupCount);

    private HttpClient AdminClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, "TestUser.Admin");
        return client;
    }

    [Fact]
    public async Task Tags_AreSavedSharedFilteredAndBulkEdited()
    {
        var client = AdminClient();
        var types = await client.GetFromJsonAsync<List<TargetType>>("/api/admin/targets/target-types");
        var server = Assert.Single(types!, t => t.TypeCode == "Server").TargetTypeKey;
        var tag = Guid.NewGuid().ToString("N")[..8];
        string Tag(string name) => $"{name}-{tag}";
        var targetKeys = new List<int>();
        var groupKeys = new List<int>();

        async Task<int> Target(string name, object? tags)
        {
            var response = await client.PostAsJsonAsync("/api/admin/targets", new { targetTypeKey = server, targetName = $"TagTest_{tag}_{name}", riskScore = 100, tags, identifiers = Array.Empty<object>() });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var key = (await response.Content.ReadFromJsonAsync<Created>())!.TargetKey;
            targetKeys.Add(key);
            return key;
        }

        try
        {
            var dc = await Target("dc", new[] { Tag("DC"), $" {Tag("prod")} ", Tag("dc") });
            var esx = await Target("esx", new[] { Tag("ESX"), Tag("PROD") });
            var none = await Target("none", null);

            var group = await client.PostAsJsonAsync("/api/admin/access-groups", new
            {
                groupName = $"TagTest_{tag}", groupIdentifier = $"TagTest_{tag}", groupScope = "Domain", baseRiskScore = 100, tags = new[] { Tag("prod"), Tag("Admins") }
            });
            Assert.Equal(HttpStatusCode.Created, group.StatusCode);
            var groupKey = (await group.Content.ReadFromJsonAsync<Created>())!.AccessGroupKey;
            groupKeys.Add(groupKey);

            // One name per tag whatever its case: the first spelling is kept, and a repeat is dropped.
            Assert.Equal([Tag("DC"), Tag("prod")], (await client.GetFromJsonAsync<TargetRow>($"/api/admin/targets/{dc}"))!.Tags);
            Assert.Equal([Tag("ESX"), Tag("prod")], (await client.GetFromJsonAsync<TargetRow>($"/api/admin/targets/{esx}"))!.Tags);
            Assert.Empty((await client.GetFromJsonAsync<TargetRow>($"/api/admin/targets/{none}"))!.Tags);
            Assert.Equal([Tag("Admins"), Tag("prod")], (await client.GetFromJsonAsync<GroupRow>($"/api/admin/access-groups/{groupKey}"))!.Tags);

            var uses = (await client.GetFromJsonAsync<List<TagUse>>("/api/admin/access-groups/tags"))!.Where(u => u.TagName.EndsWith(tag)).ToList();
            Assert.Equal([(Tag("Admins"), 0, 1), (Tag("DC"), 1, 0), (Tag("ESX"), 1, 0), (Tag("prod"), 2, 1)], uses.Select(u => (u.TagName, u.TargetCount, u.AccessGroupCount)));

            // The Tag filter, case ignored, on the list and on Select all; and on Access Groups.
            var prod = (await client.GetFromJsonAsync<List<TargetRow>>($"/api/admin/targets?search=TagTest_{tag}_&tag={Tag("PROD")}"))!;
            Assert.Equal([dc, esx], prod.Select(r => r.TargetKey).Order());
            var keys = await client.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/admin/targets/keys?search=TagTest_{tag}_&tag={Tag("ESX")}");
            Assert.Equal([esx], keys.GetProperty("keys").EnumerateArray().Select(k => k.GetInt32()));
            Assert.Equal([groupKey], (await client.GetFromJsonAsync<List<GroupRow>>($"/api/admin/access-groups?tag={Tag("admins")}"))!.Select(r => r.AccessGroupKey));

            // An edit without tags leaves them; with tags replaces them.
            var put = await client.PutAsJsonAsync($"/api/admin/targets/{dc}", new { targetTypeKey = server, targetName = $"TagTest_{tag}_dc", riskScore = 100, identifiers = Array.Empty<object>() });
            Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
            Assert.Equal([Tag("DC"), Tag("prod")], (await client.GetFromJsonAsync<TargetRow>($"/api/admin/targets/{dc}"))!.Tags);
            put = await client.PutAsJsonAsync($"/api/admin/targets/{dc}", new { targetTypeKey = server, targetName = $"TagTest_{tag}_dc", riskScore = 100, tags = new[] { Tag("prod") }, identifiers = Array.Empty<object>() });
            Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
            Assert.Equal([Tag("prod")], (await client.GetFromJsonAsync<TargetRow>($"/api/admin/targets/{dc}"))!.Tags);
            // DC is used by nothing now, so it is gone.
            Assert.DoesNotContain((await client.GetFromJsonAsync<List<TagUse>>("/api/admin/targets/tags"))!, u => u.TagName == Tag("DC"));

            // Bulk: add and remove, comma-separated, on Targets and Access Groups.
            var bulk = await client.PostAsJsonAsync("/api/admin/targets/bulk-edit", new { keys = new[] { dc, esx, none }, fields = new[] { "AddTags", "RemoveTags" }, addTags = $"{Tag("Lab")}, {Tag("esx")}", removeTags = Tag("PROD") });
            Assert.Equal(HttpStatusCode.OK, bulk.StatusCode);
            Assert.Equal([Tag("ESX"), Tag("Lab")], (await client.GetFromJsonAsync<TargetRow>($"/api/admin/targets/{dc}"))!.Tags);
            Assert.Equal([Tag("ESX"), Tag("Lab")], (await client.GetFromJsonAsync<TargetRow>($"/api/admin/targets/{esx}"))!.Tags);
            Assert.Equal([Tag("ESX"), Tag("Lab")], (await client.GetFromJsonAsync<TargetRow>($"/api/admin/targets/{none}"))!.Tags);
            bulk = await client.PostAsJsonAsync("/api/admin/access-groups/bulk-edit", new { keys = new[] { groupKey }, fields = new[] { "RemoveTags" }, removeTags = Tag("Admins") });
            Assert.Equal(HttpStatusCode.OK, bulk.StatusCode);
            Assert.Equal([Tag("prod")], (await client.GetFromJsonAsync<GroupRow>($"/api/admin/access-groups/{groupKey}"))!.Tags);

            // What can't be a tag is refused.
            var bad = await client.PostAsJsonAsync("/api/admin/targets/bulk-edit", new { keys = new[] { dc }, fields = new[] { "AddTags" }, addTags = new string('x', 51) });
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
            bad = await client.PutAsJsonAsync($"/api/admin/targets/{dc}", new { targetTypeKey = server, targetName = $"TagTest_{tag}_dc", riskScore = 100, tags = new[] { "a,b" }, identifiers = Array.Empty<object>() });
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        }
        finally
        {
            foreach (var key in targetKeys) await client.DeleteAsync($"/api/admin/targets/{key}");
            foreach (var key in groupKeys) await client.DeleteAsync($"/api/admin/access-groups/{key}");
        }

        // Deleting them took their tags with them (cascade); nothing lists them as in use.
        Assert.DoesNotContain((await client.GetFromJsonAsync<List<TagUse>>("/api/admin/targets/tags"))!, u => u.TagName.EndsWith(tag));
    }
}
