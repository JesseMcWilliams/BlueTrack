using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BlueTrack.Api.Models;
using BlueTrack.Api.Tests.Integration;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// D-442: a record's History. An account's shows its own edits (with who, and key values by name), its parts' events
/// (here its risk score), and the nightly snapshot's changes that no edit explains; newest first, paged. The page's
/// permission decides who may read it, and the Audit Log can be narrowed to the record (entityKey).
/// </summary>
public class RecordHistoryTests : IClassFixture<BlueTrackWebApplicationFactory>, IAsyncLifetime
{
    private readonly BlueTrackWebApplicationFactory _factory;
    private long _accountKey;
    private int _stage1, _stage2, _status1, _status2;

    public RecordHistoryTests(BlueTrackWebApplicationFactory factory) => _factory = factory;

    private HttpClient Client(string user)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, user);
        return client;
    }

    // An account of its own, with three nightly snapshots and two audited changes:
    //   3 days ago   stage 1, status 1
    //   2 days ago   stage 1, status 2      <- status changed with no edit: shown as the nightly snapshot
    //   yesterday    an edit moved the stage 1 -> 2 (FieldEdit), and a risk score override (account_risk_score)
    //   today        stage 2, status 2      <- the edit explains the stage change: not shown again
    public async Task InitializeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var stages = (await connection.QueryAsync<int>("SELECT TOP (2) StageKey FROM dbo.dim_blueprint_stage ORDER BY StageOrder")).AsList();
        var statuses = (await connection.QueryAsync<int>("SELECT TOP (2) StatusKey FROM dbo.dim_progress_status ORDER BY StatusKey")).AsList();
        (_stage1, _stage2, _status1, _status2) = (stages[0], stages[1], statuses[0], statuses[1]);

        _accountKey = await connection.QuerySingleAsync<long>(
            "INSERT INTO fact_account (SourceSystemKey, SourceAccountId, AccountName, IsDeleted) OUTPUT inserted.AccountKey VALUES (1, @id, 'ContractTest History Account', 0)",
            new { id = $"ContractTest_{Guid.NewGuid():N}" });
        await connection.ExecuteAsync("""
            DECLARE @today DATE = CAST(GETDATE() AS DATE);
            INSERT INTO dbo.fact_account_progress (AccountKey, CurrentStageKey, CurrentStatusKey) VALUES (@a, @stage2, @status2);
            INSERT INTO dbo.fact_account_progress_history (SnapshotDateKey, AccountKey, StageKey, StatusKey)
            SELECT CONVERT(INT, FORMAT(DATEADD(DAY, -3, @today), 'yyyyMMdd')), @a, @stage1, @status1
            UNION ALL SELECT CONVERT(INT, FORMAT(DATEADD(DAY, -2, @today), 'yyyyMMdd')), @a, @stage1, @status2
            UNION ALL SELECT CONVERT(INT, FORMAT(@today, 'yyyyMMdd')), @a, @stage2, @status2;

            DECLARE @user INT = (SELECT UserKey FROM web.app_user WHERE ExternalIdentifier = 'TestUser.Analyst');
            DECLARE @edit TABLE (k BIGINT);
            INSERT INTO web.audit_event (AuditEventTypeKey, OccurredAt, PerformedByUserKey, EntityName, EntityKey, Detail)
            OUTPUT inserted.AuditEventKey INTO @edit
            SELECT AuditEventTypeKey, DATEADD(DAY, -1, SYSUTCDATETIME()), @user, N'fact_account_progress', CAST(@a AS NVARCHAR(100)), N'History test edit'
            FROM web.dim_audit_event_type WHERE EventTypeName = 'FieldEdit';
            INSERT INTO web.audit_field_change (AuditEventKey, FieldName, OldValue, NewValue)
            SELECT k, N'CurrentStageKey', CAST(@stage1 AS NVARCHAR(20)), CAST(@stage2 AS NVARCHAR(20)) FROM @edit;
            INSERT INTO web.audit_event (AuditEventTypeKey, OccurredAt, PerformedByUserKey, EntityName, EntityKey, Detail)
            SELECT AuditEventTypeKey, DATEADD(HOUR, -1, SYSUTCDATETIME()), @user, N'account_risk_score', CAST(@a AS NVARCHAR(100)), N'History test score'
            FROM web.dim_audit_event_type WHERE EventTypeName = 'FieldEdit';
            """, new { a = _accountKey, stage1 = _stage1, stage2 = _stage2, status1 = _status1, status2 = _status2 });
    }

    public async Task DisposeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("""
            DECLARE @k NVARCHAR(100) = CAST(@a AS NVARCHAR(100));
            DELETE fc FROM web.audit_field_change fc JOIN web.audit_event ae ON ae.AuditEventKey = fc.AuditEventKey
                WHERE ae.EntityKey = @k AND ae.EntityName IN (N'fact_account_progress', N'account_risk_score');
            DELETE FROM web.audit_event WHERE EntityKey = @k AND EntityName IN (N'fact_account_progress', N'account_risk_score');
            DELETE FROM dbo.fact_account_progress_history WHERE AccountKey = @a;
            DELETE FROM dbo.fact_account_progress WHERE AccountKey = @a;
            DELETE FROM fact_account WHERE AccountKey = @a;
            """, new { a = _accountKey });
    }

    private async Task<string> StageNameAsync(int key)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        return await connection.QuerySingleAsync<string>("SELECT StageName FROM dbo.dim_blueprint_stage WHERE StageKey = @key", new { key });
    }

    [Fact]
    public async Task AccountHistory_ShowsEditsPartsAndUnexplainedSnapshotChanges_NewestFirst()
    {
        var response = await Client("TestUser.Viewer").GetAsync($"/api/history/account/{_accountKey}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = (await response.Content.ReadFromJsonAsync<RecordHistoryPage>())!;
        Assert.False(page.HasMore);
        Assert.Equal(["riskScore", "progress", "snapshot"], page.Entries.Select(e => e.Part));

        var edit = page.Entries[1];
        Assert.Equal("FieldEdit", edit.EventType);
        Assert.False(string.IsNullOrEmpty(edit.PerformedBy));
        var change = Assert.Single(edit.Changes);
        Assert.Equal("CurrentStageKey", change.FieldName);
        Assert.Equal(await StageNameAsync(_stage1), change.OldName);
        Assert.Equal(await StageNameAsync(_stage2), change.NewName);

        var snapshot = page.Entries[2];
        Assert.Equal("NightlySnapshot", snapshot.EventType);
        Assert.Null(snapshot.PerformedBy);
        Assert.Null(snapshot.AuditEventKey);
        Assert.Equal(DateTime.Today.AddDays(-2), snapshot.OccurredAt.Date);
        var statusChange = Assert.Single(snapshot.Changes);
        Assert.Equal("CurrentStatusKey", statusChange.FieldName);
        Assert.Equal(_status1.ToString(), statusChange.OldValue);
        Assert.Equal(_status2.ToString(), statusChange.NewValue);
        Assert.NotNull(statusChange.NewName);
    }

    [Fact]
    public async Task AccountHistory_Pages()
    {
        var client = Client("TestUser.Viewer");
        var first = (await client.GetFromJsonAsync<RecordHistoryPage>($"/api/history/account/{_accountKey}?pageSize=2"))!;
        Assert.True(first.HasMore);
        Assert.Equal(2, first.Entries.Count);
        var second = (await client.GetFromJsonAsync<RecordHistoryPage>($"/api/history/account/{_accountKey}?pageSize=2&page=2"))!;
        Assert.False(second.HasMore);
        Assert.Equal("snapshot", Assert.Single(second.Entries).Part);
    }

    [Fact]
    public async Task History_IsRefused_WithoutThePagesPermission_AndForAMissingRecordOrKind()
    {
        var viewer = Client("TestUser.Viewer");
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync("/api/history/account/999999999")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/history/user/{_accountKey}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await viewer.GetAsync($"/api/history/account/{_accountKey}?pageSize=500")).StatusCode);
        // Viewers can't open the Application, Target or Access Group pages.
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/history/application/1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/history/target/1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/history/access-group/1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client("TestUser.DoesNotExist").GetAsync($"/api/history/account/{_accountKey}")).StatusCode);
    }

    [Fact]
    public async Task EveryKind_AnswersForARecordThatExists()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var admin = Client("TestUser.Admin");
        foreach (var (kind, sql) in new[]
        {
            ("safe", "SELECT TOP 1 SafeKey FROM dbo.dim_safe"),
            ("application", "SELECT TOP 1 ApplicationKey FROM web.dim_application"),
            ("target", "SELECT TOP 1 TargetKey FROM web.dim_target"),
            ("access-group", "SELECT TOP 1 AccessGroupKey FROM web.dim_access_group"),
            ("exception", "SELECT TOP 1 ExceptionKey FROM web.risk_exception")
        })
        {
            var key = await connection.QueryFirstOrDefaultAsync<long?>(sql);
            if (key is null) continue;
            var response = await admin.GetAsync($"/api/history/{kind}/{key}");
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{kind} {key}: {response.StatusCode}");
        }
    }

    [Fact]
    public async Task AuditLog_FiltersByEntityKey()
    {
        var rows = (await Client("TestUser.Admin").GetFromJsonAsync<JsonArray>(
            $"/api/audit-log?entityName=fact_account_progress&entityKey={_accountKey}"))!;
        var row = Assert.Single(rows);
        Assert.Equal("History test edit", row!["detail"]!.GetValue<string>());
    }
}
