using System.Net;
using System.Net.Http.Json;
using System.Text;
using BlueTrack.Api.Models;
using BlueTrack.Api.Notifications;
using BlueTrack.Api.ScheduledReports;
using BlueTrack.Api.Tests.Integration;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// D-444: scheduled reports. ScheduleReports (Analyst, Admin) subscribes to an export the subscriber may run; a run
/// requests that export in process as the subscriber, with their rights as of their latest use of BlueTrack, and emails
/// it. The test's recipients are at bluetrack.test, set as the one allowed domain for the test's length.
/// </summary>
public class ReportSubscriptionsTests : IClassFixture<BlueTrackWebApplicationFactory>, IAsyncLifetime
{
    private const string Domain = "bluetrack.test";
    private const string ExportPath = "/api/account-progress/export";
    private readonly WebApplicationFactory<Program> _factory;
    private readonly CapturingSender _sender = new();
    private readonly string _tag = $"rs{Guid.NewGuid():N}"[..12];
    private string? _domainsBefore;

    public ReportSubscriptionsTests(BlueTrackWebApplicationFactory factory)
    {
        _factory = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<INotificationSender>();
            services.AddSingleton<INotificationSender>(_sender);
        }));
    }

    private sealed class CapturingSender : INotificationSender
    {
        public sealed record Message(IReadOnlyList<string> To, string Subject, string Body, IReadOnlyList<EmailAttachment> Attachments);
        private readonly List<Message> _messages = [];
        public int FailTimes { get; set; }
        public IReadOnlyList<Message> Messages { get { lock (_messages) return _messages.ToList(); } }

        public Task SendAsync(IReadOnlyList<string> toAddresses, string subject, string body, string? htmlBody = null) =>
            SendAsync(toAddresses, subject, body, htmlBody, []);

        public Task SendAsync(IReadOnlyList<string> toAddresses, string subject, string body, string? htmlBody, IReadOnlyList<EmailAttachment> attachments)
        {
            if (FailTimes > 0)
            {
                FailTimes--;
                throw new InvalidOperationException("SMTP down (test)");
            }
            lock (_messages) _messages.Add(new Message(toAddresses, subject, body, attachments));
            return Task.CompletedTask;
        }
    }

    private HttpClient Client(string user)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, user);
        return client;
    }

    public async Task InitializeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        _domainsBefore = await connection.QuerySingleAsync<string?>("SELECT ScheduledReportRecipientDomains FROM web.app_config");
        await connection.ExecuteAsync("UPDATE web.app_config SET ScheduledReportRecipientDomains = @Domain", new { Domain });
    }

    public async Task DisposeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("""
            DELETE FROM web.report_subscription WHERE SubscriptionName LIKE @tag;
            UPDATE web.app_config SET ScheduledReportRecipientDomains = @domains;
            """, new { tag = $"%{_tag}%", domains = _domainsBefore });
    }

    private object Body(string name, string exportPath = ExportPath, string query = "format=csv&sort=accountName", string pagePath = "/accounts?sort=accountName",
        string recipients = "team@" + Domain, string frequency = "Daily", int? dayOfWeek = null, int? dayOfMonth = null) => new
    {
        subscriptionName = $"{name} {_tag}",
        reportTitle = "Account Progress",
        exportPath,
        query,
        pagePath,
        format = "csv",
        frequency,
        runTime = "06:30",
        runDayOfWeek = dayOfWeek,
        runDayOfMonth = dayOfMonth,
        recipients
    };

    private async Task<ReportSubscription> CreateAsync(string name, string user = "TestUser.Analyst")
    {
        var response = await Client(user).PostAsJsonAsync("/api/report-subscriptions", Body(name));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ReportSubscription>())!;
    }

    private static async Task<int> UserKeyAsync(string user)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        return await connection.QuerySingleAsync<int>("SELECT UserKey FROM web.app_user WHERE ExternalIdentifier = @user", new { user });
    }

    /// <summary>Makes the subscription due and runs every due subscription, as the background service would.</summary>
    private async Task<ReportSubscription> RunAsync(int subscriptionKey, string? sql = null, object? parameters = null)
    {
        await using (var connection = new SqlConnection(TestDatabase.ConnectionString))
        {
            await connection.ExecuteAsync("UPDATE web.report_subscription SET NextRunAt = DATEADD(MINUTE, -1, GETDATE()) WHERE SubscriptionKey = @subscriptionKey", new { subscriptionKey });
            if (sql is not null) await connection.ExecuteAsync(sql, parameters);
        }
        Assert.True(await _factory.Services.GetRequiredService<ScheduledReportRunner>().ProcessDueAsync() >= 1);
        return (await Client("TestUser.Analyst").GetFromJsonAsync<ReportSubscription>($"/api/report-subscriptions/{subscriptionKey}"))!;
    }

    [Fact]
    public async Task Create_NeedsScheduleReports_AnExportTheSubscriberMayRun_AndAllowedRecipients()
    {
        var analyst = Client("TestUser.Analyst");
        Assert.Equal(HttpStatusCode.Forbidden, (await Client("TestUser.Viewer").PostAsJsonAsync("/api/report-subscriptions", Body("viewer"))).StatusCode);

        // Analyst lacks ViewDiscoveredAccounts: the in-process check, as them, is refused.
        var noPermission = await analyst.PostAsJsonAsync("/api/report-subscriptions", Body("discovered", exportPath: "/api/reports/discovered-accounts/export", query: ""));
        Assert.Equal(HttpStatusCode.Forbidden, noPermission.StatusCode);

        foreach (var (path, page, recipients) in new[]
        {
            ("/api/goals/export", "/goals", "a@" + Domain),            // looks like an export, isn't one
            ("/api/../admin/export", "/x", "a@" + Domain),             // not a plain path
            (ExportPath, "//elsewhere.example/x", "a@" + Domain),      // the page must be on this site
            (ExportPath, "/accounts", "a@elsewhere.example")           // not an allowed domain
        })
        {
            var refused = await analyst.PostAsJsonAsync("/api/report-subscriptions", Body("bad", exportPath: path, pagePath: page, recipients: recipients));
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        var created = await CreateAsync("Weekly accounts");
        Assert.Equal("sort=accountName", created.Query);
        Assert.Equal("Daily", created.Frequency);
        Assert.Equal("06:30", created.RunTime);
        Assert.Equal("team@" + Domain, created.Recipients);
        Assert.False(created.IsPaused);
        Assert.True(created.NextRunAt > DateTime.Now && created.NextRunAt <= DateTime.Now.AddDays(1));

        var rules = await analyst.GetFromJsonAsync<ReportSubscriptionRules>("/api/report-subscriptions/rules");
        Assert.Equal([Domain], rules!.AllowedDomains);
        Assert.Equal(20, rules.MaxRecipients);
    }

    [Fact]
    public async Task OwnerEditsPausesAndDeletes_OthersCannot_AnAdministratorSeesAndStopsIt()
    {
        var created = await CreateAsync("Owned");
        var key = created.SubscriptionKey;
        var analyst = Client("TestUser.Analyst");
        var admin = Client("TestUser.Admin");

        Assert.Equal(HttpStatusCode.NotFound, (await Client("TestUser.Approver").GetAsync($"/api/report-subscriptions/{key}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client("TestUser.Approver").DeleteAsync($"/api/report-subscriptions/{key}")).StatusCode);
        Assert.DoesNotContain(await Client("TestUser.Approver").GetFromJsonAsync<List<ReportSubscription>>("/api/report-subscriptions") ?? [], s => s.SubscriptionKey == key);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client("TestUser.Viewer").GetAsync("/api/report-subscriptions?all=true")).StatusCode);

        var everyone = await admin.GetFromJsonAsync<List<ReportSubscription>>("/api/report-subscriptions?all=true");
        Assert.Contains(everyone!, s => s.SubscriptionKey == key && s.OwnerName != null);
        Assert.DoesNotContain(await admin.GetFromJsonAsync<List<ReportSubscription>>("/api/report-subscriptions") ?? [], s => s.SubscriptionKey == key);
        // Only the owner edits or sends it.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync($"/api/report-subscriptions/{key}", Body("taken over"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/report-subscriptions/{key}/send-now", null)).StatusCode);

        var paused = await (await admin.PostAsync($"/api/report-subscriptions/{key}/pause", null)).Content.ReadFromJsonAsync<ReportSubscription>();
        Assert.True(paused!.IsPaused);
        Assert.Equal(HttpStatusCode.Conflict, (await analyst.PostAsync($"/api/report-subscriptions/{key}/send-now", null)).StatusCode);
        var resumed = await (await analyst.PostAsync($"/api/report-subscriptions/{key}/resume", null)).Content.ReadFromJsonAsync<ReportSubscription>();
        Assert.False(resumed!.IsPaused);

        var edit = await analyst.PutAsJsonAsync($"/api/report-subscriptions/{key}",
            Body("Renamed", exportPath: "/api/reports/risk-score/export", frequency: "Weekly", dayOfWeek: 1));
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        var edited = (await edit.Content.ReadFromJsonAsync<ReportSubscription>())!;
        Assert.StartsWith("Renamed", edited.SubscriptionName);
        Assert.Equal("Weekly", edited.Frequency);
        Assert.Equal(1, edited.RunDayOfWeek);
        Assert.Equal(DayOfWeek.Monday, edited.NextRunAt.DayOfWeek);
        Assert.Equal(ExportPath, edited.ExportPath);   // the report itself stays as subscribed

        var sendNow = await (await analyst.PostAsync($"/api/report-subscriptions/{key}/send-now", null)).Content.ReadFromJsonAsync<ReportSubscription>();
        Assert.True(sendNow!.NextRunAt <= DateTime.Now.AddSeconds(5));

        Assert.Equal(HttpStatusCode.NoContent, (await analyst.DeleteAsync($"/api/report-subscriptions/{key}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await analyst.GetAsync($"/api/report-subscriptions/{key}")).StatusCode);

        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var audited = (await connection.QueryAsync<string>("""
            SELECT e.Detail FROM web.audit_event e
            WHERE e.EntityName = 'report_subscription' AND e.EntityKey = @key ORDER BY e.AuditEventKey
            """, new { key = key.ToString() })).ToList();
        Assert.Collection(audited,
            d => Assert.Contains("created", d), d => Assert.Contains("paused", d), d => Assert.Contains("resumed", d),
            d => Assert.Contains("changed", d), d => Assert.Contains("deleted", d));
    }

    [Fact]
    public async Task Run_EmailsTheExport_BuiltAsTheSubscriber_AndAuditsIt()
    {
        var created = await CreateAsync("Daily accounts");
        var ran = await RunAsync(created.SubscriptionKey);

        Assert.Equal(ScheduledReportRunner.Sent, ran.LastResult);
        Assert.NotNull(ran.LastRunAt);
        Assert.True(ran.NextRunAt > DateTime.Now);
        var message = Assert.Single(_sender.Messages, m => m.Subject.Contains(_tag));
        Assert.Equal(["team@" + Domain], message.To);
        var attachment = Assert.Single(message.Attachments);
        Assert.EndsWith(".csv", attachment.FileName);
        Assert.Contains("Account", Encoding.UTF8.GetString(attachment.Content).Split('\n')[0]);
        Assert.Contains("In BlueTrack, open Account Progress", message.Body);   // a link too, once the Site URL is set

        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var audit = await connection.QuerySingleAsync<(int PerformedByUserKey, string Detail)>("""
            SELECT TOP 1 PerformedByUserKey, Detail FROM web.audit_event e
            JOIN web.dim_audit_event_type t ON t.AuditEventTypeKey = e.AuditEventTypeKey
            WHERE t.EventTypeName = 'ReportExport' ORDER BY e.AuditEventKey DESC
            """);
        Assert.Equal(await UserKeyAsync("TestUser.Analyst"), audit.PerformedByUserKey);
        Assert.Contains($"by the scheduled report 'Daily accounts {_tag}'", audit.Detail);
    }

    [Fact]
    public async Task Run_SeesOnlyTheSubscribersSafes_AsOfTheirLatestUse()
    {
        var created = await CreateAsync("Scoped accounts");
        var analystKey = await UserKeyAsync("TestUser.Analyst");
        await RunAsync(created.SubscriptionKey);
        var allRows = Encoding.UTF8.GetString(_sender.Messages[^1].Attachments[0].Content).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        Assert.True(allRows > 1, "The test database should hold accounts the Analyst sees.");

        // Scoped, with no Safes of their own: only the header row.
        await using (var connection = new SqlConnection(TestDatabase.ConnectionString))
        {
            await connection.ExecuteAsync("DELETE FROM web.user_safe_scope WHERE UserKey = @analystKey", new { analystKey });
        }
        var ran = await RunAsync(created.SubscriptionKey, "UPDATE web.user_rights_snapshot SET SeesAllData = 0 WHERE UserKey = @analystKey", new { analystKey });
        Assert.Equal(ScheduledReportRunner.Sent, ran.LastResult);
        var scopedRows = Encoding.UTF8.GetString(_sender.Messages[^1].Attachments[0].Content).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        Assert.True(scopedRows < allRows, $"scoped {scopedRows} rows, all {allRows}");
    }

    [Fact]
    public async Task Run_Waits_WhenTheSubscriberHasntSignedInFor30Days_AndTellsThemOnce()
    {
        var created = await CreateAsync("Waiting");
        var analystKey = await UserKeyAsync("TestUser.Analyst");
        const string stale = """
            UPDATE web.user_rights_snapshot SET CapturedAt = DATEADD(DAY, -31, SYSUTCDATETIME()) WHERE UserKey = @analystKey;
            UPDATE web.app_user SET Email = 'analyst@bluetrack.test' WHERE UserKey = @analystKey;
            """;

        var first = await RunAsync(created.SubscriptionKey, stale, new { analystKey });
        Assert.Equal(ScheduledReportRunner.NotSignedIn, first.LastResult);
        var second = await RunAsync(created.SubscriptionKey, stale, new { analystKey });
        Assert.Equal(ScheduledReportRunner.NotSignedIn, second.LastResult);

        Assert.DoesNotContain(_sender.Messages, m => m.To.Contains("team@" + Domain));
        var told = Assert.Single(_sender.Messages, m => m.Subject.Contains(_tag));
        Assert.Equal(["analyst@bluetrack.test"], told.To);
        Assert.Contains("wasn't sent", told.Subject);
    }

    [Fact]
    public async Task Run_Stops_WhenTheSubscriberLostTheReportsPermission_OrScheduleReports()
    {
        var created = await CreateAsync("Lost permission");
        var analystKey = await UserKeyAsync("TestUser.Analyst");

        var noReport = await RunAsync(created.SubscriptionKey,
            "UPDATE web.user_rights_snapshot SET PermissionNames = 'ScheduleReports' WHERE UserKey = @analystKey", new { analystKey });
        Assert.Equal(ScheduledReportRunner.NoPermission, noReport.LastResult);
        Assert.Contains("permission to this report", noReport.LastDetail);

        var noSchedule = await RunAsync(created.SubscriptionKey,
            "UPDATE web.user_rights_snapshot SET PermissionNames = 'ViewDashboard' WHERE UserKey = @analystKey", new { analystKey });
        Assert.Equal(ScheduledReportRunner.NoPermission, noSchedule.LastResult);
        Assert.Contains("Schedule Reports", noSchedule.LastDetail);
        Assert.DoesNotContain(_sender.Messages, m => m.To.Contains("team@" + Domain));
    }

    [Fact]
    public async Task Run_AMailServerFailure_IsRetriedWithABackOff_AndSentWhenTheServerIsBack()
    {
        var created = await CreateAsync("Mail down");
        _sender.FailTimes = 3;
        DateTime? firstDue = null;
        foreach (var (retry, minutes) in new[] { (1, 5), (2, 10), (3, 20) })
        {
            var failed = await RunAsync(created.SubscriptionKey);
            Assert.Equal(ScheduledReportRunner.MailFailed, failed.LastResult);
            Assert.Equal(retry, failed.RetryCount);
            Assert.InRange(failed.NextRunAt, DateTime.Now.AddMinutes(minutes - 1), DateTime.Now.AddMinutes(minutes + 1));
            Assert.Contains($"retry {retry} of 6", failed.LastDetail);
            firstDue ??= failed.RetryOf;
            Assert.Equal(firstDue, failed.RetryOf);   // kept as when it first fell due
        }
        Assert.DoesNotContain(_sender.Messages, m => m.Subject.Contains(_tag));

        var sent = await RunAsync(created.SubscriptionKey);
        Assert.Equal(ScheduledReportRunner.Sent, sent.LastResult);
        Assert.Equal(0, sent.RetryCount);
        Assert.Null(sent.RetryOf);
        Assert.True(sent.NextRunAt > DateTime.Now.AddHours(1));
        Assert.Single(_sender.Messages, m => m.Subject.Contains(_tag));
    }

    [Fact]
    public async Task Run_AfterSixRetries_GivesUpUntilTheNextScheduledRun()
    {
        var created = await CreateAsync("Mail still down");
        _sender.FailTimes = 1;
        var ran = await RunAsync(created.SubscriptionKey,
            "UPDATE web.report_subscription SET RetryCount = 6, RetryOf = DATEADD(HOUR, -5, GETDATE()) WHERE SubscriptionKey = @key", new { key = created.SubscriptionKey });

        Assert.Equal(ScheduledReportRunner.MailFailed, ran.LastResult);
        Assert.Equal(0, ran.RetryCount);
        Assert.Null(ran.RetryOf);
        Assert.Contains("No more retries", ran.LastDetail);
        Assert.True(ran.NextRunAt > DateTime.Now.AddHours(1));   // the daily 06:30 run, not a retry
    }

    [Fact]
    public async Task Settings_RefuseABadDomain_AndShowBothSettings()
    {
        var admin = Client("TestUser.Admin");
        var refused = await admin.PutAsJsonAsync("/api/admin/configuration", new { scheduledReportRecipientDomains = "example.com, not a domain!" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var tooBig = await admin.PutAsJsonAsync("/api/admin/configuration", new { scheduledReportMaxAttachmentMb = 51 });
        Assert.Equal(HttpStatusCode.BadRequest, tooBig.StatusCode);

        var config = await admin.GetFromJsonAsync<GlobalApplicationConfig>("/api/admin/configuration");
        Assert.Equal(10, config!.ScheduledReportMaxAttachmentMb);
        Assert.Equal(Domain, config.ScheduledReportRecipientDomains);
    }
}
