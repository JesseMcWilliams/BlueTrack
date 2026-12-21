using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueTrack.Api.Data;
using BlueTrack.Api.Models;
using BlueTrack.Api.Notifications;
using BlueTrack.Api.Notifications.Webhooks;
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
/// D-432: the webhook channel through the real notification cycle (a fake poster and clock), and its endpoints.
/// </summary>
public class NotificationWebhooksTests : IClassFixture<BlueTrackWebApplicationFactory>, IAsyncLifetime
{
    private static readonly string[] Types = [BackupFailedCheck.TypeName, RemediationOverdueCheck.TypeName];
    private const string HookUrl = "https://hooks.example.com/services/T000/B000/ThisIsMyFakeKey";

    /// <summary>Records each post; fails the next one when asked.</summary>
    public sealed class FakePoster : IWebhookPoster
    {
        public List<(Uri Url, string Json)> Posts { get; } = [];
        public bool FailNext { get; set; }

        public Task PostAsync(Uri url, string json, CancellationToken cancellationToken = default)
        {
            if (FailNext)
            {
                FailNext = false;
                throw new WebhookPostException("The webhook answered HTTP 500.");
            }
            Posts.Add((url, json));
            return Task.CompletedTask;
        }
    }

    private readonly BlueTrackWebApplicationFactory _baseFactory;
    private readonly WebApplicationFactory<Program> _factory;
    private readonly FakeSender _sender = new();
    private readonly FakePoster _poster = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2001, 1, 1, 7, 5, 0, TimeSpan.Zero));
    private readonly string _id = Guid.NewGuid().ToString("N")[..8];
    private readonly DateTime _startedUtc = DateTime.UtcNow.AddMinutes(-1);
    private readonly List<int> _credentials = [];
    private readonly List<int> _webhooks = [];
    private readonly List<long> _backups = [];
    private readonly List<int> _recipients = [];
    private NotificationSchedule? _originalSchedule;
    private List<int> _activeRecipients = [];

    public NotificationWebhooksTests(BlueTrackWebApplicationFactory factory)
    {
        _baseFactory = factory;
        _factory = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            var background = services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType?.Assembly == typeof(NotificationCheckBackgroundService).Assembly).ToList();
            foreach (var descriptor in background) services.Remove(descriptor);
            services.RemoveAll<INotificationSender>();
            services.AddSingleton<INotificationSender>(_sender);
            services.RemoveAll<IWebhookPoster>();
            services.AddSingleton<IWebhookPoster>(_poster);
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
        // No email recipients, so a post shows the webhook works on its own.
        _activeRecipients = (await connection.QueryAsync<int>("SELECT RecipientKey FROM web.notification_recipient WHERE IsActive = 1")).AsList();
        await connection.ExecuteAsync("UPDATE web.notification_recipient SET IsActive = 0 WHERE RecipientKey IN @keys", new { keys = _activeRecipients.DefaultIfEmpty(-1) });
        await connection.ExecuteAsync("UPDATE web.dim_notification_type SET IsEnabled = 1, TargetRoleKey = NULL WHERE NotificationTypeName IN @Types", new { Types });
    }

    public async Task DisposeAsync()
    {
        var repository = new NotificationRepository(new TestDbConnectionFactory());
        if (_originalSchedule is not null) await repository.SaveScheduleAsync(_originalSchedule, null);
        foreach (var key in _recipients) await repository.DeleteRecipientAsync(key);
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("""
            UPDATE web.notification_recipient SET IsActive = 1 WHERE RecipientKey IN @active;
            UPDATE web.dim_notification_type SET IsEnabled = 0 WHERE NotificationTypeName IN @Types;
            DELETE nl FROM web.notification_log nl
            JOIN web.dim_notification_type nt ON nt.NotificationTypeKey = nl.NotificationTypeKey
            WHERE nt.NotificationTypeName IN @Types AND nl.SentDate >= @Started;
            DELETE FROM web.backup_run WHERE BackupRunKey IN @backups;
            DELETE FROM web.notification_webhook WHERE WebhookKey IN @webhooks OR DisplayName LIKE @names;
            DELETE FROM web.credential WHERE CredentialKey IN @credentials;
            """, new
        {
            active = _activeRecipients.DefaultIfEmpty(-1), Types, Started = _startedUtc, backups = _backups.DefaultIfEmpty(-1),
            webhooks = _webhooks.DefaultIfEmpty(-1), names = $"%{_id}%", credentials = _credentials.DefaultIfEmpty(-1)
        });
        await _factory.DisposeAsync();
    }

    private async Task<int> CredentialAsync(string url)
    {
        using var scope = _factory.Services.CreateScope();
        var key = await scope.ServiceProvider.GetRequiredService<CredentialRepository>()
            .CreateAsync(new SaveCredentialRequest { CredentialName = $"Webhook URL {_id} {_credentials.Count}", BackendType = "WindowsDpapi", PlaintextPassword = url, ScopePreference = "Machine" }, null);
        _credentials.Add(key);
        return key;
    }

    private async Task<int> WebhookAsync(string format, string url, bool active = true, params string[] types)
    {
        var key = await new NotificationWebhookRepository(new TestDbConnectionFactory()).CreateAsync(new SaveNotificationWebhookRequest
        {
            DisplayName = $"Hook {_id} {_webhooks.Count}", Format = format, CredentialKey = await CredentialAsync(url), IsActive = active,
            NotificationTypeNames = types.Length == 0 ? [BackupFailedCheck.TypeName] : types
        }, null);
        _webhooks.Add(key);
        return key;
    }

    private async Task FailedBackupAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        _backups.AddRange(await connection.QueryAsync<long>("""
            INSERT INTO web.backup_run (TriggerType, TriggeredBy, StartedAt, FinishedAt, Outcome, ErrorMessage)
            OUTPUT inserted.BackupRunKey VALUES ('Schedule', NULL, DATEADD(MINUTE, -3, SYSUTCDATETIME()), SYSUTCDATETIME(), 'Failed', @error)
            """, new { error = $"Disk full {_id}" }));
    }

    private Task RunCycleAsync() =>
        new NotificationCheckBackgroundService(_factory.Services.GetRequiredService<IServiceScopeFactory>(), _clock,
            NullLogger<NotificationCheckBackgroundService>.Instance).RunOnceAsync(CancellationToken.None);

    private List<string> PostsAbout(string text) => _poster.Posts.Where(p => p.Json.Contains(text, StringComparison.Ordinal)).Select(p => p.Json).ToList();

    private static async Task<NotificationWebhook> RowAsync(int key) => (await new NotificationWebhookRepository(new TestDbConnectionFactory()).GetAsync(key))!;

    [Fact]
    public async Task AWebhookPostsItsTypeOnce_WithNoEmailRecipients_AndRetriesAFailedPost()
    {
        var hook = await WebhookAsync(WebhookFormats.Slack, HookUrl);
        await FailedBackupAsync();

        _poster.FailNext = true;
        await RunCycleAsync();   // The post fails: tried again next cycle.
        Assert.Empty(PostsAbout($"Disk full {_id}"));
        Assert.StartsWith("Failed: The webhook answered HTTP 500.", (await RowAsync(hook)).LastOutcome);

        await RunCycleAsync();
        await RunCycleAsync();
        var json = Assert.Single(PostsAbout($"Disk full {_id}"));
        Assert.Equal(HookUrl, _poster.Posts.Single(p => p.Json == json).Url.ToString());
        Assert.Equal("BlueTrack: scheduled backup failed", JsonDocument.Parse(json).RootElement.GetProperty("text").GetString());
        Assert.Equal("OK", (await RowAsync(hook)).LastOutcome);
        Assert.Empty(_sender.Messages);
    }

    [Fact]
    public async Task EachWebhookPostsOnItsOwn_AndAnInactiveOneOrOneWithoutTheTypeDoesNot()
    {
        await WebhookAsync(WebhookFormats.Teams, HookUrl);
        await WebhookAsync(WebhookFormats.Json, HookUrl);
        await WebhookAsync(WebhookFormats.Json, HookUrl, active: false);
        await WebhookAsync(WebhookFormats.Json, HookUrl, true, RemediationOverdueCheck.TypeName);
        await FailedBackupAsync();

        await RunCycleAsync();

        var posts = PostsAbout($"Disk full {_id}");
        Assert.Equal(2, posts.Count);
        Assert.Contains(posts, p => p.Contains("application/vnd.microsoft.card.adaptive"));
        Assert.Contains(posts, p => JsonDocument.Parse(p).RootElement.TryGetProperty("notificationType", out var t) && t.GetString() == "BackupFailed");
    }

    [Fact]
    public async Task ACredentialThatIsNotAnHttpsUrl_IsNotPosted_AndSaysWhy()
    {
        var hook = await WebhookAsync(WebhookFormats.Json, "http://hooks.example.com/plain");
        await FailedBackupAsync();

        await RunCycleAsync();

        Assert.Empty(PostsAbout($"Disk full {_id}"));
        var outcome = (await RowAsync(hook)).LastOutcome!;
        Assert.Contains("https://", outcome);
        Assert.DoesNotContain("hooks.example.com", outcome);
    }

    [Fact]
    public async Task AnEmailToParticularPeople_IsNotPosted()
    {
        await WebhookAsync(WebhookFormats.Json, HookUrl, true, RemediationOverdueCheck.TypeName);
        var accountKey = await TestAccounts.GetAccountKeyAsync("TestAccount03");
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var appKey = await connection.QuerySingleAsync<int>("INSERT INTO web.dim_application (ApplicationCode, ApplicationName) OUTPUT inserted.ApplicationKey VALUES (@code, @code)", new { code = $"WH{_id}" });
        var original = await connection.QuerySingleAsync<(DateTime? Target, DateTime? Completed, int? App)>(
            "SELECT TargetRemediationDate, ActualCompletionDate, ApplicationKey FROM dbo.fact_account_progress WHERE AccountKey = @accountKey", new { accountKey });
        await connection.ExecuteAsync("UPDATE dbo.fact_account_progress SET TargetRemediationDate = '2000-01-01', ActualCompletionDate = NULL, ApplicationKey = @appKey WHERE AccountKey = @accountKey", new { accountKey, appKey });
        var repository = new NotificationRepository(new TestDbConnectionFactory());
        var limited = await repository.CreateRecipientAsync(new SaveNotificationRecipientRequest { Email = $"limited_{_id}@example.com", IsActive = true });
        _recipients.Add(limited);
        await repository.SetRecipientApplicationsAsync(limited, [appKey]);
        try
        {
            await RunCycleAsync();

            Assert.Single(_sender.Messages, m => m.Subject.EndsWith("(your Applications)"));   // The limited recipient's own email...
            var post = Assert.Single(_poster.Posts);                                             // ...isn't posted; the type's own digest is.
            Assert.DoesNotContain("(your Applications)", post.Json);
            Assert.Contains("TestAccount03", post.Json);
        }
        finally
        {
            await repository.DeleteRecipientAsync(limited);
            await connection.ExecuteAsync("""
                UPDATE dbo.fact_account_progress SET TargetRemediationDate = @Target, ActualCompletionDate = @Completed, ApplicationKey = @App WHERE AccountKey = @accountKey;
                DELETE FROM web.dim_application WHERE ApplicationKey = @appKey;
                """, new { original.Target, original.Completed, original.App, accountKey, appKey });
        }
    }

    private HttpClient Client(string user)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, user);
        return client;
    }

    private sealed record KeyResponse(int WebhookKey);
    private sealed record TestResponse(bool Success, string? Error);

    [Fact]
    public async Task Endpoints_AddEditTestDelete_AndGuardTheCredential()
    {
        var admin = Client("TestUser.Admin");
        var credential = await CredentialAsync(HookUrl);
        object Body(string name, string format = "Slack", int? credentialKey = null, string[]? types = null) =>
            new { displayName = name, format, credentialKey = credentialKey ?? credential, isActive = true, notificationTypeNames = types ?? ["BackupFailed"] };

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/notifications/webhooks", Body($"Bad {_id}", format: "Discord"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/notifications/webhooks", Body($"Bad {_id}", types: ["NoSuchType"]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/notifications/webhooks", Body($"Bad {_id}", credentialKey: -1))).StatusCode);

        var created = await admin.PostAsJsonAsync("/api/admin/notifications/webhooks", Body($"Channel {_id}"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var key = (await created.Content.ReadFromJsonAsync<KeyResponse>())!.WebhookKey;
        _webhooks.Add(key);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/admin/notifications/webhooks", Body($"Channel {_id}"))).StatusCode);

        var list = await admin.GetFromJsonAsync<List<NotificationWebhook>>("/api/admin/notifications/webhooks");
        var row = Assert.Single(list!, w => w.WebhookKey == key);
        Assert.Equal(["BackupFailed"], row.NotificationTypeNames);
        Assert.DoesNotContain("hooks.example.com", await admin.GetStringAsync("/api/admin/notifications/webhooks"));   // Never the URL.

        // The test post goes out in the webhook's format, and is audit-logged.
        var test = await (await admin.PostAsync($"/api/admin/notifications/webhooks/{key}/test", null)).Content.ReadFromJsonAsync<TestResponse>();
        Assert.True(test!.Success);
        Assert.Contains("BlueTrack: test message", Assert.Single(_poster.Posts).Json);
        _poster.FailNext = true;
        test = await (await admin.PostAsync($"/api/admin/notifications/webhooks/{key}/test", null)).Content.ReadFromJsonAsync<TestResponse>();
        Assert.False(test!.Success);
        Assert.Equal("The webhook answered HTTP 500.", test.Error);

        // ManageNotifications alone may edit a webhook but not choose its credential.
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var username = $"TestUser.NotifyOnly{_id}";
        var roleKey = await connection.QuerySingleAsync<int>(
            "INSERT INTO web.app_role (RoleName, Description) OUTPUT inserted.AppRoleKey VALUES (@Name, 'Contract test')", new { Name = $"ContractTest NotifyOnly {_id}" });
        await connection.ExecuteAsync("""
            INSERT INTO web.role_permission (RoleKey, PermissionKey)
            SELECT @roleKey, PermissionKey FROM web.app_permission WHERE PermissionName = 'ManageNotifications';
            INSERT INTO web.identity_group_role_map (ProviderKey, IdentityGroupName, AppRoleKey)
            SELECT ProviderKey, @username, @roleKey FROM web.identity_provider_config WHERE ProviderType = 'DevFakeAuth';
            """, new { roleKey, username });
        try
        {
            var notifyOnly = Client(username);
            var other = await CredentialAsync(HookUrl + "2");
            Assert.Equal(HttpStatusCode.NoContent, (await notifyOnly.PutAsJsonAsync($"/api/admin/notifications/webhooks/{key}", Body($"Channel {_id}", types: ["BackupFailed", "RemediationOverdue"]))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await notifyOnly.PutAsJsonAsync($"/api/admin/notifications/webhooks/{key}", Body($"Channel {_id}", credentialKey: other))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await notifyOnly.PostAsJsonAsync("/api/admin/notifications/webhooks", Body($"Another {_id}"))).StatusCode);
            Assert.Equal(2, (await RowAsync(key)).NotificationTypeNames.Count);
        }
        finally
        {
            await connection.ExecuteAsync("""
                DELETE FROM web.identity_group_role_map WHERE AppRoleKey = @roleKey;
                DELETE FROM web.role_permission WHERE RoleKey = @roleKey;
                DELETE FROM web.app_role WHERE AppRoleKey = @roleKey;
                """, new { roleKey });
        }

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/admin/notifications/webhooks/{key}")).StatusCode);
        Assert.Null(await RowAsync(key));
    }
}
