namespace BlueTrack.Api.Models;

/// <summary>
/// D-432: web.notification_webhook -- a webhook that posts the notification types it picks, in one format. Its URL is
/// the password of a stored credential (the Secrets Store), never returned here.
/// </summary>
public sealed record NotificationWebhook
{
    public int WebhookKey { get; init; }
    public required string DisplayName { get; init; }
    public required string Format { get; init; }
    public int CredentialKey { get; init; }
    public string? CredentialName { get; init; }
    public bool IsActive { get; init; }
    public DateTime? LastPostedAt { get; init; }
    public string? LastOutcome { get; init; }
    public IReadOnlyList<string> NotificationTypeNames { get; init; } = [];
}

public sealed class SaveNotificationWebhookRequest
{
    public required string DisplayName { get; init; }
    public required string Format { get; init; }
    public int CredentialKey { get; init; }
    public bool IsActive { get; init; }
    public IReadOnlyList<string> NotificationTypeNames { get; init; } = [];
}

/// <summary>D-432: the three formats a webhook posts in.</summary>
public static class WebhookFormats
{
    public const string Json = "Json";
    public const string Teams = "Teams";
    public const string Slack = "Slack";
    public static readonly IReadOnlyList<string> All = [Json, Teams, Slack];
}
