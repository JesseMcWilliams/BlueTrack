using System.Data;
using System.Net;
using BlueTrack.Api.Backups;
using BlueTrack.Api.Data;
using BlueTrack.Api.HealthChecks;
using BlueTrack.Api.Models;
using BlueTrack.Api.Notifications;
using Dapper;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using BlueTrack.Api.Tests.Contract;
using Xunit;
using static BlueTrack.Api.Tests.Integration.NotificationChecksTests;

namespace BlueTrack.Api.Tests.Integration;

/// <summary>D-434: the status-only health endpoint, the Scheduled Backup check and the BackupMissing email.</summary>
public class MonitoringTests : IClassFixture<BlueTrackWebApplicationFactory>, IAsyncLifetime
{
    private readonly BlueTrackWebApplicationFactory _factory;
    private readonly DateTime _startedUtc = DateTime.UtcNow.AddMinutes(-1);
    private (string? Time, DateTime? SetAt, bool Health) _original;
    private readonly List<long> _backups = [];

    public MonitoringTests(BlueTrackWebApplicationFactory factory) => _factory = factory;

    public async Task InitializeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        _original = await connection.QuerySingleAsync<(string?, DateTime?, bool)>(
            "SELECT CONVERT(varchar(5), ScheduledBackupTime, 108), ScheduledBackupTimeSetAt, HealthEndpointEnabled FROM web.app_config");
    }

    public async Task DisposeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("""
            UPDATE web.app_config SET ScheduledBackupTime = CAST(@Time AS time(0)), ScheduledBackupTimeSetAt = @SetAt, HealthEndpointEnabled = @Health;
            UPDATE web.dim_notification_type SET IsEnabled = 0 WHERE NotificationTypeName = 'BackupMissing';
            DELETE nl FROM web.notification_log nl JOIN web.dim_notification_type nt ON nt.NotificationTypeKey = nl.NotificationTypeKey
            WHERE nt.NotificationTypeName = 'BackupMissing' AND nl.SentDate >= @Started;
            DELETE FROM web.backup_run WHERE BackupRunKey IN @backups;
            """, new { _original.Time, _original.SetAt, _original.Health, Started = _startedUtc, backups = _backups.DefaultIfEmpty(-1) });
    }

    [Fact]
    public async Task Health_AnswersHealthyWithoutSigningIn_AsPlainText_AndNothingElse()
    {
        var client = _factory.CreateClient();   // No test-user header: anonymous.
        var response = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl?.NoStore);

        var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/api/health"));
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
    }

    [Fact]
    public async Task Health_TurnedOff_Answers404()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("UPDATE web.app_config SET HealthEndpointEnabled = 0");
        Assert.Equal(HttpStatusCode.NotFound, (await _factory.CreateClient().GetAsync("/api/health")).StatusCode);
    }

    /// <summary>A database that can't be reached.</summary>
    private sealed class UnreachableDbConnectionFactory : IDbConnectionFactory
    {
        public IDbConnection Create() => new SqlConnection("Server=tcp:127.0.0.1,1;Database=Nowhere;Integrated Security=true;Connect Timeout=1;TrustServerCertificate=true");
    }

    [Fact]
    public async Task Health_WhenTheDatabaseCantBeRead_AnswersUnhealthy503()
    {
        await using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            // Only the endpoint's own read: the test host itself needs the database to start.
            services.RemoveAll<AppConfigRepository>();
            services.AddScoped(_ => new AppConfigRepository(new UnreachableDbConnectionFactory()));
        }));
        var response = await factory.CreateClient().GetAsync("/api/health");
        Assert.True(response.StatusCode == HttpStatusCode.ServiceUnavailable, await response.Content.ReadAsStringAsync());
        Assert.Equal("Unhealthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SettingABackupTime_RecordsWhen_AndClearingItClearsIt()
    {
        var repository = new AppConfigRepository(new TestDbConnectionFactory());
        var before = await repository.GetAsync();
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("UPDATE web.app_config SET ScheduledBackupTime = NULL, ScheduledBackupTimeSetAt = NULL");
        async Task SaveTimeAsync(string time) => await repository.UpdateAsync(new SaveGlobalApplicationConfigRequest
        {
            IdleTimeoutMinutes = before.IdleTimeoutMinutes, BreadcrumbPosition = before.BreadcrumbPosition, ExceptionIdPattern = before.ExceptionIdPattern,
            LockTimeoutMinutes = before.LockTimeoutMinutes, RetentionDays = before.RetentionDays, LogReadEvents = before.LogReadEvents,
            BackupFolder = before.BackupFolder, EnforceRiskExceptionSegregationOfDuties = before.EnforceRiskExceptionSegregationOfDuties,
            ScheduledBackupTime = time
        }, await TestUsers.GetUserKeyAsync("IntegrationTestUser1"));

        await SaveTimeAsync("02:00");
        var setAt = (await repository.GetAsync()).ScheduledBackupTimeSetAt;
        Assert.NotNull(setAt);
        await connection.ExecuteAsync("UPDATE web.app_config SET ScheduledBackupTimeSetAt = '2001-01-01'");
        await SaveTimeAsync("02:00");   // Unchanged: still counted from before.
        Assert.Equal(new DateTime(2001, 1, 1), (await repository.GetAsync()).ScheduledBackupTimeSetAt);
        await SaveTimeAsync("03:00");   // Changed: counted from now.
        Assert.True((await repository.GetAsync()).ScheduledBackupTimeSetAt > new DateTime(2001, 1, 1));
        await SaveTimeAsync("");
        Assert.Null((await repository.GetAsync()).ScheduledBackupTimeSetAt);
    }

    private async Task<long> BackupRunAsync(string outcome, DateTime startedAt, string? error = null)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var key = await connection.QuerySingleAsync<long>("""
            INSERT INTO web.backup_run (TriggerType, TriggeredBy, StartedAt, FinishedAt, Outcome, ErrorMessage)
            OUTPUT inserted.BackupRunKey VALUES ('Schedule', NULL, @startedAt, @startedAt, @outcome, @error)
            """, new { startedAt, outcome, error });
        _backups.Add(key);
        return key;
    }

    private static async Task<HealthCheckResult> CheckAsync() =>
        await new ScheduledBackupHealthCheck(new ScheduledBackupStatusReader(new TestDbConnectionFactory()), TimeProvider.System)
            .CheckHealthAsync(new HealthCheckContext());

    [Fact]
    public async Task ScheduledBackupCheck_HealthyWhenRecent_WarnsWhenTheLastFailed_OrWhenMissing()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        // Only this test's runs count: the newest run is always one of them.
        await connection.ExecuteAsync("UPDATE web.app_config SET ScheduledBackupTime = '01:00', ScheduledBackupTimeSetAt = DATEADD(DAY, -10, SYSUTCDATETIME())");

        await BackupRunAsync("Succeeded", DateTime.UtcNow.AddHours(-2));
        Assert.Equal(HealthStatus.Healthy, (await CheckAsync()).Status);

        await BackupRunAsync("Failed", DateTime.UtcNow.AddMinutes(-30), "Disk full");
        var failed = await CheckAsync();
        Assert.Equal(HealthStatus.Degraded, failed.Status);
        Assert.Contains("Disk full", failed.Description);

        await connection.ExecuteAsync("DELETE FROM web.backup_run WHERE BackupRunKey IN @keys", new { keys = _backups });
        _backups.Clear();
        // Every earlier success, from other tests or a real install, is older than this test's own run; push them back too.
        var moved = (await connection.QueryAsync<(long Key, DateTime StartedAt, DateTime? FinishedAt)>(
            "SELECT BackupRunKey, StartedAt, FinishedAt FROM web.backup_run WHERE TriggerType = 'Schedule' AND Outcome = 'Succeeded' AND COALESCE(FinishedAt, StartedAt) > DATEADD(HOUR, -26, SYSUTCDATETIME())")).AsList();
        await connection.ExecuteAsync("UPDATE web.backup_run SET StartedAt = DATEADD(DAY, -3, StartedAt), FinishedAt = DATEADD(DAY, -3, FinishedAt) WHERE BackupRunKey IN @keys", new { keys = moved.Select(m => m.Key).DefaultIfEmpty(-1) });
        try
        {
            await BackupRunAsync("Succeeded", DateTime.UtcNow.AddHours(-30));
            var missing = await CheckAsync();
            Assert.Equal(HealthStatus.Degraded, missing.Status);
            Assert.Contains("over 25 hours", missing.Description);

            // BackupMissing: once a day while it stays missing.
            await connection.ExecuteAsync("UPDATE web.dim_notification_type SET IsEnabled = 1, TargetRoleKey = NULL WHERE NotificationTypeName = 'BackupMissing'");
            var sender = new FakeSender();
            var clock = new ManualClock(DateTimeOffset.UtcNow);
            var recipientKey = await new NotificationRepository(new TestDbConnectionFactory()).CreateRecipientAsync(new SaveNotificationRecipientRequest { Email = $"missing_{Guid.NewGuid():N}@example.com", IsActive = true });
            try
            {
                await using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
                {
                    foreach (var d in services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType?.Assembly == typeof(NotificationCheckBackgroundService).Assembly).ToList()) services.Remove(d);
                    services.RemoveAll<INotificationSender>();
                    services.AddSingleton<INotificationSender>(sender);
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(clock);
                }));
                var cycle = new NotificationCheckBackgroundService(factory.Services.GetRequiredService<IServiceScopeFactory>(), clock, NullLogger<NotificationCheckBackgroundService>.Instance);
                await cycle.RunOnceAsync(CancellationToken.None);
                await cycle.RunOnceAsync(CancellationToken.None);
                var message = Assert.Single(sender.Messages, m => m.Subject == "BlueTrack: no scheduled backup for over 25 hours");
                Assert.Contains("01:00", message.Body);
            }
            finally
            {
                await new NotificationRepository(new TestDbConnectionFactory()).DeleteRecipientAsync(recipientKey);
            }
        }
        finally
        {
            foreach (var m in moved)
                await connection.ExecuteAsync("UPDATE web.backup_run SET StartedAt = @StartedAt, FinishedAt = @FinishedAt WHERE BackupRunKey = @Key", new { m.Key, m.StartedAt, m.FinishedAt });
        }
    }
}
