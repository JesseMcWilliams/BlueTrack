using System.Globalization;
using BlueTrack.Api.Data;

namespace BlueTrack.Api.Notifications.Webhooks;

/// <summary>
/// D-432: posts a notification to the active webhooks that picked its type. A webhook's URL is its credential's
/// password (CredentialRepository, the Secrets Store), read at each post and only accepted as an https:// URL. Each
/// post with a DedupKey is claimed in web.notification_log as "&lt;DedupKey&gt;|webhook:&lt;key&gt;", so it goes out once
/// and, when it fails, is tried again next cycle, separately from the email and the other webhooks. Scoped: the
/// targets of a type are read once per notification cycle.
/// </summary>
public sealed class NotificationWebhookDispatcher(
    NotificationWebhookRepository webhookRepository,
    NotificationRepository notificationRepository,
    CredentialRepository credentialRepository,
    IWebhookPoster poster,
    TimeProvider timeProvider,
    ILogger<NotificationWebhookDispatcher> logger)
{
    private readonly Dictionary<string, IReadOnlyList<NotificationWebhookRepository.Target>> _targets = new(StringComparer.OrdinalIgnoreCase);

    public static string DedupKeyFor(string baseKey, int webhookKey) =>
        $"{baseKey}|webhook:{webhookKey.ToString(CultureInfo.InvariantCulture)}";

    public async Task<IReadOnlyList<NotificationWebhookRepository.Target>> TargetsAsync(string notificationTypeName)
    {
        if (!_targets.TryGetValue(notificationTypeName, out var targets))
        {
            targets = await webhookRepository.GetTargetsAsync(notificationTypeName);
            _targets[notificationTypeName] = targets;
        }
        return targets;
    }

    /// <summary>A result with a DedupKey: each webhook's post claimed, and the claim released when it fails.</summary>
    public async Task DeliverOnceAsync(NotificationWebhookRepository.Target target, string notificationTypeName, NotificationCheckResult result)
    {
        var claim = await notificationRepository.TryClaimAsync(notificationTypeName, DedupKeyFor(result.DedupKey!, target.WebhookKey),
            $"Webhook {target.DisplayName}: {result.Detail}");
        if (claim is null) return;
        if (await PostAsync(target, notificationTypeName, result.Subject, result.Body) is not null)
            await notificationRepository.ReleaseClaimAsync(claim.Value);
    }

    /// <summary>Posts once; returns null when it worked, otherwise what went wrong (also logged, and shown on the list).</summary>
    public async Task<string?> PostAsync(NotificationWebhookRepository.Target target, string notificationTypeName, string subject, string text)
    {
        string outcome;
        try
        {
            var (_, secret) = await credentialRepository.ResolveForUseAsync(target.CredentialKey);
            if (!Uri.TryCreate(secret.Trim(), UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
                throw new WebhookPostException("The webhook's credential doesn't hold an https:// URL as its password.");
            var json = WebhookPayloads.Build(target.Format, notificationTypeName, subject, text, timeProvider.GetUtcNow());
            await poster.PostAsync(url, json);
            await webhookRepository.RecordOutcomeAsync(target.WebhookKey, "OK");
            return null;
        }
        catch (WebhookPostException ex)
        {
            outcome = ex.Message;
        }
        catch (Exception ex)
        {
            // The credential couldn't be read (Secrets Store down, say). Its message is about the store, not the URL.
            outcome = $"Couldn't read the webhook's credential: {ex.Message}";
        }

        logger.LogWarning("Webhook {Webhook} ({NotificationType}) not posted: {Outcome}", target.DisplayName, notificationTypeName, outcome);
        await webhookRepository.RecordOutcomeAsync(target.WebhookKey, "Failed: " + outcome);
        return outcome;
    }
}
