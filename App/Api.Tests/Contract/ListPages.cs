using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// Reads every page of a paged list endpoint. The local test database keeps what earlier runs left behind (many tests
/// revoke their Risk Exceptions rather than delete them), so one page of <see cref="PagingParams.MaxPageSize"/> rows
/// doesn't always hold the rows a test is looking for.
/// </summary>
internal static class ListPages
{
    public static async Task<JsonArray> GetAllAsync(HttpClient client, string url)
    {
        var all = new JsonArray();
        var separator = url.Contains('?') ? '&' : '?';
        for (var page = 1; ; page++)
        {
            var rows = (await client.GetFromJsonAsync<JsonArray>($"{url}{separator}page={page}&pageSize={PagingParams.MaxPageSize}"))!;
            var count = rows.Count;
            foreach (var row in rows.ToList())
            {
                rows.Remove(row);
                all.Add(row);
            }
            if (count < PagingParams.MaxPageSize)
                return all;
        }
    }
}
