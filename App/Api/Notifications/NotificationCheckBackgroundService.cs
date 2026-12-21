using System.Runtime.ExceptionServices;
using BlueTrack.Api.Data;
using BlueTrack.Api.Ldap;
using BlueTrack.Api.Notifications.Webhooks;

namespace BlueTrack.Api.Notifications;

/// <summary>
/// Design_Notifications.md, D-115: runs every registered INotificationCheck
/// on a timer. D-222: every 5 minutes (it was daily), so an Import and Load
/// failure is emailed within about 5 minutes; the scheduled digests decide
/// for themselves whether they're due, and each check is skipped while its
/// type is disabled. A background service inside BlueTrack.Api itself, not SQL
/// Server Database Mail -- the user's explicit choice, so SMTP settings
/// stay admin-UI-editable (web.notification_config) instead of living in
/// msdb's own system tables.
///
/// Each check gets its own scope (IServiceScopeFactory) since
/// NotificationRepository/INotificationCheck implementations depend on
/// Scoped services (IDbConnectionFactory-backed repositories) -- a
/// BackgroundService itself is a Singleton and can't depend on Scoped
/// services directly.
/// </summary>
public sealed class NotificationCheckBackgroundService(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<NotificationCheckBackgroundService> logger) : BackgroundService
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await RunOnceAsync(stoppingToken);

            try
            {
                await Task.Delay(CheckInterval, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                // Expected on shutdown.
            }
        }
    }

    /// <summary>One cycle: every enabled check, each result sent and logged. Public for tests.</summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var checks = scope.ServiceProvider.GetServices<INotificationCheck>();
        var repository = scope.ServiceProvider.GetRequiredService<NotificationRepository>();
        var sender = scope.ServiceProvider.GetRequiredService<INotificationSender>();
        var recipientResolver = scope.ServiceProvider.GetRequiredService<NotificationRecipientResolver>();
        var webhooks = scope.ServiceProvider.GetRequiredService<NotificationWebhookDispatcher>();
        // D-294: the emails use the installation's number and date format as it is now.
        if (scope.ServiceProvider.GetService<AppConfigRepository>() is { } appConfig) await appConfig.RefreshFormatCultureAsync();

        foreach (var check in checks)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            try
            {
                if (!await repository.IsEnabledAsync(check.NotificationTypeName))
                {
                    continue;
                }

                foreach (var result in await check.EvaluateAsync())
                {
                    await DeliverAsync(check, result, repository, sender, recipientResolver, webhooks);
                }
            }
            catch (Exception ex)
            {
                // One check failing (e.g. SMTP unreachable) must not stop the
                // others from running, and must not crash this background
                // service -- it just tries again next cycle.
                logger.LogError(ex, "Notification check {NotificationType} failed.", check.NotificationTypeName);
            }
        }
    }

    /// <summary>
    /// The email, then (D-432) each webhook that picked the type, for a result meant for the type's whole audience.
    /// A failed email is thrown after the webhooks have had their turn, so the check's later results wait for the next
    /// cycle as before; a failed webhook is logged and recorded on its row, never thrown.
    /// </summary>
    private async Task DeliverAsync(INotificationCheck check, NotificationCheckResult result, NotificationRepository repository,
        INotificationSender sender, NotificationRecipientResolver recipientResolver, NotificationWebhookDispatcher webhooks)
    {
        var type = check.NotificationTypeName;
        var targets = result.GoesToWebhooks ? await webhooks.TargetsAsync(type) : [];

        if (result.DedupKey is null)
        {
            if (await repository.WasSentRecentlyAsync(type, check.Cooldown))
            {
                return;
            }

            var recipients = result.Recipients ?? await recipientResolver.ResolveAsync(type);
            if (recipients.Count == 0 && targets.Count == 0)
            {
                logger.LogWarning("Notification {NotificationType} triggered but no recipients are configured -- not sent.", type);
                return;
            }

            // With a cooldown, the email and the webhooks go together: logged once when any of them worked.
            var delivered = false;
            ExceptionDispatchInfo? emailFailure = null;
            if (recipients.Count > 0)
            {
                try
                {
                    await sender.SendAsync(recipients, result.Subject, result.Body, result.HtmlBody);
                    delivered = true;
                }
                catch (Exception ex)
                {
                    emailFailure = ExceptionDispatchInfo.Capture(ex);
                }
            }
            foreach (var target in targets)
            {
                if (await webhooks.PostAsync(target, type, result.Subject, result.Body) is null) delivered = true;
            }
            if (delivered) await repository.RecordSentAsync(type, result.Detail);
            emailFailure?.Throw();
            return;
        }

        // D-222: claim first, so this run/day/week goes out once; release the
        // claim if it can't be sent, so the next cycle tries again.
        ExceptionDispatchInfo? failure = null;
        var claim = await repository.TryClaimAsync(type, result.DedupKey, result.Detail);
        if (claim is not null)
        {
            try
            {
                var recipients = result.Recipients ?? await recipientResolver.ResolveAsync(type);
                if (recipients.Count == 0)
                {
                    if (targets.Count == 0)
                        logger.LogWarning("Notification {NotificationType} ({DedupKey}) triggered but no recipients are configured -- not sent.", type, result.DedupKey);
                    await repository.ReleaseClaimAsync(claim.Value);
                }
                else
                {
                    await sender.SendAsync(recipients, result.Subject, result.Body, result.HtmlBody);
                }
            }
            catch (Exception ex)
            {
                await repository.ReleaseClaimAsync(claim.Value);
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        }

        foreach (var target in targets)
        {
            await webhooks.DeliverOnceAsync(target, type, result);
        }
        failure?.Throw();
    }
}
