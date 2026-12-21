using System.Net;
using System.Net.Http.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using BlueTrack.Api.Tests.Integration;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// D-426: Risk Exception approvals over real HTTP: Pending until the number of approvals the exception was requested
/// with (each from a different approver who isn't the requester), reject with a comment, edit until approved (which
/// clears the approvals), resubmit a rejected one when the setting allows, the account set to Risk Accepted / Excluded
/// on the final approval, the approval worklist (status AwaitingMe), and bulk approve and reject.
/// The test database starts with approvals off (Database/Test/07); each test sets what it needs, and DisposeAsync
/// puts both settings back. Accounts are throwaway ones the class creates and deletes.
/// </summary>
public class RiskExceptionApprovalsTests : IClassFixture<BlueTrackWebApplicationFactory>, IAsyncLifetime
{
    private readonly BlueTrackWebApplicationFactory _factory;
    private readonly CreatedRiskExceptions _created = new();
    private readonly string _tag = $"ApprovalTest_{Guid.NewGuid():N}"[..24];

    public RiskExceptionApprovalsTests(BlueTrackWebApplicationFactory factory)
    {
        _factory = factory;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await SetSettingsAsync(0, false);
        await _created.DeleteAsync();
    }

    private HttpClient As(string testUsername)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, testUsername);
        return client;
    }

    private HttpClient Analyst => As("TestUser.Analyst");
    private HttpClient Approver => As("TestUser.Approver");
    private HttpClient Admin => As("TestUser.Admin");

    [Fact]
    public async Task Script_DefaultsApprovalsRequiredToOne()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var definition = await connection.QuerySingleAsync<string>("""
            SELECT dc.definition FROM sys.default_constraints dc
            JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
            WHERE dc.parent_object_id = OBJECT_ID('web.app_config') AND c.name = 'ExceptionApprovalsRequired'
            """);
        Assert.Equal("((1))", definition);
    }

    [Fact]
    public async Task Request_WithOneApprovalRequired_IsPendingUntilAnotherApproverApproves()
    {
        await SetSettingsAsync(1, false);
        var accountKey = await NewAccountAsync();

        var created = await CreateAsync(Analyst, accountKey);
        Assert.Equal("Pending", created.StatusName);
        Assert.Equal(1, created.ApprovalsRequired);

        var pending = await GetAsync(Analyst, created.ExceptionKey);
        Assert.Equal("Pending", pending.StatusName);
        Assert.Null(pending.ApprovalDate);
        Assert.Equal("TestUser.Analyst", pending.RequestedByName);
        Assert.False(pending.CanApprove);
        Assert.True(pending.CanEdit);

        // The requester has no ApproveExceptions: the policy refuses.
        Assert.Equal(HttpStatusCode.Forbidden, (await Analyst.PostAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}/approve", new { })).StatusCode);

        Assert.True((await GetAsync(Approver, created.ExceptionKey)).CanApprove);
        var approve = await Approver.PostAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}/approve", new { comment = "Looks right" });
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        var result = await approve.Content.ReadFromJsonAsync<ApprovalResult>();
        Assert.Equal("Active", result!.StatusName);
        Assert.Null(result.AppliedToAccount);   // not asked for from the account's page

        var active = await GetAsync(Approver, created.ExceptionKey);
        Assert.Equal("Active", active.StatusName);
        Assert.Equal("TestUser.Approver", active.ApprovedByName);
        Assert.Equal(DateTime.UtcNow.Date, active.ApprovalDate);
        var approval = Assert.Single(active.Approvals);
        Assert.Equal("Looks right", approval.Comment);
    }

    [Fact]
    public async Task Approve_ByTheRequester_IsRefused_AndAnotherApproverCanApprove()
    {
        await SetSettingsAsync(1, false);
        var created = await CreateAsync(Approver, await NewAccountAsync());

        var own = await Approver.PostAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}/approve", new { });
        Assert.Equal(HttpStatusCode.Conflict, own.StatusCode);
        Assert.Contains("someone else", await own.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, (await Admin.PostAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}/approve", new { })).StatusCode);
        Assert.Equal("Active", (await GetAsync(Admin, created.ExceptionKey)).StatusName);
    }

    [Fact]
    public async Task TwoApprovalsRequired_EachFromADifferentApprover()
    {
        await SetSettingsAsync(2, false);
        var created = await CreateAsync(Analyst, await NewAccountAsync());

        var first = await (await Approver.PostAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}/approve", new { })).Content.ReadFromJsonAsync<ApprovalResult>();
        Assert.Equal("Pending", first!.StatusName);
        Assert.Equal(1, first.ApprovalCount);
        Assert.Equal(2, first.ApprovalsRequired);

        Assert.Equal(HttpStatusCode.Conflict, (await Approver.PostAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}/approve", new { })).StatusCode);

        var second = await (await Admin.PostAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}/approve", new { })).Content.ReadFromJsonAsync<ApprovalResult>();
        Assert.Equal("Active", second!.StatusName);
        Assert.Equal(2, (await GetAsync(Admin, created.ExceptionKey)).Approvals.Count);
    }

    [Fact]
    public async Task ApprovalsRequired_IsTakenWhenRequested_NotFromTheCurrentSetting()
    {
        await SetSettingsAsync(2, false);
        var created = await CreateAsync(Analyst, await NewAccountAsync());
        await SetSettingsAsync(1, false);

        var result = await (await Approver.PostAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}/approve", new { })).Content.ReadFromJsonAsync<ApprovalResult>();

        Assert.Equal("Pending", result!.StatusName);
        Assert.Equal(2, result.ApprovalsRequired);
    }

    [Fact]
    public async Task Reject_NeedsAComment_ThenIsFinal()
    {
        await SetSettingsAsync(1, false);
        var created = await CreateAsync(Analyst, await NewAccountAsync());

        Assert.Equal(HttpStatusCode.BadRequest, (await Approver.PostAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}/reject", new { comment = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Approver.PostAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}/reject", new { comment = "No ticket" })).StatusCode);

        var rejected = await GetAsync(Analyst, created.ExceptionKey);
        Assert.Equal("Rejected", rejected.StatusName);
        Assert.Equal("Rejected by approver", rejected.RejectedReason);
        Assert.Equal("No ticket", rejected.RejectedComment);
        Assert.Equal("TestUser.Approver", rejected.RejectedByName);
        Assert.False(rejected.CanEdit);   // resubmitting is off

        Assert.Equal(HttpStatusCode.Conflict, (await Admin.PostAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}/approve", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Analyst.PutAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}", EditBody("Second try"))).StatusCode);
        Assert.Equal(1, await CountAuditAsync(created.ExceptionKey, "ExceptionRejected"));
    }

    [Fact]
    public async Task Edit_ClearsTheApprovals_AndIsAudited()
    {
        await SetSettingsAsync(2, false);
        var created = await CreateAsync(Analyst, await NewAccountAsync());
        await Approver.PostAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}/approve", new { });

        var edit = await Analyst.PutAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}", EditBody("Corrected justification"));

        Assert.Equal(HttpStatusCode.NoContent, edit.StatusCode);
        var after = await GetAsync(Analyst, created.ExceptionKey);
        Assert.Equal("Pending", after.StatusName);
        Assert.Equal("Corrected justification", after.Justification);
        Assert.Empty(after.Approvals);
        Assert.Equal(1, await CountAuditAsync(created.ExceptionKey, "ExceptionEdited"));
        // The approver whose approval was cleared can approve again.
        Assert.True((await GetAsync(Approver, created.ExceptionKey)).CanApprove);
    }

    [Fact]
    public async Task Edit_BySomeoneOtherThanTheRequesterOrAnApprover_IsForbidden_AndAnActiveOneCantBeEdited()
    {
        await SetSettingsAsync(1, false);
        var created = await CreateAsync(Analyst, await NewAccountAsync());

        Assert.Equal(HttpStatusCode.Forbidden, (await As("TestUser.Viewer").PutAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}", EditBody("x"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Approver.PutAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}", EditBody("By an approver"))).StatusCode);

        await Approver.PostAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}/approve", new { });
        Assert.Equal(HttpStatusCode.Conflict, (await Analyst.PutAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}", EditBody("Too late"))).StatusCode);
    }

    [Fact]
    public async Task Rejected_CanBeResubmitted_WhenTheSettingAllows()
    {
        await SetSettingsAsync(1, true);
        var created = await CreateAsync(Analyst, await NewAccountAsync());
        await Approver.PostAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}/reject", new { comment = "Add the ticket" });
        Assert.True((await GetAsync(Analyst, created.ExceptionKey)).CanEdit);

        Assert.Equal(HttpStatusCode.NoContent, (await Analyst.PutAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}", EditBody("With the ticket", "CHG-1"))).StatusCode);

        var resubmitted = await GetAsync(Analyst, created.ExceptionKey);
        Assert.Equal("Pending", resubmitted.StatusName);
        Assert.Null(resubmitted.RejectedReason);
        Assert.Equal("CHG-1", resubmitted.ExternalTicketReference);
        Assert.Equal(HttpStatusCode.OK, (await Approver.PostAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}/approve", new { })).StatusCode);
    }

    [Fact]
    public async Task ZeroApprovals_OnlyAnApproverCreates_AndItIsActiveAtOnce()
    {
        await SetSettingsAsync(0, false);
        var accountKey = await NewAccountAsync();

        var refused = await Analyst.PostAsJsonAsync("/api/risk-exceptions", CreateBody(accountKey));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("Approvals are turned off", await refused.Content.ReadAsStringAsync());

        var created = await CreateAsync(Approver, accountKey);
        Assert.Equal("Active", created.StatusName);
        Assert.Equal(1, await CountAuditAsync(created.ExceptionKey, "ExceptionApproved"));
    }

    [Fact]
    public async Task FinalApproval_SetsTheAccountItWasAskedForFrom_AsTheRequester()
    {
        await SetSettingsAsync(1, false);
        var accountKey = await NewAccountAsync();
        var created = await CreateAsync(Analyst, accountKey, applyToAccount: true);
        Assert.Null((await AccountAsync(accountKey)).ExceptionKey);

        var result = await (await Approver.PostAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}/approve", new { })).Content.ReadFromJsonAsync<ApprovalResult>();

        Assert.True(result!.AppliedToAccount);
        var account = await AccountAsync(accountKey);
        Assert.Equal(created.ExceptionKey, account.ExceptionKey);
        Assert.Equal(await StatusKeyAsync("Risk Accepted / Excluded"), account.CurrentStatusKey);
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var performedBy = await connection.QuerySingleAsync<string>("""
            SELECT TOP (1) u.ExternalIdentifier FROM web.audit_event ae
            JOIN web.dim_audit_event_type t ON t.AuditEventTypeKey = ae.AuditEventTypeKey AND t.EventTypeName = 'FieldEdit'
            JOIN web.app_user u ON u.UserKey = ae.PerformedByUserKey
            WHERE ae.EntityName = 'fact_account_progress' AND ae.EntityKey = @key ORDER BY ae.AuditEventKey DESC
            """, new { key = accountKey.ToString() });
        Assert.Equal("TestUser.Analyst", performedBy);
    }

    [Fact]
    public async Task FinalApproval_WhileSomeoneElseEditsTheAccount_LeavesItForApplyToAccount()
    {
        await SetSettingsAsync(1, false);
        var accountKey = await NewAccountAsync();
        var created = await CreateAsync(Analyst, accountKey, applyToAccount: true);
        Assert.Equal(HttpStatusCode.OK, (await Admin.PostAsync($"/api/account-progress/{accountKey}/lock", null)).StatusCode);

        var result = await (await Approver.PostAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}/approve", new { })).Content.ReadFromJsonAsync<ApprovalResult>();

        Assert.Equal("Active", result!.StatusName);
        Assert.False(result.AppliedToAccount);
        Assert.Contains("being edited", result.ApplyError);
        Assert.Null((await AccountAsync(accountKey)).ExceptionKey);
        Assert.True((await GetAsync(Analyst, created.ExceptionKey)).CanApplyToAccount);

        await Admin.DeleteAsync($"/api/account-progress/{accountKey}/lock");
        Assert.Equal(HttpStatusCode.NoContent, (await Analyst.PostAsync($"/api/risk-exceptions/{created.ExceptionKey}/apply-to-account", null)).StatusCode);
        Assert.Equal(created.ExceptionKey, (await AccountAsync(accountKey)).ExceptionKey);
        Assert.False((await GetAsync(Analyst, created.ExceptionKey)).CanApplyToAccount);
    }

    [Fact]
    public async Task APendingException_CantBeLinkedOnTheAccountPage()
    {
        await SetSettingsAsync(1, false);
        var accountKey = await NewAccountAsync();
        var created = await CreateAsync(Analyst, accountKey);
        var account = await AccountAsync(accountKey);
        await Analyst.PostAsync($"/api/account-progress/{accountKey}/lock", null);
        try
        {
            var response = await Analyst.PutAsJsonAsync($"/api/account-progress/{accountKey}", new
            {
                currentStageKey = account.CurrentStageKey,
                currentStatusKey = await StatusKeyAsync("Risk Accepted / Excluded"),
                exceptionKey = created.ExceptionKey
            });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        finally
        {
            await Analyst.DeleteAsync($"/api/account-progress/{accountKey}/lock");
        }
    }

    [Fact]
    public async Task AwaitingMe_ListsWhatTheSignedInUserCanStillApprove()
    {
        await SetSettingsAsync(2, false);
        var created = await CreateAsync(Analyst, await NewAccountAsync());

        Assert.Contains(created.ExceptionKey, await AwaitingAsync(Approver));
        Assert.DoesNotContain(created.ExceptionKey, await AwaitingAsync(Analyst));   // its requester

        await Approver.PostAsJsonAsync($"/api/risk-exceptions/{created.ExceptionKey}/approve", new { });

        Assert.DoesNotContain(created.ExceptionKey, await AwaitingAsync(Approver));
        Assert.Contains(created.ExceptionKey, await AwaitingAsync(Admin));
    }

    [Fact]
    public async Task BulkApprove_ApprovesThePendingOnes_AndSkipsTheRest()
    {
        await SetSettingsAsync(1, false);
        var accountKey = await NewAccountAsync();
        var first = await CreateAsync(Analyst, accountKey);
        var second = await CreateAsync(Analyst, accountKey);
        var own = await CreateAsync(Approver, accountKey);

        var response = await Approver.PostAsJsonAsync("/api/risk-exceptions/bulk-approve", new { keys = new[] { first.ExceptionKey, second.ExceptionKey, own.ExceptionKey } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<BulkResult>();
        Assert.Equal(2, result!.Changed);
        Assert.Equal(own.ExceptionKey, Assert.Single(result.Skipped).Key);
        Assert.Equal("Active", (await GetAsync(Approver, first.ExceptionKey)).StatusName);
        Assert.Equal("Pending", (await GetAsync(Approver, own.ExceptionKey)).StatusName);
    }

    [Fact]
    public async Task BulkReject_NeedsAComment()
    {
        await SetSettingsAsync(1, false);
        var created = await CreateAsync(Analyst, await NewAccountAsync());

        Assert.Equal(HttpStatusCode.BadRequest, (await Approver.PostAsJsonAsync("/api/risk-exceptions/bulk-reject", new { keys = new[] { created.ExceptionKey } })).StatusCode);
        var response = await Approver.PostAsJsonAsync("/api/risk-exceptions/bulk-reject", new { keys = new[] { created.ExceptionKey }, comment = "Out of scope" });

        Assert.Equal(1, (await response.Content.ReadFromJsonAsync<BulkResult>())!.Changed);
        Assert.Equal("Rejected", (await GetAsync(Approver, created.ExceptionKey)).StatusName);
    }

    [Fact]
    public async Task Configuration_SavesTheApprovalSettings_AndRefusesMoreThanThree()
    {
        var current = await Admin.GetFromJsonAsync<Dictionary<string, object?>>("/api/admin/configuration");
        Assert.True(current!.ContainsKey("exceptionApprovalsRequired"));

        var refused = await Admin.PutAsJsonAsync("/api/admin/configuration", ConfigBody(current, 4, false));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await Admin.PutAsJsonAsync("/api/admin/configuration", ConfigBody(current, 3, true))).StatusCode);
        var settings = await Analyst.GetFromJsonAsync<Settings>("/api/risk-exceptions/approval-settings");
        Assert.Equal(3, settings!.ApprovalsRequired);
        Assert.True(settings.RejectedCanResubmit);
    }

    // ---- helpers ----

    private static object ConfigBody(Dictionary<string, object?> current, int approvals, bool resubmit) => new
    {
        idleTimeoutMinutes = int.Parse(current["idleTimeoutMinutes"]!.ToString()!),
        breadcrumbPosition = current["breadcrumbPosition"]!.ToString(),
        exceptionIdPattern = current["exceptionIdPattern"]!.ToString(),
        lockTimeoutMinutes = int.Parse(current["lockTimeoutMinutes"]!.ToString()!),
        retentionDays = current["retentionDays"] is { } r ? int.Parse(r.ToString()!) : (int?)null,
        logReadEvents = bool.Parse(current["logReadEvents"]!.ToString()!),
        backupFolder = current["backupFolder"]?.ToString(),
        enforceRiskExceptionSegregationOfDuties = bool.Parse(current["enforceRiskExceptionSegregationOfDuties"]!.ToString()!),
        exceptionApprovalsRequired = approvals,
        rejectedExceptionsCanResubmit = resubmit
    };

    private static async Task SetSettingsAsync(int approvals, bool resubmit)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("UPDATE web.app_config SET ExceptionApprovalsRequired = @approvals, RejectedExceptionsCanResubmit = @resubmit",
            new { approvals, resubmit });
    }

    private async Task<long> NewAccountAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var key = await connection.QuerySingleAsync<long>("""
            INSERT INTO dbo.fact_account (SourceSystemKey, SourceAccountId, AccountName, UserName, SafeKey, IsDeleted)
            OUTPUT inserted.AccountKey VALUES (1, @id, @name, @name, 1, 0)
            """, new { id = $"{_tag}_{Guid.NewGuid():N}", name = $"{_tag}-account" });
        await connection.ExecuteAsync("""
            INSERT INTO dbo.fact_account_progress (AccountKey, CurrentStageKey, CurrentStatusKey)
            SELECT @key, (SELECT TOP (1) StageKey FROM dbo.dim_blueprint_stage ORDER BY StageOrder),
                   (SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = 'In Progress')
            """, new { key });
        return _created.AddAccount(key);
    }

    private static object CreateBody(long accountKey, bool applyToAccount = false) => new
    {
        accountKey,
        justification = "Approval contract test",
        reviewDate = DateTime.UtcNow.Date.AddDays(30),
        applyToAccount
    };

    private static object EditBody(string justification, string? ticket = null) => new
    {
        justification,
        reviewDate = DateTime.UtcNow.Date.AddDays(45),
        externalTicketReference = ticket
    };

    private async Task<Created> CreateAsync(HttpClient client, long accountKey, bool applyToAccount = false)
    {
        var response = await client.PostAsJsonAsync("/api/risk-exceptions", CreateBody(accountKey, applyToAccount));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<Created>())!;
        _created.Add(created.ExceptionKey);
        return created;
    }

    private static async Task<Detail> GetAsync(HttpClient client, int exceptionKey) =>
        (await client.GetFromJsonAsync<Detail>($"/api/risk-exceptions/{exceptionKey}"))!;

    private async Task<Account> AccountAsync(long accountKey) =>
        (await Admin.GetFromJsonAsync<Account>($"/api/account-progress/{accountKey}"))!;

    private static async Task<List<int>> AwaitingAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<Summary>>("/api/risk-exceptions?status=AwaitingMe&pageSize=500"))!.Select(s => s.ExceptionKey).ToList();

    private static async Task<int> StatusKeyAsync(string statusName)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        return await connection.QuerySingleAsync<int>("SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = @statusName", new { statusName });
    }

    private static async Task<int> CountAuditAsync(int exceptionKey, string eventType)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        return await connection.QuerySingleAsync<int>("""
            SELECT COUNT(*) FROM web.audit_event ae
            JOIN web.dim_audit_event_type t ON t.AuditEventTypeKey = ae.AuditEventTypeKey AND t.EventTypeName = @eventType
            WHERE ae.EntityName = 'risk_exception' AND ae.EntityKey = @key
            """, new { eventType, key = exceptionKey.ToString() });
    }

    private sealed class Created
    {
        public int ExceptionKey { get; set; }
        public string StatusName { get; set; } = "";
        public int ApprovalsRequired { get; set; }
    }

    private sealed class Detail
    {
        public string StatusName { get; set; } = "";
        public string Justification { get; set; } = "";
        public string? ExternalTicketReference { get; set; }
        public string? ApprovedByName { get; set; }
        public DateTime? ApprovalDate { get; set; }
        public string? RequestedByName { get; set; }
        public string? RejectedByName { get; set; }
        public string? RejectedReason { get; set; }
        public string? RejectedComment { get; set; }
        public List<ApprovalRow> Approvals { get; set; } = [];
        public bool CanApprove { get; set; }
        public bool CanEdit { get; set; }
        public bool CanApplyToAccount { get; set; }
    }

    private sealed class ApprovalRow
    {
        public string? Comment { get; set; }
    }

    private sealed class ApprovalResult
    {
        public string StatusName { get; set; } = "";
        public int ApprovalCount { get; set; }
        public int ApprovalsRequired { get; set; }
        public bool? AppliedToAccount { get; set; }
        public string? ApplyError { get; set; }
    }

    private sealed class Summary
    {
        public int ExceptionKey { get; set; }
    }

    private sealed class Account
    {
        public int CurrentStageKey { get; set; }
        public int CurrentStatusKey { get; set; }
        public int? ExceptionKey { get; set; }
    }

    private sealed class BulkResult
    {
        public int Changed { get; set; }
        public List<BulkSkipped> Skipped { get; set; } = [];
    }

    private sealed class BulkSkipped
    {
        public int Key { get; set; }
    }

    private sealed class Settings
    {
        public int ApprovalsRequired { get; set; }
        public bool RejectedCanResubmit { get; set; }
    }
}
