using System.Net;
using System.Net.Http.Json;
using BlueTrack.Api.Data;
using BlueTrack.Api.Models;
using BlueTrack.Api.Notifications;
using Dapper;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using BlueTrack.Api.Tests.Contract;
using Xunit;
using static BlueTrack.Api.Tests.Integration.NotificationChecksTests;

namespace BlueTrack.Api.Tests.Integration;

/// <summary>
/// D-431: a recipient limited to chosen Applications gets only the Application-related emails, each listing only their
/// Applications' rows, and none of the system emails; and the recipients endpoints round-trip the Applications.
/// </summary>
public class RecipientApplicationsTests : IClassFixture<BlueTrackWebApplicationFactory>, IAsyncLifetime
{
    private static readonly string[] Types = [RemediationOverdueCheck.TypeName, BackupFailedCheck.TypeName, RiskExceptionRequestedCheck.TypeName];

    private readonly BlueTrackWebApplicationFactory _baseFactory;
    private readonly WebApplicationFactory<Program> _factory;
    private readonly FakeSender _sender = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2001, 1, 1, 7, 5, 0, TimeSpan.Zero));
    private readonly CreatedRiskExceptions _created = new();
    private readonly string _id = Guid.NewGuid().ToString("N")[..8];
    private readonly DateTime _startedUtc = DateTime.UtcNow.AddMinutes(-1);
    private string Everyone => $"everyone_{_id}@example.com";
    private string Limited => $"limited_{_id}@example.com";
    private int _everyoneKey, _limitedKey, _appA, _appB;
    private NotificationSchedule? _originalSchedule;
    private readonly List<long> _backups = [];
    private readonly List<long> _auditEvents = [];
    private readonly Dictionary<long, (DateTime? Target, DateTime? Completed, int? App)> _progress = [];

    public RecipientApplicationsTests(BlueTrackWebApplicationFactory factory)
    {
        _baseFactory = factory;
        _factory = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            var background = services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType?.Assembly == typeof(NotificationCheckBackgroundService).Assembly).ToList();
            foreach (var descriptor in background) services.Remove(descriptor);
            services.RemoveAll<INotificationSender>();
            services.AddSingleton<INotificationSender>(_sender);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(_clock);
        }));
    }

    public async Task InitializeAsync()
    {
        var repository = new NotificationRepository(new TestDbConnectionFactory());
        _originalSchedule = await repository.GetScheduleAsync();
        await repository.SaveScheduleAsync(new NotificationSchedule { DailyDigestTime = "07:00", WeeklySummaryDay = "Mon", WeeklySummaryTime = "07:00" }, null);
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        _appA = await connection.QuerySingleAsync<int>("INSERT INTO web.dim_application (ApplicationCode, ApplicationName) OUTPUT inserted.ApplicationKey VALUES (@code, @code)", new { code = $"RA{_id}" });
        _appB = await connection.QuerySingleAsync<int>("INSERT INTO web.dim_application (ApplicationCode, ApplicationName) OUTPUT inserted.ApplicationKey VALUES (@code, @code)", new { code = $"RB{_id}" });
        _everyoneKey = await repository.CreateRecipientAsync(new SaveNotificationRecipientRequest { Email = Everyone, IsActive = true });
        _limitedKey = await repository.CreateRecipientAsync(new SaveNotificationRecipientRequest { Email = Limited, IsActive = true });
        await repository.SetRecipientApplicationsAsync(_limitedKey, [_appA]);
        await SetEnabledAsync(true);
        await connection.ExecuteAsync("UPDATE web.dim_notification_type SET TargetRoleKey = NULL WHERE NotificationTypeName IN @Types", new { Types });
    }

    public async Task DisposeAsync()
    {
        var repository = new NotificationRepository(new TestDbConnectionFactory());
        if (_originalSchedule is not null) await repository.SaveScheduleAsync(_originalSchedule, null);
        await repository.DeleteRecipientAsync(_everyoneKey);
        await repository.DeleteRecipientAsync(_limitedKey);
        await SetEnabledAsync(false);
        await _created.DeleteAsync();
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        foreach (var (accountKey, original) in _progress)
            await connection.ExecuteAsync("UPDATE dbo.fact_account_progress SET TargetRemediationDate = @Target, ActualCompletionDate = @Completed, ApplicationKey = @App WHERE AccountKey = @accountKey",
                new { original.Target, original.Completed, original.App, accountKey });
        await connection.ExecuteAsync("""
            UPDATE web.dim_notification_type SET TargetRoleKey = (SELECT AppRoleKey FROM web.app_role WHERE RoleName = 'Approver')
            WHERE NotificationTypeName = 'RiskExceptionRequested';
            DELETE nl FROM web.notification_log nl
            JOIN web.dim_notification_type nt ON nt.NotificationTypeKey = nl.NotificationTypeKey
            WHERE nt.NotificationTypeName IN @Types AND nl.SentDate >= @Started;
            DELETE FROM web.backup_run WHERE BackupRunKey IN @backups;
            DELETE FROM web.audit_field_change WHERE AuditEventKey IN @events;
            DELETE FROM web.audit_event WHERE AuditEventKey IN @events;
            DELETE FROM web.dim_application WHERE ApplicationKey IN @apps;
            """, new { Types, Started = _startedUtc, backups = _backups.DefaultIfEmpty(-1), events = _auditEvents.DefaultIfEmpty(-1), apps = new[] { _appA, _appB } });
        await _factory.DisposeAsync();
    }

    private Task RunCycleAsync() =>
        new NotificationCheckBackgroundService(_factory.Services.GetRequiredService<IServiceScopeFactory>(), _clock,
            NullLogger<NotificationCheckBackgroundService>.Instance).RunOnceAsync(CancellationToken.None);

    private static async Task SetEnabledAsync(bool enabled)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("UPDATE web.dim_notification_type SET IsEnabled = @enabled WHERE NotificationTypeName IN @Types", new { enabled, Types });
    }

    private async Task<long> OverdueAccountAsync(string accountName, int applicationKey)
    {
        var accountKey = await TestAccounts.GetAccountKeyAsync(accountName);
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        _progress[accountKey] = await connection.QuerySingleAsync<(DateTime?, DateTime?, int?)>(
            "SELECT TargetRemediationDate, ActualCompletionDate, ApplicationKey FROM dbo.fact_account_progress WHERE AccountKey = @accountKey", new { accountKey });
        await connection.ExecuteAsync("UPDATE dbo.fact_account_progress SET TargetRemediationDate = '2000-01-01', ActualCompletionDate = NULL, ApplicationKey = @applicationKey WHERE AccountKey = @accountKey",
            new { accountKey, applicationKey });
        return accountKey;
    }

    [Fact]
    public async Task RemediationOverdue_TheLimitedRecipientGetsOnlyTheirApplicationsRows_OnceADay()
    {
        await OverdueAccountAsync("TestAccount03", _appA);
        await OverdueAccountAsync("TestAccount04", _appB);

        await RunCycleAsync();
        await RunCycleAsync();

        var overdue = _sender.Messages.Where(m => m.Subject.Contains("target remediation date")).ToList();
        var everyone = Assert.Single(overdue, m => m.To.Contains(Everyone));
        Assert.DoesNotContain(Limited, everyone.To);
        Assert.Contains("TestAccount03", everyone.Body);
        Assert.Contains("TestAccount04", everyone.Body);

        var theirs = Assert.Single(overdue, m => m.To.Contains(Limited));
        Assert.Equal([Limited], theirs.To);
        Assert.EndsWith("(your Applications)", theirs.Subject);
        Assert.Contains("TestAccount03", theirs.Body);
        Assert.DoesNotContain("TestAccount04", theirs.Body);
    }

    [Fact]
    public async Task RemediationOverdue_NoEmailForALimitedRecipientWithNothingOverdue()
    {
        await OverdueAccountAsync("TestAccount04", _appB);

        await RunCycleAsync();

        Assert.DoesNotContain(_sender.Messages, m => m.To.Contains(Limited));
        Assert.Contains(_sender.Messages, m => m.To.Contains(Everyone) && m.Body.Contains("TestAccount04"));
    }

    [Fact]
    public async Task SystemEmails_GoOnlyToRecipientsOfEveryEmail()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        _backups.AddRange(await connection.QueryAsync<long>("""
            INSERT INTO web.backup_run (TriggerType, TriggeredBy, StartedAt, FinishedAt, Outcome, ErrorMessage)
            OUTPUT inserted.BackupRunKey VALUES ('Schedule', NULL, DATEADD(MINUTE, -3, SYSUTCDATETIME()), SYSUTCDATETIME(), 'Failed', @error)
            """, new { error = $"Disk full {_id}" }));

        await RunCycleAsync();

        var message = Assert.Single(_sender.Messages, m => m.Body.Contains($"Disk full {_id}"));
        Assert.Contains(Everyone, message.To);
        Assert.DoesNotContain(Limited, message.To);
    }

    [Fact]
    public async Task RiskExceptionRequested_GoesToALimitedRecipientOnlyForTheirApplications()
    {
        await OverdueAccountAsync("TestAccount03", _appA);   // Puts TestAccount03 in Application A (and TestAccount04 in B).
        await OverdueAccountAsync("TestAccount04", _appB);
        var requester = await TestUsers.GetUserKeyAsync("IntegrationTestUser1");
        var exceptions = new RiskExceptionRepository(new TestDbConnectionFactory());
        async Task RequestAsync(string accountName, string justification)
        {
            var exceptionKey = _created.Add(await exceptions.CreateAsync(new CreateRiskExceptionRequest
            {
                AccountKey = await TestAccounts.GetAccountKeyAsync(accountName),
                Justification = justification,
                ReviewDate = DateTime.UtcNow.Date.AddDays(30)
            }, requester, approvalsRequired: 1));
            await using var connection = new SqlConnection(TestDatabase.ConnectionString);
            _auditEvents.Add(await connection.QuerySingleAsync<long>("""
                INSERT INTO web.audit_event (AuditEventTypeKey, PerformedByUserKey, EntityName, EntityKey, Detail)
                OUTPUT inserted.AuditEventKey
                SELECT AuditEventTypeKey, @requester, 'risk_exception', @entityKey, 'Exception requested' FROM web.dim_audit_event_type WHERE EventTypeName = 'ExceptionRequested'
                """, new { requester, entityKey = exceptionKey.ToString() }));
        }
        await RequestAsync("TestAccount03", $"In A {_id}");
        await RequestAsync("TestAccount04", $"In B {_id}");

        await RunCycleAsync();

        var inA = Assert.Single(_sender.Messages, m => m.Body.Contains($"In A {_id}"));
        Assert.Equal(new[] { Everyone, Limited }.Order(), inA.To.Order());
        var inB = Assert.Single(_sender.Messages, m => m.Body.Contains($"In B {_id}"));
        Assert.Equal([Everyone], inB.To);
    }

    private sealed record RecipientRow(int RecipientKey, string Email, IReadOnlyList<int> ApplicationKeys, IReadOnlyList<string> ApplicationNames);
    private sealed record KeyResponse(int RecipientKey);
    private sealed record Choice(int ApplicationKey, string? ApplicationCode, string ApplicationName);

    [Fact]
    public async Task RecipientEndpoints_RoundTripTheApplications_AndRefuseAnUnknownOne()
    {
        var client = _baseFactory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, "TestUser.Admin");
        var choices = await client.GetFromJsonAsync<List<Choice>>("/api/admin/notifications/recipients/application-choices");
        Assert.Contains(choices!, c => c.ApplicationKey == _appA && c.ApplicationCode == $"RA{_id}");

        var email = $"endpoint_{_id}@example.com";
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PostAsJsonAsync("/api/admin/notifications/recipients", new { email, isActive = true, applicationKeys = new[] { -5 } })).StatusCode);

        var created = await client.PostAsJsonAsync("/api/admin/notifications/recipients", new { email, isActive = true, applicationKeys = new[] { _appB, _appA } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var key = (await created.Content.ReadFromJsonAsync<KeyResponse>())!.RecipientKey;
        try
        {
            async Task<RecipientRow> RowAsync() =>
                Assert.Single((await client.GetFromJsonAsync<List<RecipientRow>>("/api/admin/notifications/recipients"))!, r => r.RecipientKey == key);
            var row = await RowAsync();
            Assert.Equal(new[] { _appA, _appB }, row.ApplicationKeys);   // By name: RA… before RB….
            Assert.Equal(new[] { $"RA{_id}", $"RB{_id}" }, row.ApplicationNames);

            // No applicationKeys (as the Active toggle sends): unchanged.
            await client.PutAsJsonAsync($"/api/admin/notifications/recipients/{key}", new { email, isActive = false });
            Assert.Equal(2, (await RowAsync()).ApplicationKeys.Count);

            // An empty list: every email again.
            await client.PutAsJsonAsync($"/api/admin/notifications/recipients/{key}", new { email, isActive = true, applicationKeys = Array.Empty<int>() });
            Assert.Empty((await RowAsync()).ApplicationKeys);
        }
        finally
        {
            await client.DeleteAsync($"/api/admin/notifications/recipients/{key}");
        }
    }
}
