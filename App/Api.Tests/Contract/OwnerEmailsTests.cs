using System.Net;
using System.Net.Http.Json;
using BlueTrack.Api.Data;
using BlueTrack.Api.Models;
using BlueTrack.Api.Notifications;
using BlueTrack.Api.Tests.Integration;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// D-437: owner emails. Each account type's "Email account owners" switch (off by default) adds an email to each
/// account's owner, a directory person who is Active, listing only their accounts; an owner who left gets none. The
/// Application emails go to the owner, the technical contact or both, skipping a contact who left. The checks are
/// evaluated directly at 23:59 UTC today, after any daily digest time.
/// </summary>
public class OwnerEmailsTests : IClassFixture<BlueTrackWebApplicationFactory>, IAsyncLifetime
{
    private readonly BlueTrackWebApplicationFactory _factory;
    private readonly string _tag = $"oe{Guid.NewGuid():N}"[..12];
    private readonly CreatedRiskExceptions _created = new();
    private readonly List<int> _people = [];
    private NotificationSchedule? _originalSchedule;
    private string? _originalReminderDays;

    public OwnerEmailsTests(BlueTrackWebApplicationFactory factory) => _factory = factory;

    public async Task InitializeAsync()
    {
        _originalSchedule = await new NotificationRepository(new TestDbConnectionFactory()).GetScheduleAsync();
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        _originalReminderDays = await connection.QuerySingleAsync<string>("SELECT ExceptionReminderDays FROM web.app_config");
    }

    public async Task DisposeAsync()
    {
        if (_originalSchedule is not null) await new NotificationRepository(new TestDbConnectionFactory()).SaveScheduleAsync(_originalSchedule, null);
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("UPDATE web.app_config SET ExceptionReminderDays = @_originalReminderDays", new { _originalReminderDays });
        await connection.ExecuteAsync("UPDATE web.dim_notification_type SET EmailAccountOwners = 0");
        await _created.DeleteAsync();
        await connection.ExecuteAsync("DELETE FROM web.directory_person WHERE DirectoryPersonKey IN @_people", new { _people = _people.DefaultIfEmpty(-1) });
    }

    private static TestDbConnectionFactory Db => new();
    private static NotificationChecksTests.ManualClock Clock => new(new DateTimeOffset(DateTime.UtcNow.Date.AddHours(23).AddMinutes(59), TimeSpan.Zero));
    private static AccountOwners Owners => new(Db, new NotificationRepository(Db));

