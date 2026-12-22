using System.Globalization;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using BlueTrack.Api.Formatting;
using BlueTrack.Api.Models;
using BlueTrack.Api.Notifications;
using BlueTrack.Api.Reports;

namespace BlueTrack.Api.ScheduledReports;

/// <summary>
/// D-444: sends the scheduled reports that are due. Each runs as its subscriber,
/// with their roles, permissions and Safes as of their latest use of BlueTrack;
/// the result is kept on the subscription (LastResult, LastDetail), and the
/// subscriber is emailed when a run fails for a new reason. A mail-server failure
/// is tried again with a back-off (D-445): 5, 10, 20, 40, 80 and 160 minutes after
/// each failure, never past the next scheduled run.
/// </summary>
public sealed class ScheduledReportRunner(
    IServiceScopeFactory scopeFactory,
    ReportRequestRunner requestRunner,
    TimeProvider timeProvider,
    ILogger<ScheduledReportRunner> logger)
{
    public const string Sent = "Sent";
    public const string SentAsLink = "SentAsLink";
    public const string NotSignedIn = "NotSignedIn";
    public const string NoPermission = "NoPermission";
    public const string TooManyRows = "TooManyRows";
    public const string NotFound = "NotFound";
    public const string BadRecipients = "BadRecipients";
    public const string MailFailed = "MailFailed";
    public const string Failed = "Failed";

    public static readonly TimeSpan SignInWithin = TimeSpan.FromDays(30);
    public static readonly TimeSpan FirstRetryWait = TimeSpan.FromMinutes(5);
    public const int MaxRetries = 6;
    public const int BatchSize = 20;
    public static readonly SitePage ScheduledReportsPage = new("Scheduled reports", "/scheduled-reports");

    /// <summary>Sends what is due now; returns how many ran.</summary>
    public async Task<int> ProcessDueAsync(CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetLocalNow().DateTime;
        IReadOnlyList<ReportSubscription> due;
        using (var scope = scopeFactory.CreateScope())
        {
            due = await scope.ServiceProvider.GetRequiredService<ReportSubscriptionRepository>().GetDueAsync(now, BatchSize);
        }

        var ran = 0;
        foreach (var subscription in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await RunAsync(subscription, now, cancellationToken)) ran++;
        }
        return ran;
    }

    private async Task<bool> RunAsync(ReportSubscription subscription, DateTime now, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var services = scope.ServiceProvider;
        var repository = services.GetRequiredService<ReportSubscriptionRepository>();
        var next = ReportSchedule.Next(now, subscription.Frequency, TimeOnly.ParseExact(subscription.RunTime, "HH:mm", CultureInfo.InvariantCulture),
            subscription.RunDayOfWeek, subscription.RunDayOfMonth);
        if (!await repository.ClaimAsync(subscription.SubscriptionKey, subscription.NextRunAt, next)) return false;

        string result;
        string? detail;
        try
        {
            (result, detail) = await SendAsync(subscription, services, repository, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Scheduled report {SubscriptionKey} failed unexpectedly.", subscription.SubscriptionKey);
            (result, detail) = (Failed, "The report couldn't be built: " + ex.Message);
        }

        DateTime? retryAt = null, retryOf = null;
        var retryCount = 0;
        if (result == MailFailed)
        {
            (retryAt, retryCount) = NextRetry(now, subscription.RetryCount, next);
            if (retryAt is not null)
            {
                retryOf = subscription.RetryOf ?? subscription.NextRunAt;
                detail += $" Trying again in {(int)(retryAt.Value - now).TotalMinutes} minutes (retry {retryCount} of {MaxRetries}).";
            }
            else
            {
                detail += " No more retries: it is sent again at its next time.";
            }
        }

        // The subscriber hears about a failure once per reason; a mail failure can't be mailed.
        var notified = subscription.LastNotifiedResult;
        if (result is Sent or SentAsLink)
        {
            notified = null;
        }
        else if (result != MailFailed && result != notified)
        {
            await NotifySubscriberAsync(subscription, result, detail, services);
            notified = result;
        }

        await repository.RecordResultAsync(subscription.SubscriptionKey, now, result, detail, notified, retryAt, retryOf, retryCount);
        logger.LogInformation("Scheduled report {SubscriptionKey}: {Result}.", subscription.SubscriptionKey, result);
        return true;
    }

    private async Task<(string Result, string? Detail)> SendAsync(
        ReportSubscription subscription, IServiceProvider services, ReportSubscriptionRepository repository, CancellationToken cancellationToken)
    {
        var rights = await repository.GetRightsAsync(subscription.OwnerUserKey);
        if (rights is null || timeProvider.GetUtcNow().UtcDateTime - rights.CapturedAt > SignInWithin)
        {
            return (NotSignedIn, "The subscriber hasn't used BlueTrack for 30 days, so their scheduled reports wait until they next sign in.");
        }
        if (!rights.Permissions.Contains(Permissions.ScheduleReports, StringComparer.Ordinal))
        {
            return (NoPermission, "The subscriber no longer has the Schedule Reports permission.");
        }

        var config = await services.GetRequiredService<AppConfigRepository>().GetAsync();
        var recipients = RecipientRules.ParseRecipients(subscription.Recipients);
        if (RecipientRules.Check(recipients, RecipientRules.ParseDomains(config.ScheduledReportRecipientDomains), rights.Email) is { } recipientError)
        {
            return (BadRecipients, recipientError);
        }

        var response = await requestRunner.RunAsync(FeatureFor(rights, subscription.SubscriptionName), subscription.ExportPath, subscription.Query, subscription.Format, cancellationToken);
        switch (response.StatusCode)
        {
            case StatusCodes.Status200OK:
                break;
            case StatusCodes.Status401Unauthorized:
            case StatusCodes.Status403Forbidden:
                return (NoPermission, "The subscriber no longer has permission to this report.");
            case StatusCodes.Status404NotFound:
                return (NotFound, "The report isn't there any more.");
            case StatusCodes.Status400BadRequest when response.ProblemTitle == "Too many rows to export":
                return (TooManyRows, response.ProblemDetail ?? response.ProblemTitle);
            default:
                return (Failed, $"The report couldn't be built ({response.StatusCode}): {response.ProblemDetail ?? response.ProblemTitle ?? "no detail"}");
        }

        var siteUrl = await services.GetRequiredService<AppConfigRepository>().GetSiteUrlAsync();
        var page = new SitePage(subscription.ReportTitle, subscription.PagePath);
        var maxBytes = config.ScheduledReportMaxAttachmentMb * 1024L * 1024L;
        var asLink = response.Body.LongLength > maxBytes;
        var fileName = response.FileName ?? $"BlueTrack_Report.{subscription.Format}";

        var email = new NotificationEmail(subscription.SubscriptionName, siteUrl)
            .Paragraph($"{subscription.ReportTitle}, as of {timeProvider.GetLocalNow().DateTime.ToString("g", ServerTextCulture.Current)}.");
        email = asLink
            ? email.Paragraph($"The file ({Megabytes(response.Body.LongLength)} MB) is larger than the {config.ScheduledReportMaxAttachmentMb} MB that can be attached, so it isn't attached.")
                   .SeePage(page, "to see the report with the same filters and export it")
            : email.Paragraph($"The report is attached: {fileName}.")
                   .SeePage(page, "to see it with the same filters");
        email = email.Paragraph($"{rights.DisplayName ?? rights.ExternalIdentifier} scheduled this report in BlueTrack.");

        var attachments = asLink
            ? []
            : new[] { new EmailAttachment(fileName, subscription.Format == "csv" ? CsvReportWriter.ContentType : XlsxReportWriter.ContentType, response.Body) };
        try
        {
            await services.GetRequiredService<INotificationSender>().SendAsync(recipients, $"BlueTrack: {subscription.SubscriptionName}", email.Text, email.Html, attachments);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (MailFailed, "The email couldn't be sent: " + ex.Message + ".");
        }
        return asLink
            ? (SentAsLink, $"Sent to {recipients.Count} recipient(s) as a link: the file was {Megabytes(response.Body.LongLength)} MB.")
            : (Sent, $"Sent to {recipients.Count} recipient(s), {Megabytes(response.Body.LongLength)} MB attached.");
    }

    /// <summary>
    /// D-445: when to try a mail-server failure again, after <paramref name="retriesDone"/> retries of it:
    /// the wait doubles from five minutes, for at most <see cref="MaxRetries"/> retries, and never reaches
    /// the next scheduled run. Null = give up (the count goes back to 0 for the next run).
    /// </summary>
    public static (DateTime? RetryAt, int RetryCount) NextRetry(DateTime now, int retriesDone, DateTime nextScheduledRun)
    {
        if (retriesDone >= MaxRetries) return (null, 0);
        var retryAt = now + FirstRetryWait * Math.Pow(2, retriesDone);
        return retryAt < nextScheduledRun ? (retryAt, retriesDone + 1) : (null, 0);
    }

    public static ScheduledRunFeature FeatureFor(UserRightsSnapshot rights, string? subscriptionName) => new()
    {
        UserKey = rights.UserKey,
        ExternalIdentifier = rights.ExternalIdentifier,
        DisplayName = rights.DisplayName,
        Permissions = rights.Permissions,
        Roles = rights.Roles,
        SeesAllData = rights.SeesAllData,
        SubscriptionName = subscriptionName
    };

    private static string Megabytes(long bytes) => (bytes / 1024d / 1024d).ToString("0.0", CultureInfo.InvariantCulture);

    private async Task NotifySubscriberAsync(ReportSubscription subscription, string result, string? detail, IServiceProvider services)
    {
        try
        {
            var owner = await services.GetRequiredService<AppUserRepository>().GetByKeyAsync(subscription.OwnerUserKey);
            if (string.IsNullOrWhiteSpace(owner?.Email) || !RecipientRules.IsAddress(owner.Email.Trim())) return;
            var siteUrl = await services.GetRequiredService<AppConfigRepository>().GetSiteUrlAsync();
            var email = new NotificationEmail($"BlueTrack: your scheduled report '{subscription.SubscriptionName}' wasn't sent", siteUrl)
                .Paragraph(detail ?? result)
                .Paragraph(result == NotSignedIn
                    ? "Sign in to BlueTrack and it is sent again from its next time."
                    : "It is tried again at its next time. You hear about this again only if it fails for a different reason.")
                .SeePage(ScheduledReportsPage, "to change, pause or delete it");
            await services.GetRequiredService<INotificationSender>().SendAsync(
                [owner.Email.Trim()], $"BlueTrack: your scheduled report '{subscription.SubscriptionName}' wasn't sent", email.Text, email.Html);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not tell the subscriber that scheduled report {SubscriptionKey} failed.", subscription.SubscriptionKey);
        }
    }
}

/// <summary>D-444: checks every minute for scheduled reports that are due. Off with ScheduledReports:RunInBackground = false (the tests).</summary>
public sealed class ScheduledReportBackgroundService(
    ScheduledReportRunner runner, IConfiguration configuration, TimeProvider timeProvider, ILogger<ScheduledReportBackgroundService> logger) : BackgroundService
{
    private static readonly TimeSpan WakeInterval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("ScheduledReports:RunInBackground", true)) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(WakeInterval, timeProvider, stoppingToken);
                await runner.ProcessDueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Checking for scheduled reports failed -- trying again in a minute.");
            }
        }
    }
}
