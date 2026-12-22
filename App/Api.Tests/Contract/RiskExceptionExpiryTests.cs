using System.Net;
using System.Net.Http.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using BlueTrack.Api.Data;
using BlueTrack.Api.Notifications;
using BlueTrack.Api.RiskExceptions;
using BlueTrack.Api.Tests.Integration;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// D-427: Risk Exception reminders and what happens at expiry. The rejection at expiry (RiskExceptionExpiryService,
/// run once by the test), the reminder and rejection emails (RiskExceptionRemindersCheck, evaluated by the test, not
/// sent), the settings on Global Application Configuration, and the retired Expired status. Exceptions, accounts and
/// the two users with email addresses are throwaway ones; DisposeAsync puts the settings back. The tests use a
/// 90-day grace period and review dates further back than that, so no other test's exception is old enough to be
/// rejected by the pass.
/// </summary>
public class RiskExceptionExpiryTests : IClassFixture<BlueTrackWebApplicationFactory>, IAsyncLifetime
{
    private readonly BlueTrackWebApplicationFactory _factory;
    private readonly CreatedRiskExceptions _created = new();
    private readonly string _tag = $"ExpiryTest_{Guid.NewGuid():N}"[..22];
    private readonly List<int> _users = [];
    private ExpirySettingsRow? _original;

    public RiskExceptionExpiryTests(BlueTrackWebApplicationFactory factory)
    {
        _factory = factory;
    }

