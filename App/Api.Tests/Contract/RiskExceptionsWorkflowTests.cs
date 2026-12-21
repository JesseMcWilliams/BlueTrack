using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Data.SqlClient;
using BlueTrack.Api.Tests.Integration;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// Layer 3: the create/extend-review/revoke workflow
/// (Design_Risk-Exception-Tracking.md) over real HTTP, plus the
/// exactly-one-of-AccountKey/ApplicationKey validation rule and
/// permission enforcement per action.
/// </summary>
public class RiskExceptionsWorkflowTests : IClassFixture<BlueTrackWebApplicationFactory>, IAsyncLifetime
{
    private readonly BlueTrackWebApplicationFactory _factory;
    private readonly CreatedRiskExceptions _created = new();

    public RiskExceptionsWorkflowTests(BlueTrackWebApplicationFactory factory)
    {
        _factory = factory;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // Deletes what the test created, pass or fail.
    public Task DisposeAsync() => _created.DeleteAsync();

    private HttpClient CreateClientAs(string testUsername)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, testUsername);
        return client;
    }

    /// <summary>
    /// D-121: X-Total-Count carries the unfiltered grand total; the JSON
    /// body shape (a bare array) is unchanged. D-124 Phase 3: the body is
    /// one page (pageSize=500, the largest allowed), so it holds every
    /// exception or a full page of them, and X-Filtered-Count is asserted equal to
    /// X-Total-Count too, since no filter is applied here.
    /// </summary>
    [Fact]
    public async Task GetList_SetsTotalCountHeader_MatchingBodyCountWhenUnfiltered()
    {
        var client = CreateClientAs("TestUser.Viewer");

        var response = await client.GetAsync("/api/risk-exceptions?pageSize=500");

        Assert.True(response.Headers.TryGetValues("X-Total-Count", out var values));
        var exceptions = await response.Content.ReadFromJsonAsync<List<object>>();
        var total = int.Parse(values!.Single());
        // One page: all of them, or a full page when earlier runs left more than a page in the test database.
        Assert.Equal(Math.Min(total, PagingParams.MaxPageSize), exceptions!.Count);

        Assert.True(response.Headers.TryGetValues("X-Filtered-Count", out var filteredValues));
        Assert.Equal(total, int.Parse(filteredValues!.Single()));
    }

    /// <summary>D-124 Phase 3: a status filter that matches nothing narrows X-Filtered-Count to 0 while X-Total-Count stays the unfiltered grand total -- mirroring the equivalent "matches nothing" pattern already established for the Audit Log endpoint (AdminControllersFunctionalTests.AuditLog_GetEvents_SetsTotalCountHeader_IgnoringTheRequestsOwnFilter).</summary>
    [Fact]
    public async Task GetList_StatusFilterMatchingNothing_NarrowsFilteredCount_ButTotalCountStaysUnfiltered()
    {
        var client = CreateClientAs("TestUser.Viewer");

        var unfilteredResponse = await client.GetAsync("/api/risk-exceptions");
        var unfilteredTotal = int.Parse(unfilteredResponse.Headers.GetValues("X-Total-Count").Single());

        var filteredResponse = await client.GetAsync("/api/risk-exceptions?status=this_status_matches_nothing");
        var filteredBody = await filteredResponse.Content.ReadFromJsonAsync<List<object>>();
        var filteredTotal = int.Parse(filteredResponse.Headers.GetValues("X-Total-Count").Single());
        var filteredFilteredCount = int.Parse(filteredResponse.Headers.GetValues("X-Filtered-Count").Single());

        Assert.Empty(filteredBody!);
        Assert.Equal(0, filteredFilteredCount);
        Assert.Equal(unfilteredTotal, filteredTotal);
    }

    [Fact]
    public async Task Create_NeitherAccountNorApplicationSet_ReturnsBadRequest()
    {
        var client = CreateClientAs("TestUser.Approver");

        var response = await client.PostAsJsonAsync("/api/risk-exceptions", new
        {
            justification = "Missing scope",
            reviewDate = DateTime.UtcNow.Date.AddDays(30)
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Create_BothAccountAndApplicationSet_ReturnsBadRequest()
    {
        var accountKey = await TestAccounts.GetAccountKeyAsync("TestAccount03");
        var client = CreateClientAs("TestUser.Approver");

        var response = await client.PostAsJsonAsync("/api/risk-exceptions", new
        {
            accountKey,
            applicationKey = 1,
            justification = "Both scopes set",
            reviewDate = DateTime.UtcNow.Date.AddDays(30)
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Create_AsApprover_SucceedsAndIsRetrievable()
    {
        var accountKey = await TestAccounts.GetAccountKeyAsync("TestAccount03");
        var client = CreateClientAs("TestUser.Approver");

        var createResponse = await client.PostAsJsonAsync("/api/risk-exceptions", new
        {
            accountKey,
            justification = "Contract test exception",
            reviewDate = DateTime.UtcNow.Date.AddDays(30)
        });

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var body = await createResponse.Content.ReadFromJsonAsync<CreatedExceptionResponse>();
        Assert.NotNull(body);
        _created.Add(body!.ExceptionKey);

        var getResponse = await client.GetAsync($"/api/risk-exceptions/{body!.ExceptionKey}");
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
    }

    [Fact]
    public async Task Create_AsAnalystWithoutApproveExceptions_IsForbidden()
    {
        var accountKey = await TestAccounts.GetAccountKeyAsync("TestAccount03");
        var client = CreateClientAs("TestUser.Analyst");

        var response = await client.PostAsJsonAsync("/api/risk-exceptions", new
        {
            accountKey,
            justification = "Should be rejected",
            reviewDate = DateTime.UtcNow.Date.AddDays(30)
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ExtendReview_AsApprover_UpdatesReviewDate()
    {
        var accountKey = await TestAccounts.GetAccountKeyAsync("TestAccount03");
        var client = CreateClientAs("TestUser.Approver");
        var created = await CreateExceptionAsync(client, accountKey);
        var newReviewDate = DateTime.UtcNow.Date.AddDays(120);

        var response = await client.PutAsJsonAsync($"/api/risk-exceptions/{created}/extend-review", new
        {
            newReviewDate
        });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task ExtendReview_AsViewer_IsForbidden()
    {
        var accountKey = await TestAccounts.GetAccountKeyAsync("TestAccount03");
        var approverClient = CreateClientAs("TestUser.Approver");
        var created = await CreateExceptionAsync(approverClient, accountKey);
        var viewerClient = CreateClientAs("TestUser.Viewer");

        var response = await viewerClient.PutAsJsonAsync($"/api/risk-exceptions/{created}/extend-review", new
        {
            newReviewDate = DateTime.UtcNow.Date.AddDays(60)
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ExtendReview_UnknownExceptionKey_ReturnsNotFound()
    {
        var client = CreateClientAs("TestUser.Approver");

        var response = await client.PutAsJsonAsync("/api/risk-exceptions/999999/extend-review", new
        {
            newReviewDate = DateTime.UtcNow.Date.AddDays(60)
        });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Revoke_AsApprover_SetsStatusToRevoked()
    {
        var accountKey = await TestAccounts.GetAccountKeyAsync("TestAccount03");
        var client = CreateClientAs("TestUser.Approver");
        var created = await CreateExceptionAsync(client, accountKey);

        // D-190: a reason is required.
        var noReason = await client.PutAsJsonAsync($"/api/risk-exceptions/{created}/revoke", new { reason = " " });
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);

        var revokeResponse = await client.PutAsJsonAsync($"/api/risk-exceptions/{created}/revoke", new { reason = "Contract test revoke" });
        Assert.Equal(HttpStatusCode.NoContent, revokeResponse.StatusCode);

        var detail = await client.GetFromJsonAsync<RiskExceptionDetailResponse>($"/api/risk-exceptions/{created}");
        Assert.Equal("Revoked", detail!.StatusName);
        Assert.False(string.IsNullOrWhiteSpace(detail.AccountName)); // UI review W3-4: the detail names the account
        Assert.Null(detail.ApplicationName);
        Assert.Equal("Contract test revoke", detail.RevokeReason); // UI review W3-8: who, when and why it was revoked
        Assert.False(string.IsNullOrWhiteSpace(detail.RevokedByName));
        Assert.NotNull(detail.RevokedAt);

        // D-194: a second revoke, or a re-approval, of a no-longer-Active exception is a conflict.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"/api/risk-exceptions/{created}/revoke", new { reason = "Again" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"/api/risk-exceptions/{created}/extend-review", new { newReviewDate = DateTime.UtcNow.Date.AddDays(30) })).StatusCode);
    }

    [Fact]
    public async Task Revoke_AsAnalyst_IsForbidden()
    {
        var accountKey = await TestAccounts.GetAccountKeyAsync("TestAccount03");
        var approverClient = CreateClientAs("TestUser.Approver");
        var created = await CreateExceptionAsync(approverClient, accountKey);
        var analystClient = CreateClientAs("TestUser.Analyst");

        var response = await analystClient.PutAsJsonAsync($"/api/risk-exceptions/{created}/revoke", new { reason = "Not allowed" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task GetList_AsViewer_Succeeds_NoApproveExceptionsNeeded()
    {
        var client = CreateClientAs("TestUser.Viewer");

        var response = await client.GetAsync("/api/risk-exceptions");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetOverdueReview_AsViewer_Succeeds_NoApproveExceptionsNeeded()
    {
        var client = CreateClientAs("TestUser.Viewer");

        var response = await client.GetAsync("/api/risk-exceptions/overdue-review");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetByKey_UnknownKey_ReturnsNotFound()
    {
        var client = CreateClientAs("TestUser.Viewer");

        var response = await client.GetAsync("/api/risk-exceptions/999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetList_Expired_IsTheActiveExceptionsPastTheirReviewDate_AndThoseRejectedAtExpiry()
    {
        // D-384: the filter finds Active exceptions past review, as the Overdue Review worklist does, in the list,
        // its count and the select-all keys. D-427: and those Rejected with reason Expiration.
        var accountKey = await TestAccounts.GetAccountKeyAsync("TestAccount03");
        var client = CreateClientAs("TestUser.Approver");
        var current = await CreateExceptionAsync(client, accountKey);
        var pastReview = await CreateExceptionAsync(client, accountKey);
        var revokedPastReview = await CreateExceptionAsync(client, accountKey);
        var rejectedAtExpiry = await CreateExceptionAsync(client, accountKey);
        await using (var connection = new SqlConnection(TestDatabase.ConnectionString))
        {
            await connection.ExecuteAsync("UPDATE web.risk_exception SET ReviewDate = DATEADD(DAY, -1, CAST(SYSUTCDATETIME() AS DATE)) WHERE ExceptionKey IN @keys",
                new { keys = new[] { pastReview, revokedPastReview } });
            await connection.ExecuteAsync("""
                UPDATE web.risk_exception
                SET ExceptionStatusKey = (SELECT ExceptionStatusKey FROM web.dim_exception_status WHERE StatusName = 'Rejected'), RejectedReason = N'Expiration'
                WHERE ExceptionKey = @key
                """, new { key = rejectedAtExpiry });
        }
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/risk-exceptions/{revokedPastReview}/revoke", new { reason = "D-384 test" })).StatusCode);
        var response = await client.GetAsync("/api/risk-exceptions?status=Expired&pageSize=1");
        var keys = (await ListPages.GetAllAsync(client, "/api/risk-exceptions?status=Expired")).Select(e => e!["exceptionKey"]!.GetValue<int>()).ToList();
        Assert.Contains(pastReview, keys);
        Assert.Contains(rejectedAtExpiry, keys);
        Assert.DoesNotContain(current, keys);
        Assert.DoesNotContain(revokedPastReview, keys);
        Assert.Equal(keys.Count.ToString(), response.Headers.GetValues("X-Filtered-Count").Single());

        var selectAll = await client.GetFromJsonAsync<JsonObject>("/api/risk-exceptions/keys?status=Expired");
        var selected = selectAll!["keys"]!.AsArray().Select(k => k!.GetValue<int>()).ToList();
        Assert.Contains(pastReview, selected);
        Assert.DoesNotContain(current, selected);

        var active = (await ListPages.GetAllAsync(client, "/api/risk-exceptions?status=Active")).Select(e => e!["exceptionKey"]!.GetValue<int>()).ToList();
        Assert.Contains(pastReview, active);   // still Active: what it covers is unchanged
    }

    [Fact]
    public async Task GetList_Overdue_IsExactlyTheOverdueWorklist_AndItsExportMatches()
    {
        // D-421: the Overdue Review worklist reads GET /api/risk-exceptions?status=Overdue: Active and past review,
        // the same set GET /api/risk-exceptions/overdue-review returns, and the export holds the same rows.
        var accountKey = await TestAccounts.GetAccountKeyAsync("TestAccount03");
        var client = CreateClientAs("TestUser.Approver");
        var current = await CreateExceptionAsync(client, accountKey);
        var pastReview = await CreateExceptionAsync(client, accountKey);
        var revokedPastReview = await CreateExceptionAsync(client, accountKey);
        await using (var connection = new SqlConnection(TestDatabase.ConnectionString))
            await connection.ExecuteAsync("UPDATE web.risk_exception SET ReviewDate = DATEADD(DAY, -1, CAST(SYSUTCDATETIME() AS DATE)) WHERE ExceptionKey IN @keys",
                new { keys = new[] { pastReview, revokedPastReview } });
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/risk-exceptions/{revokedPastReview}/revoke", new { reason = "D-421 test" })).StatusCode);

        var keys = (await ListPages.GetAllAsync(client, "/api/risk-exceptions?status=Overdue")).Select(e => e!["exceptionKey"]!.GetValue<int>()).ToList();
        Assert.Contains(pastReview, keys);
        Assert.DoesNotContain(current, keys);
        Assert.DoesNotContain(revokedPastReview, keys);

        var worklist = (await client.GetFromJsonAsync<JsonArray>("/api/risk-exceptions/overdue-review"))!.Select(e => e!["exceptionKey"]!.GetValue<int>()).ToList();
        Assert.Equal(worklist.OrderBy(k => k), keys.OrderBy(k => k));

        var csv = await client.GetStringAsync("/api/risk-exceptions/export?format=csv&status=Overdue");
        var rows = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length - 1;
        Assert.Equal(keys.Count, rows);
    }

    private async Task<int> CreateExceptionAsync(HttpClient client, long accountKey)
    {
        var response = await client.PostAsJsonAsync("/api/risk-exceptions", new
        {
            accountKey,
            justification = "Fixture exception for a dependent test",
            reviewDate = DateTime.UtcNow.Date.AddDays(30)
        });
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<CreatedExceptionResponse>();
        return _created.Add(body!.ExceptionKey);
    }

    private sealed class CreatedExceptionResponse
    {
        public int ExceptionKey { get; set; }
    }

    private sealed class RiskExceptionDetailResponse
    {
        public string StatusName { get; set; } = "";
        public string? AccountName { get; set; }
        public string? ApplicationName { get; set; }
        public string? RevokeReason { get; set; }
        public string? RevokedByName { get; set; }
        public DateTime? RevokedAt { get; set; }
    }
}