    private static async Task SetOwnersAsync(string typeName, bool on)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("UPDATE web.dim_notification_type SET EmailAccountOwners = @on WHERE NotificationTypeName = @typeName", new { on, typeName });
    }

    private async Task<(int Key, string Email)> NewPersonAsync(string name, string state = "Active")
    {
        var email = $"{_tag}-{name}@example.invalid".ToLowerInvariant();
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var key = await connection.QuerySingleAsync<int>("""
            INSERT INTO web.directory_person (DirectoryType, ExternalId, DomainName, SamAccountName, UserPrincipalName, Email, DisplayName, DirectoryState)
            OUTPUT inserted.DirectoryPersonKey VALUES (N'AD', @sid, N'test.example', @sam, @email, @email, @display, @state)
            """, new { sid = $"S-1-5-21-{Guid.NewGuid():N}", sam = $"{_tag}{name}", email, display = $"{_tag} {name}", state });
        _people.Add(key);
        return (key, email);
    }

    /// <summary>A throwaway account with a progress record, owned by the person (if any).</summary>
    private async Task<(long Key, string Name)> NewAccountAsync(int? ownerPersonKey, string? targetDate = null)
    {
        var name = $"{_tag}-acct-{Guid.NewGuid():N}"[..30];
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var key = await connection.QuerySingleAsync<long>("""
            INSERT INTO dbo.fact_account (SourceSystemKey, SourceAccountId, AccountName, UserName, SafeKey, IsDeleted)
            OUTPUT inserted.AccountKey VALUES (1, @name, @name, @name, 1, 0)
            """, new { name });
        await connection.ExecuteAsync("""
            INSERT INTO dbo.fact_account_progress (AccountKey, CurrentStageKey, CurrentStatusKey, OwnerName, OwnerPersonKey, TargetRemediationDate)
            SELECT @key, (SELECT TOP (1) StageKey FROM dbo.dim_blueprint_stage ORDER BY StageOrder),
                   (SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = 'In Progress'), N'Owner text', @ownerPersonKey, @targetDate
            """, new { key, ownerPersonKey, targetDate });
        _created.AddAccount(key);
        return (key, name);
    }

    private async Task<(int Key, string Id)> NewExceptionAsync(long accountKey, int reviewDaysFromToday)
    {
        var id = $"{_tag}-{Guid.NewGuid():N}"[..30];
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var key = await connection.QuerySingleAsync<int>("""
            DECLARE @Today DATE = CAST(SYSUTCDATETIME() AS DATE);
            INSERT INTO web.risk_exception (ExceptionID, AccountKey, Justification, ApprovedByName, ApprovalDate, ReviewDate, ExceptionStatusKey)
            OUTPUT inserted.ExceptionKey
            SELECT @id, @accountKey, N'D-437 test', N'Test approver', DATEADD(DAY, -200, @Today), DATEADD(DAY, @days, @Today),
                   (SELECT ExceptionStatusKey FROM web.dim_exception_status WHERE StatusName = 'Active')
            """, new { id, accountKey, days = reviewDaysFromToday });
        return (_created.Add(key), id);
    }

    private static RemediationOverdueCheck RemediationCheck() =>
        new(new NotificationRepository(Db), Db, new AppConfigRepository(Db), Clock, new ApplicationRecipients(Db), Owners);

    [Fact]
    public async Task RemediationOverdue_EmailsAnActiveOwnerTheirAccountsOnly_OnlyWithTheSwitchOn()
    {
        var active = await NewPersonAsync("active");
        var left = await NewPersonAsync("left", "Disabled");
        var mine = await NewAccountAsync(active.Key, "2000-01-01");
        var theirs = await NewAccountAsync(left.Key, "2000-01-01");

        Assert.DoesNotContain(await RemediationCheck().EvaluateAsync(), r => r.Recipients?.Contains(active.Email) == true);

        await SetOwnersAsync(RemediationOverdueCheck.TypeName, true);
        var results = await RemediationCheck().EvaluateAsync();
        var email = Assert.Single(results, r => r.Recipients?.Contains(active.Email) == true);
        Assert.Equal([active.Email], email.Recipients);
        Assert.EndsWith("(your accounts)", email.Subject);
        Assert.False(email.GoesToWebhooks);
        Assert.Contains($"Hello {_tag} active", email.Body);
        Assert.Contains(mine.Name, email.Body);
        Assert.DoesNotContain(theirs.Name, email.Body);
        Assert.DoesNotContain(results, r => r.Recipients?.Contains(left.Email) == true);   // Left: flagged, not emailed.
        Assert.Contains("|accountowner:", email.DedupKey);
    }

    [Fact]
    public async Task CpmHealth_EmailsTheOwnerTheirNewlyFailingAccounts()
    {
        var owner = await NewPersonAsync("cpm");
        var account = await NewAccountAsync(owner.Key);
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("UPDATE dbo.fact_account SET CPMStatus = 'Failure', AutoManaged = 1 WHERE AccountKey = @Key; EXEC dbo.usp_Load_CpmHealth;", new { account.Key });
        try
        {
            await SetOwnersAsync(CpmHealthCheck.TypeName, true);
            var check = new CpmHealthCheck(new NotificationRepository(Db), new CpmHealthRepository(Db), new AppConfigRepository(Db), Clock, new ApplicationRecipients(Db), Owners);
            var email = Assert.Single(await check.EvaluateAsync(), r => r.Recipients?.Contains(owner.Email) == true);
            Assert.Contains(account.Name, email.Body);
            Assert.Contains("1 account's CPM status is now failure", email.Subject);
        }
        finally
        {
            await connection.ExecuteAsync("UPDATE dbo.fact_account SET CPMStatus = NULL WHERE AccountKey = @Key; EXEC dbo.usp_Load_CpmHealth;", new { account.Key });
        }
    }

    [Fact]
    public async Task OverdueRiskExceptions_EmailsTheAccountOwner_TheOverdueExceptionsOnTheirAccounts()
    {
        var owner = await NewPersonAsync("exc");
        var left = await NewPersonAsync("excleft", "NotFound");
        var account = await NewAccountAsync(owner.Key);
        var otherAccount = await NewAccountAsync(left.Key);
        var overdue = await NewExceptionAsync(account.Key, -3);
        var notYet = await NewExceptionAsync(account.Key, 10);
        await NewExceptionAsync(otherAccount.Key, -3);

        OverdueRiskExceptionsCheck Check() => new(new NotificationRepository(Db), new RiskExceptionRepository(Db), new AppConfigRepository(Db), Clock, new ApplicationRecipients(Db), Owners);
        Assert.DoesNotContain(await Check().EvaluateAsync(), r => r.Recipients?.Contains(owner.Email) == true);

        await SetOwnersAsync(OverdueRiskExceptionsCheck.TypeName, true);
        var results = await Check().EvaluateAsync();
        var email = Assert.Single(results, r => r.Recipients?.Contains(owner.Email) == true);
        Assert.Equal("BlueTrack: 1 Risk Exception on your accounts needs review", email.Subject);
        Assert.Contains(overdue.Id, email.Body);
        Assert.DoesNotContain(notYet.Id, email.Body);
        Assert.DoesNotContain(results, r => r.Recipients?.Contains(left.Email) == true);
    }

    [Fact]
    public async Task RiskExceptionReminders_RemindTheAccountOwner_AndTellThemOfARejection()
    {
        var owner = await NewPersonAsync("rem");
        var account = await NewAccountAsync(owner.Key);
        var dueSoon = await NewExceptionAsync(account.Key, 7);
        var rejected = await NewExceptionAsync(account.Key, -30);
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("UPDATE web.app_config SET ExceptionReminderDays = N'7'");
        await connection.ExecuteAsync("""
            UPDATE web.risk_exception
            SET ExceptionStatusKey = (SELECT ExceptionStatusKey FROM web.dim_exception_status WHERE StatusName = 'Rejected'),
                RejectedReason = @reason, RejectedAt = SYSUTCDATETIME(), RejectedComment = N'Expired (test)'
            WHERE ExceptionKey = @Key
            """, new { reason = RiskExceptionExpiryRepository.ExpirationReason, rejected.Key });

        RiskExceptionRemindersCheck Check() => new(new NotificationRepository(Db), new RiskExceptionExpiryRepository(Db), new AppConfigRepository(Db), Clock, new ApplicationRecipients(Db), Owners);
        Assert.DoesNotContain(await Check().EvaluateAsync(), r => r.Recipients?.Contains(owner.Email) == true);

        await SetOwnersAsync(RiskExceptionRemindersCheck.TypeName, true);
        var results = (await Check().EvaluateAsync()).Where(r => r.Recipients?.Contains(owner.Email) == true).ToList();
        Assert.Equal(2, results.Count);
        var reminder = Assert.Single(results, r => r.Subject.Contains("due for review soon"));
        Assert.Contains("you own, in BlueTrack, the accounts these Active Risk Exceptions apply to", reminder.Body);
        Assert.Contains(dueSoon.Id, reminder.Body);
        var rejection = Assert.Single(results, r => r.Subject.Contains("rejected at expiry"));
        Assert.Contains(rejected.Id, rejection.Subject);
        Assert.Contains("You own, in BlueTrack, the account this Risk Exception applied to", rejection.Body);
    }

    [Fact]
    public async Task ApplicationEmails_GoToTheChosenContacts_SkippingOneWhoLeft()
    {
        var technical = await NewPersonAsync("tech");
        var ownerLeft = await NewPersonAsync("ownerleft", "Disabled");
        var ownerEmail = $"{_tag}-owner@example.invalid";
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var applicationKey = _created.AddApplication(await connection.QuerySingleAsync<int>("""
            INSERT INTO web.dim_application (ApplicationCode, ApplicationName, OwnerName, OwnerEmail, TechnicalName, TechnicalEmail, TechnicalPersonKey)
            OUTPUT inserted.ApplicationKey VALUES (@tag, @tag + N' App', N'Text Owner', @ownerEmail, N'Tech', @techEmail, @techKey)
            """, new { tag = _tag, ownerEmail, techEmail = technical.Email, techKey = technical.Key }));
        await connection.ExecuteAsync("""
            DECLARE @Today DATE = CAST(SYSUTCDATETIME() AS DATE);
            INSERT INTO web.risk_exception (ExceptionID, ApplicationKey, Justification, ApprovedByName, ApprovalDate, ReviewDate, ExceptionStatusKey)
            SELECT @id, @applicationKey, N'D-437 app', N'Test approver', DATEADD(DAY, -200, @Today), DATEADD(DAY, -2, @Today),
                   (SELECT ExceptionStatusKey FROM web.dim_exception_status WHERE StatusName = 'Active')
            """, new { id = $"{_tag}-app", applicationKey });
        var repository = new RiskExceptionRepository(Db);
        async Task<List<OwnerReviewRow>> RowsAsync(string contacts) =>
            (await repository.GetOwnerReviewsAsync(false, 0, contacts)).Where(r => r.ApplicationName == $"{_tag} App").ToList();

        Assert.Equal([(ownerEmail, "Owner")], (await RowsAsync("Owner")).Select(r => (r.OwnerEmail, r.ContactRole)));
        Assert.Equal([(technical.Email, "Technical")], (await RowsAsync("Technical")).Select(r => (r.OwnerEmail, r.ContactRole)));
        Assert.Equal(2, (await RowsAsync("Both")).Count);

        // The owner is linked to a person who left: no email to them, only to the technical contact.
        await connection.ExecuteAsync("UPDATE web.dim_application SET OwnerPersonKey = @Key WHERE ApplicationKey = @applicationKey", new { ownerLeft.Key, applicationKey });
        Assert.Equal([technical.Email], (await RowsAsync("Both")).Select(r => r.OwnerEmail));
        Assert.Empty(await RowsAsync("Owner"));
    }

    [Fact]
    public void ContactSentence_NamesEachRole()
    {
        static OwnerReviewRow Row(string app, string role) => new()
        {
            OwnerEmail = "a@example.invalid", ApplicationName = app, ExceptionID = "E", ScopeType = "Application", ScopeName = app, Kind = "Overdue", ContactRole = role
        };
        Assert.Equal("you get this email as the owner, in BlueTrack, of: A, B.", OverdueRiskExceptionsCheck.ContactSentence([Row("B", "Owner"), Row("A", "Owner")]));
        Assert.Equal("you get this email as the technical contact, in BlueTrack, of: C.", OverdueRiskExceptionsCheck.ContactSentence([Row("C", "Technical")]));
        Assert.Equal("you get this email as the owner, in BlueTrack, of: A; and as the technical contact of: C.",
            OverdueRiskExceptionsCheck.ContactSentence([Row("A", "Owner"), Row("C", "Technical")]));
    }

    private sealed record TypeRow(int NotificationTypeKey, string NotificationTypeName, bool EmailAccountOwners, bool CanEmailAccountOwners);

    [Fact]
    public async Task Endpoints_SetTheSwitchOnAnAccountTypeOnly_AndSaveTheContactChoice()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, "TestUser.Admin");
        var types = (await client.GetFromJsonAsync<List<TypeRow>>("/api/admin/notifications/types"))!;
        var remediation = Assert.Single(types, t => t.NotificationTypeName == RemediationOverdueCheck.TypeName);
        Assert.True(remediation.CanEmailAccountOwners);
        Assert.False(remediation.EmailAccountOwners);
        var backup = Assert.Single(types, t => t.NotificationTypeName == BackupFailedCheck.TypeName);
        Assert.False(backup.CanEmailAccountOwners);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PutAsJsonAsync($"/api/admin/notifications/types/{backup.NotificationTypeKey}/account-owners", new { emailAccountOwners = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PutAsJsonAsync($"/api/admin/notifications/types/{remediation.NotificationTypeKey}/account-owners", new { emailAccountOwners = true })).StatusCode);
        types = (await client.GetFromJsonAsync<List<TypeRow>>("/api/admin/notifications/types"))!;
        Assert.True(Assert.Single(types, t => t.NotificationTypeName == RemediationOverdueCheck.TypeName).EmailAccountOwners);

        var schedule = new { dailyDigestTime = "07:00", weeklySummaryDay = "Mon", weeklySummaryTime = "07:00", ownerReminderDays = 0 };
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PutAsJsonAsync("/api/admin/notifications/schedule", new { schedule.dailyDigestTime, schedule.weeklySummaryDay, schedule.weeklySummaryTime, applicationContactEmails = "Nobody" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PutAsJsonAsync("/api/admin/notifications/schedule", new { schedule.dailyDigestTime, schedule.weeklySummaryDay, schedule.weeklySummaryTime, applicationContactEmails = "Both" })).StatusCode);
        Assert.Equal("Both", (await client.GetFromJsonAsync<NotificationSchedule>("/api/admin/notifications/schedule"))!.ApplicationContactEmails);
    }

    [Fact]
    public async Task OnUpgrade_NothingChanges()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        Assert.Equal("((0))", await connection.QuerySingleAsync<string>(
            "SELECT definition FROM sys.default_constraints WHERE name = 'DF_dim_notification_type_EmailAccountOwners'"));
        Assert.Equal("(N'Owner')", await connection.QuerySingleAsync<string>(
            "SELECT definition FROM sys.default_constraints WHERE name = 'DF_notification_config_ApplicationContactEmails'"));
    }
}