    public async Task InitializeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        _original = await connection.QuerySingleAsync<ExpirySettingsRow>(
            "SELECT ExceptionReminderDays, ExceptionExpiryAction, ExceptionExpiryGraceDays, ExceptionExpiryAccountStatusKey FROM web.app_config");
    }

    public async Task DisposeAsync()
    {
        await using (var connection = new SqlConnection(TestDatabase.ConnectionString))
        {
            await connection.ExecuteAsync("""
                UPDATE web.app_config SET ExceptionReminderDays = @ExceptionReminderDays, ExceptionExpiryAction = @ExceptionExpiryAction,
                    ExceptionExpiryGraceDays = @ExceptionExpiryGraceDays, ExceptionExpiryAccountStatusKey = @ExceptionExpiryAccountStatusKey
                """, _original);
            await _created.DeleteAsync();
            if (_users.Count > 0)
            {
                await connection.ExecuteAsync("""
                    DELETE FROM web.risk_exception_approval WHERE ApprovedBy IN @users;
                    UPDATE web.risk_exception SET RequestedBy = NULL WHERE RequestedBy IN @users;
                    DELETE FROM web.app_user WHERE UserKey IN @users;
                    """, new { users = _users });
            }
        }
    }

    private HttpClient Admin
    {
        get
        {
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, "TestUser.Admin");
            return client;
        }
    }

    [Fact]
    public async Task Script_SetsTheDefaults_AddsTheSystemUser_AndRetiresExpired()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        async Task<string> Default(string column) => await connection.QuerySingleAsync<string>("""
            SELECT dc.definition FROM sys.default_constraints dc
            JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
            WHERE dc.parent_object_id = OBJECT_ID('web.app_config') AND c.name = @column
            """, new { column });
        Assert.Equal("(N'30,7,1')", await Default("ExceptionReminderDays"));
        Assert.Equal("(N'NotifyOnly')", await Default("ExceptionExpiryAction"));
        Assert.Equal("((7))", await Default("ExceptionExpiryGraceDays"));
        Assert.Equal("In Progress", await connection.QuerySingleAsync<string>(
            "SELECT ps.StatusName FROM dbo.dim_progress_status ps WHERE ps.StatusKey = @key", new { key = _original!.ExceptionExpiryAccountStatusKey }));

        Assert.NotNull(await new RiskExceptionExpiryRepository(new TestDbConnectionFactory()).GetSystemUserKeyAsync());
        Assert.Equal(0, await connection.QuerySingleAsync<int>("SELECT COUNT(*) FROM web.dim_exception_status WHERE StatusName = 'Expired'"));
        Assert.Equal(0, await connection.QuerySingleAsync<int>(
            "SELECT COUNT(*) FROM web.dim_notification_type WHERE NotificationTypeName = 'RiskExceptionReminders' AND IsEnabled = 1"));
    }

    [Fact]
    public async Task NotifyOnly_RejectsNothing()
    {
        await SetAsync("NotifyOnly", 90, "In Progress");
        var exceptionKey = await NewExceptionAsync(await NewAccountAsync(), reviewDaysFromToday: -120, link: true);

        Assert.Equal(0, await Service().RunOnceAsync(CancellationToken.None));
        Assert.Equal("Active", await StatusAsync(exceptionKey));
    }

    [Fact]
    public async Task Reject_AfterTheGracePeriod_RejectsAndMovesItsLinkedAccount()
    {
        await SetAsync("Reject", 90, "Blocked");
        var accountKey = await NewAccountAsync();
        var expired = await NewExceptionAsync(accountKey, reviewDaysFromToday: -91, link: true);
        var inGrace = await NewExceptionAsync(await NewAccountAsync(), reviewDaysFromToday: -90, link: true);

        Assert.True(await Service().RunOnceAsync(CancellationToken.None) >= 1);

        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var row = await connection.QuerySingleAsync<(string StatusName, string RejectedReason, string RejectedComment, string RejectedByName)>("""
            SELECT des.StatusName, re.RejectedReason, re.RejectedComment, u.DisplayName
            FROM web.risk_exception re
            JOIN web.dim_exception_status des ON des.ExceptionStatusKey = re.ExceptionStatusKey
            JOIN web.app_user u ON u.UserKey = re.RejectedBy
            WHERE re.ExceptionKey = @expired
            """, new { expired });
        Assert.Equal("Rejected", row.StatusName);
        Assert.Equal("Expiration", row.RejectedReason);
        Assert.Contains("within 90 days", row.RejectedComment);
        Assert.Contains("Blocked", row.RejectedComment);
        Assert.Equal("BlueTrack Risk Exceptions (system)", row.RejectedByName);

        var account = await connection.QuerySingleAsync<(string StatusName, int? ExceptionKey)>("""
            SELECT ps.StatusName, fap.ExceptionKey FROM dbo.fact_account_progress fap
            JOIN dbo.dim_progress_status ps ON ps.StatusKey = fap.CurrentStatusKey WHERE fap.AccountKey = @accountKey
            """, new { accountKey });
        Assert.Equal("Blocked", account.StatusName);
        Assert.Null(account.ExceptionKey);

        Assert.Equal(1, await connection.QuerySingleAsync<int>("""
            SELECT COUNT(*) FROM web.audit_event al JOIN web.dim_audit_event_type et ON et.AuditEventTypeKey = al.AuditEventTypeKey
            WHERE et.EventTypeName = 'ExceptionRejected' AND al.EntityName = 'risk_exception' AND al.EntityKey = @key
            """, new { key = expired.ToString() }));
        Assert.Equal(1, await connection.QuerySingleAsync<int>("""
            SELECT COUNT(*) FROM web.audit_event al JOIN web.dim_audit_event_type et ON et.AuditEventTypeKey = al.AuditEventTypeKey
            WHERE et.EventTypeName = 'FieldEdit' AND al.EntityName = 'fact_account_progress' AND al.EntityKey = @key
            """, new { key = accountKey.ToString() }));

        Assert.Equal("Active", await StatusAsync(inGrace));
    }

    [Fact]
    public async Task Reminders_GoToTheRequesterAndApprovers_OnTheSetDays_AndARejectionIsEmailed()
    {
        await SetAsync("Reject", 7, "In Progress", reminderDays: "30,7,1");
        var requester = await NewUserAsync("requester");
        var approver = await NewUserAsync("approver");
        var due = await NewExceptionAsync(await NewAccountAsync(), reviewDaysFromToday: 7, requestedBy: requester.Key, approvedBy: approver.Key);
        var notDue = await NewExceptionAsync(await NewAccountAsync(), reviewDaysFromToday: 8, requestedBy: requester.Key, approvedBy: approver.Key);
        var rejected = await NewExceptionAsync(await NewAccountAsync(), reviewDaysFromToday: -10, requestedBy: requester.Key, approvedBy: approver.Key);
        await using (var connection = new SqlConnection(TestDatabase.ConnectionString))
            await connection.ExecuteAsync("""
                UPDATE web.risk_exception
                SET ExceptionStatusKey = (SELECT ExceptionStatusKey FROM web.dim_exception_status WHERE StatusName = 'Rejected'),
                    RejectedReason = N'Expiration', RejectedAt = SYSUTCDATETIME(), RejectedComment = N'Test rejection'
                WHERE ExceptionKey = @rejected
                """, new { rejected });

        var results = await Check().EvaluateAsync();

        var mine = results.Where(r => r.Recipients!.Any(e => e == requester.Email || e == approver.Email)).ToList();
        var reminders = mine.Where(r => r.Subject.Contains("due for review soon")).ToList();
        Assert.Equal(2, reminders.Count);
        Assert.Contains(reminders, r => r.Recipients!.Single() == requester.Email);
        Assert.Contains(reminders, r => r.Recipients!.Single() == approver.Email);
        var dueId = await ExceptionIdAsync(due);
        var notDueId = await ExceptionIdAsync(notDue);
        Assert.All(reminders, r => Assert.Contains(dueId, r.Body));
        Assert.All(reminders, r => Assert.DoesNotContain(notDueId, r.Body));
        Assert.All(reminders, r => Assert.Contains("is rejected", r.Body));

        var rejections = mine.Where(r => r.Subject.Contains("rejected at expiry")).ToList();
        Assert.Equal(2, rejections.Count);
        Assert.All(rejections, r => Assert.Contains("Test rejection", r.Body));
    }

    [Fact]
    public async Task Configuration_NormalizesTheReminderDays_AndRefusesBadValues()
    {
        var current = await Admin.GetFromJsonAsync<Dictionary<string, object?>>("/api/admin/configuration");
        Assert.True(current!.ContainsKey("exceptionExpiryAccountStatusOptions"));

        Assert.Equal(HttpStatusCode.NoContent, (await Admin.PutAsJsonAsync("/api/admin/configuration", Body(current, new { exceptionReminderDays = " 7, 30,1, 7" }))).StatusCode);
        var stored = await Admin.GetFromJsonAsync<Dictionary<string, object?>>("/api/admin/configuration");
        Assert.Equal("30,7,1", stored!["exceptionReminderDays"]!.ToString());

        int riskAccepted;
        await using (var connection = new SqlConnection(TestDatabase.ConnectionString))
            riskAccepted = await connection.QuerySingleAsync<int>("SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = 'Risk Accepted / Excluded'");
        foreach (var bad in new object[]
        {
            new { exceptionReminderDays = "30, soon" },
            new { exceptionReminderDays = "400" },
            new { exceptionExpiryAction = "Delete" },
            new { exceptionExpiryGraceDays = 91 },
            new { exceptionExpiryAccountStatusKey = riskAccepted }
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await Admin.PutAsJsonAsync("/api/admin/configuration", Body(current, bad))).StatusCode);
        }
    }

    [Theory]
    [InlineData("30,7,1", "30,7,1")]
    [InlineData(" 1 ; 30 7 30 ", "30,7,1")]
    [InlineData("", "")]
    [InlineData("0", "0")]
    public void ReminderDays_Normalize(string input, string expected)
    {
        Assert.True(ExceptionReminderDays.TryNormalize(input, out var normalized, out _));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("366")]
    [InlineData("7.5")]
    [InlineData("1,2,3,4,5,6,7,8,9,10,11")]
    public void ReminderDays_RefusesBadLists(string input) =>
        Assert.False(ExceptionReminderDays.TryNormalize(input, out _, out _));

    // ---- helpers ----

    private RiskExceptionExpiryService Service() =>
        new(_factory.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<RiskExceptionExpiryService>.Instance);

    /// <summary>The check at 23:59 UTC today, after any daily digest time.</summary>
    private static RiskExceptionRemindersCheck Check()
    {
        var factory = new TestDbConnectionFactory();
        var clock = new NotificationChecksTests.ManualClock(new DateTimeOffset(DateTime.UtcNow.Date.AddHours(23).AddMinutes(59), TimeSpan.Zero));
        return new RiskExceptionRemindersCheck(new NotificationRepository(factory), new RiskExceptionExpiryRepository(factory), new AppConfigRepository(factory), clock, new ApplicationRecipients(factory), new AccountOwners(factory, new NotificationRepository(factory)));
    }

    private static object Body(Dictionary<string, object?> current, object change)
    {
        var body = new Dictionary<string, object?>
        {
            ["idleTimeoutMinutes"] = int.Parse(current["idleTimeoutMinutes"]!.ToString()!),
            ["breadcrumbPosition"] = current["breadcrumbPosition"]!.ToString(),
            ["exceptionIdPattern"] = current["exceptionIdPattern"]!.ToString(),
            ["lockTimeoutMinutes"] = int.Parse(current["lockTimeoutMinutes"]!.ToString()!),
            ["retentionDays"] = current["retentionDays"] is { } r ? int.Parse(r.ToString()!) : null,
            ["logReadEvents"] = bool.Parse(current["logReadEvents"]!.ToString()!),
            ["backupFolder"] = current["backupFolder"]?.ToString(),
            ["enforceRiskExceptionSegregationOfDuties"] = bool.Parse(current["enforceRiskExceptionSegregationOfDuties"]!.ToString()!)
        };
        foreach (var property in change.GetType().GetProperties()) body[property.Name] = property.GetValue(change);
        return body;
    }

    private static async Task SetAsync(string action, int graceDays, string accountStatus, string reminderDays = "")
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("""
            UPDATE web.app_config SET ExceptionExpiryAction = @action, ExceptionExpiryGraceDays = @graceDays, ExceptionReminderDays = @reminderDays,
                ExceptionExpiryAccountStatusKey = (SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = @accountStatus)
            """, new { action, graceDays, accountStatus, reminderDays });
    }

    private async Task<(int Key, string Email)> NewUserAsync(string role)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var email = $"{_tag}-{role}@example.invalid".ToLowerInvariant();
        var key = await connection.QuerySingleAsync<int>("""
            INSERT INTO web.app_user (ProviderKey, ExternalIdentifier, DisplayName, Email)
            OUTPUT inserted.UserKey
            SELECT TOP (1) ProviderKey, @id, @name, @email FROM web.identity_provider_config WHERE ProviderType = 'WindowsIntegrated'
            """, new { id = $"{_tag}-{role}-{Guid.NewGuid():N}", name = $"{_tag} {role}", email });
        _users.Add(key);
        return (key, email);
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

    /// <summary>An Active exception on the account, written directly; with link, the account is Risk Accepted / Excluded with it.</summary>
    private async Task<int> NewExceptionAsync(long accountKey, int reviewDaysFromToday, bool link = false, int? requestedBy = null, int? approvedBy = null)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var key = await connection.QuerySingleAsync<int>("""
            DECLARE @Today DATE = CAST(SYSUTCDATETIME() AS DATE);
            INSERT INTO web.risk_exception (ExceptionID, AccountKey, Justification, ApprovedBy, ApprovedByName, ApprovalDate, ReviewDate, ExceptionStatusKey, RequestedBy)
            OUTPUT inserted.ExceptionKey
            SELECT @id, @accountKey, N'D-427 test', @approvedBy, CASE WHEN @approvedBy IS NULL THEN N'Test approver' END,
                   DATEADD(DAY, -200, @Today), DATEADD(DAY, @days, @Today),
                   (SELECT ExceptionStatusKey FROM web.dim_exception_status WHERE StatusName = 'Active'), @requestedBy
            """, new { id = $"{_tag}-{Guid.NewGuid():N}"[..40], accountKey, approvedBy, requestedBy, days = reviewDaysFromToday });
        if (link)
        {
            await connection.ExecuteAsync("""
                UPDATE dbo.fact_account_progress
                SET CurrentStatusKey = (SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = 'Risk Accepted / Excluded'), ExceptionKey = @key
                WHERE AccountKey = @accountKey
                """, new { key, accountKey });
        }
        return _created.Add(key);
    }

    private static async Task<string> StatusAsync(int exceptionKey)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        return await connection.QuerySingleAsync<string>("""
            SELECT des.StatusName FROM web.risk_exception re JOIN web.dim_exception_status des ON des.ExceptionStatusKey = re.ExceptionStatusKey
            WHERE re.ExceptionKey = @exceptionKey
            """, new { exceptionKey });
    }

    private static async Task<string> ExceptionIdAsync(int exceptionKey)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        return await connection.QuerySingleAsync<string>("SELECT ExceptionID FROM web.risk_exception WHERE ExceptionKey = @exceptionKey", new { exceptionKey });
    }

    private sealed class ExpirySettingsRow
    {
        public string ExceptionReminderDays { get; init; } = "";
        public string ExceptionExpiryAction { get; init; } = "";
        public int ExceptionExpiryGraceDays { get; init; }
        public int? ExceptionExpiryAccountStatusKey { get; init; }
    }
}
