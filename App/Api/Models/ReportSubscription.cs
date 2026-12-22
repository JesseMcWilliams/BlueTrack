namespace BlueTrack.Api.Models;

/// <summary>D-444: a scheduled report (web.report_subscription). Times are server local time.</summary>
public sealed class ReportSubscription
{
    public int SubscriptionKey { get; init; }
    public int OwnerUserKey { get; init; }
    public string? OwnerName { get; init; }
    public required string SubscriptionName { get; init; }
    public required string ReportTitle { get; init; }
    public required string ExportPath { get; init; }
    /// <summary>The page's filters and sort, as a query string without "?" or format.</summary>
    public required string Query { get; init; }
    /// <summary>The page in BlueTrack with the same filters, from the site root (/reports/...?...).</summary>
    public required string PagePath { get; init; }
    public required string Format { get; init; }
    public required string Frequency { get; init; }
    /// <summary>HH:mm.</summary>
    public required string RunTime { get; init; }
    public int? RunDayOfWeek { get; init; }
    public int? RunDayOfMonth { get; init; }
    public required string Recipients { get; init; }
    public bool IsPaused { get; init; }
    public DateTime NextRunAt { get; init; }
    public DateTime? RetryOf { get; init; }
    /// <summary>D-445: the retries the pending mail-server failure has had (0 when none is pending).</summary>
    public int RetryCount { get; init; }
    public DateTime? LastRunAt { get; init; }
    public string? LastResult { get; init; }
    public string? LastDetail { get; init; }
    public string? LastNotifiedResult { get; init; }
    public DateTime CreatedDate { get; init; }
}

public sealed class SaveReportSubscriptionRequest
{
    public string? SubscriptionName { get; init; }
    public string? ReportTitle { get; init; }
    public string? ExportPath { get; init; }
    public string? Query { get; init; }
    public string? PagePath { get; init; }
    public string? Format { get; init; }
    public string? Frequency { get; init; }
    public string? RunTime { get; init; }
    public int? RunDayOfWeek { get; init; }
    public int? RunDayOfMonth { get; init; }
    public string? Recipients { get; init; }
}

/// <summary>D-444: what the subscribe form needs to know.</summary>
public sealed class ReportSubscriptionRules
{
    public required IReadOnlyList<string> AllowedDomains { get; init; }
    public string? OwnEmail { get; init; }
    public int MaxAttachmentMb { get; init; }
    public int MaxRecipients { get; init; }
}

/// <summary>D-444: a user's roles and permissions as of their latest use of BlueTrack (web.user_rights_snapshot).</summary>
public sealed class UserRightsSnapshot
{
    public int UserKey { get; init; }
    public required string ExternalIdentifier { get; init; }
    public string? DisplayName { get; init; }
    public string? Email { get; init; }
    public required string RoleNames { get; init; }
    public required string PermissionNames { get; init; }
    public bool SeesAllData { get; init; }
    public DateTime CapturedAt { get; init; }

    public IReadOnlyList<string> Roles => Split(RoleNames);
    public IReadOnlyList<string> Permissions => Split(PermissionNames);

    private static List<string> Split(string value) => value.Split('|', StringSplitOptions.RemoveEmptyEntries).ToList();
}
