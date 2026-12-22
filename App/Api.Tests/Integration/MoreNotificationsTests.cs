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
/// D-430: the failure, Risk Exception event and digest notification types, through the real notification cycle
/// (NotificationCheckBackgroundService.RunOnceAsync) with a fake sender and clock, as NotificationChecksTests does.
/// </summary>
public class MoreNotificationsTests : IClassFixture<BlueTrackWebApplicationFactory>, IAsyncLifetime
{
    private static readonly string[] Types =
    [
        DataFeedFailedCheck.TypeName, BackupFailedCheck.TypeName, AdDiscoveryFailedCheck.TypeName, RiskExceptionRequestedCheck.TypeName,
        RiskExceptionDecidedCheck.TypeName, RiskExceptionEditedCheck.TypeName, RemediationOverdueCheck.TypeName, SafeAccessPolicyFailingCheck.TypeName
    ];

    private readonly WebApplicationFactory<Program> _factory;
    private readonly FakeSender _sender = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2001, 1, 1, 7, 5, 0, TimeSpan.Zero));
    private readonly CreatedRiskExceptions _created = new();
    private readonly string _recipient = $"notify97_{Guid.NewGuid():N}@example.com";
    private readonly string _id = Guid.NewGuid().ToString("N")[..8];
    private readonly DateTime _startedUtc = DateTime.UtcNow.AddMinutes(-1);
    private int _recipientKey;
    private NotificationSchedule? _originalSchedule;
    private readonly List<int> _feeds = [];
    private readonly List<long> _backups = [];
    private readonly List<int> _adRuns = [];
    private readonly List<long> _auditEvents = [];
    private readonly List<int> _policies = [];

    public MoreNotificationsTests(BlueTrackWebApplicationFactory factory)
    {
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
        _recipientKey = await repository.CreateRecipientAsync(new SaveNotificationRecipientRequest { Email = _recipient, IsActive = true });
        await SetEnabledAsync(true, Types);
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        // Target role Approver would add LDAP lookups; the flat list is enough here.
        await connection.ExecuteAsync("UPDATE web.dim_notification_type SET TargetRoleKey = NULL WHERE NotificationTypeName IN @Types", new { Types });
        await connection.ExecuteAsync("""
            UPDATE web.app_user SET Email = 'requester_' + @id + '@example.com' WHERE ExternalIdentifier = 'IntegrationTestUser1';
            UPDATE web.app_user SET Email = 'approver_' + @id + '@example.com' WHERE ExternalIdentifier = 'IntegrationTestUser2';
            """, new { id = _id });
    }

    public async Task DisposeAsync()
    {
        var repository = new NotificationRepository(new TestDbConnectionFactory());
        if (_originalSchedule is not null) await repository.SaveScheduleAsync(_originalSchedule, null);
        await repository.DeleteRecipientAsync(_recipientKey);
        await SetEnabledAsync(false, Types);
        await _created.DeleteAsync();
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("""
            UPDATE web.dim_notification_type SET TargetRoleKey = (SELECT AppRoleKey FROM web.app_role WHERE RoleName = 'Approver')
            WHERE NotificationTypeName IN ('RiskExceptionRequested', 'RiskExceptionEdited');
            UPDATE web.app_user SET Email = NULL WHERE ExternalIdentifier IN ('IntegrationTestUser1', 'IntegrationTestUser2');
            DELETE nl FROM web.notification_log nl
            JOIN web.dim_notification_type nt ON nt.NotificationTypeKey = nl.NotificationTypeKey
            WHERE nt.NotificationTypeName IN @Types AND nl.SentDate >= @Started;
            DELETE FROM web.data_feed_run WHERE DataFeedKey IN @feeds;
            DELETE FROM web.data_feed WHERE DataFeedKey IN @feeds;
            DELETE FROM web.backup_run WHERE BackupRunKey IN @backups;
            DELETE FROM web.ad_discovery_run WHERE AdDiscoveryRunKey IN @adRuns;
            DELETE FROM web.audit_field_change WHERE AuditEventKey IN @events;
            DELETE FROM web.audit_event WHERE AuditEventKey IN @events;
            DELETE FROM web.safe_access_failure_notified WHERE SafeAccessPolicyKey IN @policies;
            DELETE FROM dbo.safe_access_result WHERE SafeAccessPolicyKey IN @policies;
            DELETE FROM web.safe_access_policy WHERE SafeAccessPolicyKey IN @policies;
            """, new
        {
            Types, Started = _startedUtc, feeds = _feeds.DefaultIfEmpty(-1), backups = _backups.DefaultIfEmpty(-1),
            adRuns = _adRuns.DefaultIfEmpty(-1), events = _auditEvents.DefaultIfEmpty(-1), policies = _policies.DefaultIfEmpty(-1)
        });
        await _factory.DisposeAsync();
    }

    private Task RunCycleAsync() =>
        new NotificationCheckBackgroundService(_factory.Services.GetRequiredService<IServiceScopeFactory>(), _clock,
            NullLogger<NotificationCheckBackgroundService>.Instance).RunOnceAsync(CancellationToken.None);

    private static async Task SetEnabledAsync(bool enabled, params string[] types)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("UPDATE web.dim_notification_type SET IsEnabled = @enabled WHERE NotificationTypeName IN @types", new { enabled, types });
    }

    private IReadOnlyList<FakeSender.Message> With(string text) =>
        _sender.Messages.Where(m => m.Body.Contains(text, StringComparison.Ordinal) || m.Subject.Contains(text, StringComparison.Ordinal)).ToList();

    [Fact]
    public async Task DataFeedFailed_EmailsEachFailedRunOnce_WithTheFeedAndError()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var feedKey = await connection.QuerySingleAsync<int>("""
            INSERT INTO web.data_feed (DisplayName, FeedType, FolderPath, FileNamePattern)
            OUTPUT inserted.DataFeedKey VALUES (@name, 'Applications', 'C:\Feeds', '*.csv')
            """, new { name = $"Feed {_id}" });
        _feeds.Add(feedKey);
        await connection.ExecuteAsync("""
            INSERT INTO web.data_feed_run (DataFeedKey, TriggerType, TriggeredBy, StartedAt, FinishedAt, Outcome, FileName, ErrorMessage)
            VALUES (@feedKey, 'Schedule', NULL, DATEADD(MINUTE, -3, SYSUTCDATETIME()), SYSUTCDATETIME(), 'Failed', 'apps.csv', 'Column Code is missing <b>'),
                   (@feedKey, 'Schedule', NULL, DATEADD(MINUTE, -2, SYSUTCDATETIME()), SYSUTCDATETIME(), 'Succeeded', 'apps.csv', NULL)
            """, new { feedKey });

        await RunCycleAsync();
        await RunCycleAsync();

        var message = Assert.Single(With($"Feed {_id}"));
        Assert.Equal($"BlueTrack: data feed Feed {_id} failed", message.Subject);
        Assert.Contains(_recipient, message.To);
        Assert.Contains("Column Code is missing <b>", message.Body);
        Assert.Contains("Column Code is missing &lt;b&gt;", message.Html);
    }

    [Fact]
    public async Task BackupFailed_EmailsAScheduledBackupThatFailed_NotABackupNow()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        _backups.AddRange(await connection.QueryAsync<long>("""
            INSERT INTO web.backup_run (TriggerType, TriggeredBy, StartedAt, FinishedAt, Outcome, ErrorMessage)
            OUTPUT inserted.BackupRunKey
            VALUES ('Schedule', NULL, DATEADD(MINUTE, -3, SYSUTCDATETIME()), SYSUTCDATETIME(), 'Failed', @scheduled),
                   ('Manual', NULL, DATEADD(MINUTE, -3, SYSUTCDATETIME()), SYSUTCDATETIME(), 'Failed', @manual)
            """, new { scheduled = $"Disk full {_id}", manual = $"Manual {_id}" }));

        await RunCycleAsync();
        await RunCycleAsync();

        Assert.Equal("BlueTrack: scheduled backup failed", Assert.Single(With($"Disk full {_id}")).Subject);
        Assert.Empty(With($"Manual {_id}"));
    }

    [Fact]
    public async Task AdDiscoveryFailed_EmailsAFailedOrPartialRun_NotASucceededOne()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        _adRuns.AddRange(await connection.QueryAsync<int>("""
            INSERT INTO web.ad_discovery_run (TriggeredBy, StartedAt, FinishedAt, Status, DomainCount, DomainsRead, Message)
            OUTPUT inserted.AdDiscoveryRunKey
            VALUES ('Schedule', DATEADD(MINUTE, -3, SYSUTCDATETIME()), SYSUTCDATETIME(), 'Partial', 2, 1, @partial),
                   ('Schedule', DATEADD(MINUTE, -3, SYSUTCDATETIME()), SYSUTCDATETIME(), 'Succeeded', 2, 2, @ok)
            """, new { partial = $"corp.example unreachable {_id}", ok = $"All read {_id}" }));

        await RunCycleAsync();

        var message = Assert.Single(With($"corp.example unreachable {_id}"));
        Assert.Equal("BlueTrack: AD Account Discovery partly failed", message.Subject);
        Assert.Contains("1 of 2", message.Body);
        Assert.Empty(With($"All read {_id}"));
    }

    private async Task<long> AuditAsync(string eventType, int userKey, int exceptionKey, string? detail, string? reason = null)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var key = await connection.QuerySingleAsync<long>("""
            INSERT INTO web.audit_event (AuditEventTypeKey, PerformedByUserKey, EntityName, EntityKey, Detail, Reason)
            OUTPUT inserted.AuditEventKey
            SELECT AuditEventTypeKey, @userKey, 'risk_exception', @entityKey, @detail, @reason FROM web.dim_audit_event_type WHERE EventTypeName = @eventType
            """, new { eventType, userKey, entityKey = exceptionKey.ToString(), detail, reason });
        _auditEvents.Add(key);
        return key;
    }

    [Fact]
    public async Task RiskExceptionEvents_RequestToApprovers_DecisionsToTheRequester_EditToTheClearedApprovers()
    {
        var requester = await TestUsers.GetUserKeyAsync("IntegrationTestUser1");
        var approver = await TestUsers.GetUserKeyAsync("IntegrationTestUser2");
        var exceptions = new RiskExceptionRepository(new TestDbConnectionFactory());
        var exceptionKey = _created.Add(await exceptions.CreateAsync(new CreateRiskExceptionRequest
        {
            AccountKey = await TestAccounts.GetAccountKeyAsync("TestAccount03"),
            Justification = $"Vendor appliance {_id}",
            ReviewDate = DateTime.UtcNow.Date.AddDays(30)
        }, requester, approvalsRequired: 2));
        var requesterEmail = $"requester_{_id}@example.com";
        var approverEmail = $"approver_{_id}@example.com";

        // Requested: to the type's recipients.
        await AuditAsync("ExceptionRequested", requester, exceptionKey, "Exception requested, scoped to AccountKey 3; needs 2 approvals");
        await RunCycleAsync();
        // Only this test's exception: the shared database can hold other recent exception events, which are emailed too.
        var mine = () => _sender.Messages.Where(m => m.Body.Contains($"Vendor appliance {_id}")).ToList();
        var requested = Assert.Single(mine(), m => m.Subject.Contains("waiting for approval"));
        Assert.Equal([_recipient], requested.To);
        Assert.Contains($"Vendor appliance {_id}", requested.Body);

        // One approval: to the requester, saying it needs more.
        await exceptions.ApproveAsync(exceptionKey, approver, "Looks fine");
        await AuditAsync("ExceptionApproved", approver, exceptionKey, "approval 1 of 2", "Looks fine");
        await RunCycleAsync();
        var approved = Assert.Single(mine(), m => m.Subject.Contains("has an approval"));
        Assert.Equal([requesterEmail], approved.To);
        Assert.Contains("Looks fine", approved.Body);

        // An edit clears it: to the approver who had approved, and to the type's recipients.
        await AuditAsync("ExceptionEdited", requester, exceptionKey, "1 approval(s) cleared");
        await RunCycleAsync();
        var edited = Assert.Single(mine(), m => m.Subject.Contains("needs approval again"));
        Assert.Equal(new[] { _recipient, approverEmail }.Order(), edited.To.Order());

        // A rejection: to the requester, with the reason. Each event once, across cycles.
        await AuditAsync("ExceptionRejected", approver, exceptionKey, null, "No compensating control");
        await RunCycleAsync();
        await RunCycleAsync();
        var rejected = Assert.Single(mine(), m => m.Subject.Contains("was rejected"));
        Assert.Equal([requesterEmail], rejected.To);
        Assert.Contains("No compensating control", rejected.Body);
        Assert.Equal(4, mine().Count);
    }

    [Fact]
    public async Task RiskExceptionDecided_SkipsAnExceptionCreatedActive_AndARequesterWithNoEmail()
    {
        var approver = await TestUsers.GetUserKeyAsync("IntegrationTestUser2");
        var exceptions = new RiskExceptionRepository(new TestDbConnectionFactory());
        var exceptionKey = _created.Add(await exceptions.CreateAsync(new CreateRiskExceptionRequest
        {
            AccountKey = await TestAccounts.GetAccountKeyAsync("TestAccount03"),
            Justification = $"Created active {_id}",
            ReviewDate = DateTime.UtcNow.Date.AddDays(30)
        }, approver));
        await AuditAsync("ExceptionApproved", approver, exceptionKey, "Exception created, scoped to AccountKey 3");

        await RunCycleAsync();

        Assert.Empty(With($"Created active {_id}"));
    }

    [Fact]
    public async Task RemediationOverdue_ListsAccountsPastTheirTargetDate_OnceADay()
    {
        var accountKey = await TestAccounts.GetAccountKeyAsync("TestAccount03");
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var original = await connection.QuerySingleAsync<(DateTime? Target, DateTime? Completed)>(
            "SELECT TargetRemediationDate, ActualCompletionDate FROM dbo.fact_account_progress WHERE AccountKey = @accountKey", new { accountKey });
        await connection.ExecuteAsync("UPDATE dbo.fact_account_progress SET TargetRemediationDate = '2000-01-01', ActualCompletionDate = NULL WHERE AccountKey = @accountKey", new { accountKey });
        try
        {
            await RunCycleAsync();
            await RunCycleAsync();

            var message = Assert.Single(_sender.Messages, m => m.Subject.Contains("target remediation date"));
            Assert.Contains("TestAccount03", message.Body);
        }
        finally
        {
            await connection.ExecuteAsync("UPDATE dbo.fact_account_progress SET TargetRemediationDate = @Target, ActualCompletionDate = @Completed WHERE AccountKey = @accountKey",
                new { original.Target, original.Completed, accountKey });
        }
    }

    [Fact]
    public async Task SafeAccessPolicyFailing_NamesANewFailureOnce_AgainAfterItWasFixed_AndRetriesAFailedSend()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var policyKey = await connection.QuerySingleAsync<int>("""
            INSERT INTO web.safe_access_policy (PolicyName, SafeNamePattern, SortOrder, IsEnabled)
            OUTPUT inserted.SafeAccessPolicyKey VALUES (@name, 'NotifyTest*', 999, 1)
            """, new { name = $"Policy {_id}" });
        _policies.Add(policyKey);
        var safeKey = await connection.QuerySingleAsync<int>("SELECT SafeKey FROM dbo.dim_safe WHERE SafeName = 'TestSafe_Entitlements'");
        var original = await connection.QuerySingleOrDefaultAsync<(int? Policy, bool IsCompliant, DateTime CheckedAt)?>(
            "SELECT SafeAccessPolicyKey, IsCompliant, CheckedAt FROM dbo.safe_access_result WHERE SafeKey = @safeKey", new { safeKey });
        async Task SetResultAsync(bool compliant) => await connection.ExecuteAsync("""
            DELETE FROM dbo.safe_access_result WHERE SafeKey = @safeKey;
            INSERT INTO dbo.safe_access_result (SafeKey, SafeAccessPolicyKey, IsCompliant, CheckedAt) VALUES (@safeKey, @policyKey, @compliant, SYSUTCDATETIME());
            """, new { safeKey, policyKey, compliant });
        var policyMessages = () => _sender.Messages.Where(m => m.Body.Contains($"Policy {_id}")).ToList();
        try
        {
            await SetResultAsync(false);
            _sender.FailNextContaining = $"Policy {_id}";   // not an email about another test's Safe
            await RunCycleAsync();   // The send fails: named again next cycle.
            Assert.Empty(policyMessages());
            await RunCycleAsync();
            Assert.Single(policyMessages());

            _clock.Set(new DateTimeOffset(2001, 1, 2, 7, 5, 0, TimeSpan.Zero));
            await RunCycleAsync();   // Still failing the next day: not named again.
            Assert.Single(policyMessages());

            await SetResultAsync(true);
            _clock.Set(new DateTimeOffset(2001, 1, 3, 7, 5, 0, TimeSpan.Zero));
            await RunCycleAsync();   // Fixed: forgotten.
            await SetResultAsync(false);
            _clock.Set(new DateTimeOffset(2001, 1, 4, 7, 5, 0, TimeSpan.Zero));
            await RunCycleAsync();   // Failing again: news again.
            Assert.Equal(2, policyMessages().Count);
        }
        finally
        {
            await connection.ExecuteAsync("DELETE FROM dbo.safe_access_result WHERE SafeKey = @safeKey", new { safeKey });
            if (original is { } o)
                await connection.ExecuteAsync("INSERT INTO dbo.safe_access_result (SafeKey, SafeAccessPolicyKey, IsCompliant, CheckedAt) VALUES (@safeKey, @Policy, @IsCompliant, @CheckedAt)",
                    new { safeKey, o.Policy, o.IsCompliant, o.CheckedAt });
        }
    }
}
