using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BlueTrack.Api.Tests.Integration;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>D-414: Admin > Risk Score, Algorithm (moved from Global Application Configuration) and Scores (ManageRiskScoreBands).</summary>
[Collection("DnaImport")]   // changing the algorithm marks every score stale
public class RiskSettingsControllerTests(BlueTrackWebApplicationFactory factory) : IClassFixture<BlueTrackWebApplicationFactory>
{
    private HttpClient Client(string user)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, user);
        return client;
    }

    [Fact]
    public async Task EveryEndpoint_NeedsManageRiskScoreBands()
    {
        var viewer = Client("TestUser.Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/admin/risk-score/algorithm")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync("/api/admin/risk-score/algorithm", new { activeRiskAlgorithm = "CombinedExposure" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/admin/risk-score/item-scores")).StatusCode);
    }

    [Fact]
    public async Task TheAlgorithm_IsValidated_MarksScoresToRecalculate_AndIsAudited_AndTheConfigurationPageNoLongerChangesIt()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var admin = Client("TestUser.Admin");
        var original = (string)JsonNode.Parse(await admin.GetStringAsync("/api/admin/risk-score/algorithm"))!["activeRiskAlgorithm"]!;
        var other = original == "DominantPlusTail" ? "CombinedExposure" : "DominantPlusTail";
        var since = await connection.QuerySingleAsync<DateTime>("SELECT SYSUTCDATETIME()");
        try
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/admin/risk-score/algorithm", new { activeRiskAlgorithm = "Nope" })).StatusCode);

            var same = JsonNode.Parse(await (await admin.PutAsJsonAsync("/api/admin/risk-score/algorithm", new { activeRiskAlgorithm = original })).Content.ReadAsStringAsync())!;
            Assert.False((bool)same["rescore"]!);

            await connection.ExecuteAsync("UPDATE web.account_risk_score SET IsRiskScoreStale = 0");
            var response = await admin.PutAsJsonAsync("/api/admin/risk-score/algorithm", new { activeRiskAlgorithm = other });
            response.EnsureSuccessStatusCode();
            Assert.True((bool)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["rescore"]!);
            Assert.Equal(other, await connection.QuerySingleAsync<string>("SELECT TOP (1) ActiveRiskAlgorithm FROM web.app_config"));
            Assert.Equal(0, await connection.QuerySingleAsync<int>("SELECT COUNT(*) FROM web.account_risk_score WHERE IsRiskScoreStale = 0"));
            Assert.Equal(1, await connection.QuerySingleAsync<int>("""
                SELECT COUNT(*) FROM web.audit_event e JOIN web.dim_audit_event_type t ON t.AuditEventTypeKey = e.AuditEventTypeKey
                JOIN web.audit_field_change c ON c.AuditEventKey = e.AuditEventKey
                WHERE t.EventTypeName = 'FieldEdit' AND e.OccurredAt >= @since AND c.FieldName = 'ActiveRiskAlgorithm' AND c.NewValue = @other
                """, new { since, other }));

            // Global Application Configuration ignores an algorithm sent to it.
            var config = JsonNode.Parse(await admin.GetStringAsync("/api/admin/configuration"))!.AsObject();
            config["activeRiskAlgorithm"] = original;
            (await admin.PutAsJsonAsync("/api/admin/configuration", config)).EnsureSuccessStatusCode();
            Assert.Equal(other, await connection.QuerySingleAsync<string>("SELECT TOP (1) ActiveRiskAlgorithm FROM web.app_config"));
        }
        finally
        {
            await connection.ExecuteAsync("UPDATE web.app_config SET ActiveRiskAlgorithm = @original", new { original });
        }
    }

    [Fact]
    public async Task Scores_ListEveryItemThatSetsABaseScore_HighestFirst_ByKindAndName()
    {
        var token = $"rs{Guid.NewGuid():N}"[..12];
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("""
            INSERT INTO web.dim_target (TargetName, RiskScore, TargetTypeKey) SELECT @token + '-srv', 987, MIN(TargetTypeKey) FROM web.dim_target_type;
            INSERT INTO web.dim_access_group (GroupName, GroupIdentifier, BaseRiskScore) VALUES (@token + '-admins', @token, 990);
            """, new { token });
        try
        {
            var admin = Client("TestUser.Admin");
            var all = JsonNode.Parse(await admin.GetStringAsync($"/api/admin/risk-score/item-scores?search={token}"))!;
            Assert.Equal(2, (int)all["total"]!);
            Assert.Equal([("AccessGroup", $"{token}-admins", 990), ("Target", $"{token}-srv", 987)],
                all["items"]!.AsArray().Select(i => ((string)i!["kind"]!, (string)i["name"]!, (int)i["score"]!)));

            var targets = JsonNode.Parse(await admin.GetStringAsync($"/api/admin/risk-score/item-scores?kind=Target&search={token}"))!;
            Assert.Equal([$"{token}-srv"], targets["items"]!.AsArray().Select(i => (string)i!["name"]!));
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/risk-score/item-scores?kind=Safe")).StatusCode);
        }
        finally
        {
            await connection.ExecuteAsync("""
                DELETE FROM web.dim_access_group WHERE GroupIdentifier = @token;
                DELETE FROM web.dim_target WHERE TargetName = @token + '-srv';
                """, new { token });
        }
    }
}
