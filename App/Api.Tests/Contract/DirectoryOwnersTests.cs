using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BlueTrack.Api.Data;
using BlueTrack.Api.Owners;
using BlueTrack.Api.Tests.Integration;
using Dapper;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// D-436: owners from the directory -- the picker's endpoints, a picked owner on an account and on an Application, the
/// link kept while the text is unchanged and dropped when it changes, and the background pass that matches owner
/// text and re-reads linked people. The directory is a fake (FakePeopleDirectory); TestAccount02 is put back after.
/// </summary>
public class DirectoryOwnersTests(BlueTrackWebApplicationFactory factory) : IClassFixture<BlueTrackWebApplicationFactory>
{
    private const string Domain = "ct-owners.example.com";

    private static DirectoryPersonFound Person(string sam, string display, bool enabled = true) =>
        new(Domain, sam, $"S-1-5-21-436-{Math.Abs(sam.GetHashCode()) % 100000}-{sam.Length}", $"{sam}@ct-owners.example.com", $"{sam}@mail.example.com", display, enabled);

    private (WebApplicationFactory<Program> App, FakePeopleDirectory Directory) WithDirectory(params DirectoryPersonFound[] people)
    {
        var directory = new FakePeopleDirectory(people, Domain);
        var app = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddScoped<IPeopleDirectory>(_ => directory)));
        return (app, directory);
    }

    private static HttpClient Client(WebApplicationFactory<Program> app, string user)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, user);
        return client;
    }

    [Fact]
    public async Task Search_NeedsAnOwnerPermission_AndTwoCharacters()
    {
        var (app, _) = WithDirectory(Person("ct.alice", "Alice Owner"), Person("ct.bob", "Bob Owner"));
        using var _app = app;
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(app, "TestUser.Viewer").GetAsync("/api/directory/people?search=ali")).StatusCode);

        var admin = Client(app, "TestUser.Admin");
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/directory/people?search=a")).StatusCode);
        var found = (await admin.GetFromJsonAsync<JsonObject>("/api/directory/people?search=ali"))!;
        var person = Assert.Single(found["people"]!.AsArray())!;
        Assert.Equal("Alice Owner", person["displayName"]!.GetValue<string>());
        Assert.Equal("ct.alice@mail.example.com", person["email"]!.GetValue<string>());

        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync("/api/directory/people/select", new { domainName = Domain, samAccountName = "nobody" })).StatusCode);
    }

    [Fact]
    public async Task AccountOwner_PickedKeptDroppedMatchedAndFlagged()
    {
        var alice = Person("ct.alice2", "Alice Account-Owner");
        var (app, directory) = WithDirectory(alice);
        using var _app = app;
        var client = Client(app, "TestUser.Admin");
        var accountKey = await TestAccounts.GetAccountKeyAsync("TestAccount02");
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var original = await connection.QuerySingleAsync<(string? OwnerName, int? OwnerPersonKey)>(
            "SELECT OwnerName, OwnerPersonKey FROM dbo.fact_account_progress WHERE AccountKey = @accountKey", new { accountKey });
        await new AccountProgressLockRepository(new TestDbConnectionFactory()).ForceReleaseAsync(accountKey);
        try
        {
            var picked = (await (await client.PostAsJsonAsync("/api/directory/people/select", new { domainName = Domain, samAccountName = "CT.ALICE2" }))
                .Content.ReadFromJsonAsync<JsonObject>())!;
            var personKey = picked["directoryPersonKey"]!.GetValue<int>();
            Assert.Equal("Active", picked["directoryState"]!.GetValue<string>());

            // Picked: the owner text becomes the person's name.
            Assert.Equal(HttpStatusCode.NoContent, (await SaveOwnerAsync(client, accountKey, "anything", personKey)).StatusCode);
            var detail = (await client.GetFromJsonAsync<JsonObject>($"/api/account-progress/{accountKey}"))!;
            Assert.Equal("Alice Account-Owner", detail["ownerName"]!.GetValue<string>());
            Assert.Equal(personKey, detail["ownerPersonKey"]!.GetValue<int>());
            Assert.Equal("Active", detail["ownerDirectoryState"]!.GetValue<string>());
            Assert.Contains(await ListKeysAsync(client, "Directory"), k => k == accountKey);

            // Saved again with the same text and no key (as bulk edit and imports do): the link stays.
            Assert.Equal(HttpStatusCode.NoContent, (await SaveOwnerAsync(client, accountKey, "alice account-owner ", null)).StatusCode);
            Assert.Equal(personKey, (await client.GetFromJsonAsync<JsonObject>($"/api/account-progress/{accountKey}"))!["ownerPersonKey"]!.GetValue<int>());

            // New text: the link goes; the account is "Not in directory" until a pass matches it.
            Assert.Equal(HttpStatusCode.NoContent, (await SaveOwnerAsync(client, accountKey, "ct.alice2@ct-owners.example.com", null)).StatusCode);
            detail = (await client.GetFromJsonAsync<JsonObject>($"/api/account-progress/{accountKey}"))!;
            Assert.Null(detail["ownerPersonKey"]);
            Assert.Equal("NotInDirectory", detail["ownerDirectoryState"]!.GetValue<string>());
            Assert.Contains(await ListKeysAsync(client, "NotInDirectory"), k => k == accountKey);

            // The background pass matches the UPN to the person.
            var pass = app.Services.GetRequiredService<OwnerDirectoryBackgroundService>();
            await pass.RunPassAsync(refresh: false);
            Assert.Equal(personKey, (await client.GetFromJsonAsync<JsonObject>($"/api/account-progress/{accountKey}"))!["ownerPersonKey"]!.GetValue<int>());

            // Disabled in the directory: still the owner, flagged after the refresh, and listed under Left.
            directory.People[0] = alice with { IsEnabled = false };
            await pass.RunPassAsync(refresh: true);
            Assert.Equal("Disabled", (await client.GetFromJsonAsync<JsonObject>($"/api/account-progress/{accountKey}"))!["ownerDirectoryState"]!.GetValue<string>());
            Assert.Contains(await ListKeysAsync(client, "Left"), k => k == accountKey);

            // Gone from a domain that could be read: NotFound. A domain that fails leaves the person as they were.
            directory.People.Clear();
            directory.FailingDomain = Domain;
            await pass.RunPassAsync(refresh: true);
            Assert.Equal("Disabled", (await client.GetFromJsonAsync<JsonObject>($"/api/account-progress/{accountKey}"))!["ownerDirectoryState"]!.GetValue<string>());
            directory.FailingDomain = null;
            await pass.RunPassAsync(refresh: true);
            Assert.Equal("NotFound", (await client.GetFromJsonAsync<JsonObject>($"/api/account-progress/{accountKey}"))!["ownerDirectoryState"]!.GetValue<string>());
        }
        finally
        {
            await connection.ExecuteAsync("UPDATE dbo.fact_account_progress SET OwnerName = @OwnerName, OwnerPersonKey = @OwnerPersonKey WHERE AccountKey = @accountKey",
                new { original.OwnerName, original.OwnerPersonKey, accountKey });
            await new AccountProgressLockRepository(new TestDbConnectionFactory()).ForceReleaseAsync(accountKey);
        }
    }

    [Fact]
    public async Task ApplicationContacts_PickedFromTheDirectory_TakeTheirNameAndEmail()
    {
        var (app, _) = WithDirectory(Person("ct.owen", "Owen AppOwner"), Person("ct.tess", "Tess Tech"));
        using var _app = app;
        var client = Client(app, "TestUser.Admin");
        int Key(JsonObject o) => o["directoryPersonKey"]!.GetValue<int>();
        var owen = Key((await (await client.PostAsJsonAsync("/api/directory/people/select", new { domainName = Domain, samAccountName = "ct.owen" })).Content.ReadFromJsonAsync<JsonObject>())!);
        var tess = Key((await (await client.PostAsJsonAsync("/api/directory/people/select", new { domainName = Domain, samAccountName = "ct.tess" })).Content.ReadFromJsonAsync<JsonObject>())!);
        var code = $"CTOWN{Guid.NewGuid():N}"[..20];
        var created = await client.PostAsJsonAsync("/api/applications", new
        {
            applicationCode = code, applicationName = $"Owners test {code}", ownerName = "typed", ownerEmail = "typed@example.com",
            ownerPersonKey = owen, technicalName = "Tess (typed)", technicalPersonKey = (int?)null
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var key = (await created.Content.ReadFromJsonAsync<JsonObject>())!["applicationKey"]!.GetValue<int>();
        try
        {
            JsonObject App() => (client.GetFromJsonAsync<JsonArray>("/api/applications/detailed").Result!)
                .Single(a => a!["applicationKey"]!.GetValue<int>() == key)!.AsObject();
            var app1 = App();
            Assert.Equal("Owen AppOwner", app1["ownerName"]!.GetValue<string>());
            Assert.Equal("ct.owen@mail.example.com", app1["ownerEmail"]!.GetValue<string>());
            Assert.Equal("Active", app1["ownerDirectoryState"]!.GetValue<string>());
            Assert.Equal("NotInDirectory", app1["technicalDirectoryState"]!.GetValue<string>());

            // Pick the technical contact; the owner's text is unchanged, so its link stays.
            Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/applications/{key}", new
            {
                applicationCode = code, applicationName = $"Owners test {code}", ownerName = "Owen AppOwner", ownerEmail = "ct.owen@mail.example.com",
                technicalPersonKey = tess
            })).StatusCode);
            var app2 = App();
            Assert.Equal(owen, app2["ownerPersonKey"]!.GetValue<int>());
            Assert.Equal(tess, app2["technicalPersonKey"]!.GetValue<int>());
            Assert.Equal("Tess Tech", app2["technicalName"]!.GetValue<string>());
        }
        finally
        {
            await client.DeleteAsync($"/api/applications/{key}");
        }
    }

    private static async Task<HttpResponseMessage> SaveOwnerAsync(HttpClient client, long accountKey, string ownerName, int? ownerPersonKey)
    {
        var detail = (await client.GetFromJsonAsync<JsonObject>($"/api/account-progress/{accountKey}"))!;
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/account-progress/{accountKey}/lock", null)).StatusCode);
        try
        {
            return await client.PutAsJsonAsync($"/api/account-progress/{accountKey}", new
            {
                currentStageKey = detail["currentStageKey"]!.GetValue<int>(),
                currentStatusKey = detail["currentStatusKey"]!.GetValue<int>(),
                riskLevelKey = detail["riskLevelKey"]?.GetValue<int>(),
                accountTypeKey = detail["accountTypeKey"]?.GetValue<int>(),
                sorKey = detail["sorKey"]?.GetValue<int>(),
                applicationKey = detail["applicationKey"]?.GetValue<int>(),
                businessUnit = detail["businessUnit"]?.GetValue<string>(),
                targetRemediationDate = detail["targetRemediationDate"]?.GetValue<string>(),
                actualCompletionDate = detail["actualCompletionDate"]?.GetValue<string>(),
                notes = detail["notes"]?.GetValue<string>(),
                exceptionKey = detail["exceptionKey"]?.GetValue<int>(),
                ownerName,
                ownerPersonKey
            });
        }
        finally
        {
            await client.DeleteAsync($"/api/account-progress/{accountKey}/lock");
        }
    }

    private static async Task<List<long>> ListKeysAsync(HttpClient client, string ownerState) =>
        (await client.GetFromJsonAsync<JsonArray>($"/api/account-progress?ownerState={ownerState}&pageSize=500"))!
            .Select(a => a!["accountKey"]!.GetValue<long>()).ToList();
}
