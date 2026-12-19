using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BlueTrack.Api.Tests.Integration;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>D-424: rows that name a Safe carry its key, so the page can link it.</summary>
public class RecordLinkKeysTests : IClassFixture<BlueTrackWebApplicationFactory>
{
    private readonly BlueTrackWebApplicationFactory _factory;

    public RecordLinkKeysTests(BlueTrackWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private HttpClient Admin()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, "TestUser.Admin");
        return client;
    }

    [Theory]
    [InlineData("/api/reports/cpm-health")]
    [InlineData("/api/reports/decom-accounts")]
    public async Task EveryRowNamingASafe_CarriesItsKey(string url)
    {
        var response = await Admin().GetAsync(url);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonNode>();
        var rows = body is JsonArray array ? array : body!["rows"]?.AsArray() ?? body["items"]!.AsArray();
        foreach (var row in rows)
        {
            if (row!["safeName"] is not null) Assert.NotNull(row["safeKey"]);
        }
    }
}
