namespace BlueTrack.Api.Models;

/// <summary>
/// Merges web.app_config and web.audit_config (both singleton tables) into
/// one shape for the Global Application Configuration admin page --
/// D-28 (idle timeout), D-57 (breadcrumb position), D-17 (exception ID
/// pattern), D-12/D-35 (audit retention / read-event logging).
/// </summary>
public sealed class GlobalApplicationConfig
{
    public int IdleTimeoutMinutes { get; init; }
    public required string BreadcrumbPosition { get; init; }
    public required string ExceptionIdPattern { get; init; }
    public int LockTimeoutMinutes { get; init; }
    public int? RetentionDays { get; init; }
    public bool LogReadEvents { get; init; }

    /// <summary>D-117: BACKUP DATABASE's TO DISK target directory for the Deployment page's Backup App button.</summary>
    public string? BackupFolder { get; init; }

    /// <summary>D-119 Phase D: which of the two candidate scoring algorithms usp_CalculateRiskScore dispatches to.</summary>
    public required string ActiveRiskAlgorithm { get; init; }

    /// <summary>
    /// Segregation of duties: when true, AccountProgressController.Update
    /// rejects linking a Risk Exception to an account if the current user
    /// is also that exception's ApprovedBy. Off by default -- some
    /// organizations don't have enough staff to separate the two roles.
    /// </summary>
    public bool EnforceRiskExceptionSegregationOfDuties { get; init; }

    /// <summary>D-426: how many approvals a new Risk Exception needs, 0 to 3 (0 = Active at once, created by an approver only).</summary>
    public int ExceptionApprovalsRequired { get; init; }

    /// <summary>D-426: whether a Rejected exception can be edited and sent back for approval.</summary>
    public bool RejectedExceptionsCanResubmit { get; init; }

    /// <summary>D-427: the days before an Active exception's review date its requester and approvers are reminded, as "30,7,1"; empty = none.</summary>
    public string ExceptionReminderDays { get; init; } = "";

    /// <summary>D-427: NotifyOnly (the Overdue Reviews digest only) or Reject (Rejected with reason Expiration after the grace period).</summary>
    public string ExceptionExpiryAction { get; init; } = "NotifyOnly";

    /// <summary>D-427: days past the review date before Reject applies, 0 to 90.</summary>
    public int ExceptionExpiryGraceDays { get; init; }

    /// <summary>D-427: the status an account linked to an exception rejected at expiry is given.</summary>
    public int? ExceptionExpiryAccountStatusKey { get; init; }

    /// <summary>D-427: the statuses ExceptionExpiryAccountStatusKey can be (every one but Risk Accepted / Excluded and Complete).</summary>
    public IReadOnlyList<DropdownOption> ExceptionExpiryAccountStatusOptions { get; set; } = [];

    // D-181 (Data Sources phase 2): when the nightly data feeds run, how
    // long their run history is kept, and the business hours inside which
    // Run now warns. Times are "HH:mm", server local time; BusinessDays is
    // comma-separated three-letter English day names ("Mon,Tue,...").
    public required string DataFeedRunTime { get; init; }
    public int DataFeedRunRetentionDays { get; init; }

    /// <summary>D-200: daily scheduled backup time ("HH:mm", server local time); null = off.</summary>
    public string? ScheduledBackupTime { get; init; }

    /// <summary>D-200: scheduled backup files older than this are deleted after each scheduled backup.</summary>
    public int ScheduledBackupRetentionDays { get; init; }

    /// <summary>D-434: when ScheduledBackupTime was last set (UTC); a backup missing for 25 hours is counted from here at most.</summary>
    public DateTime? ScheduledBackupTimeSetAt { get; init; }

    /// <summary>D-434: RESTORE VERIFYONLY after each scheduled backup.</summary>
    public bool VerifyScheduledBackups { get; init; }

    /// <summary>D-434: the anonymous status-only GET /api/health.</summary>
    public bool HealthEndpointEnabled { get; init; }
    public required string BusinessHoursStart { get; init; }
    public required string BusinessHoursEnd { get; init; }
    public required string BusinessDays { get; init; }

    /// <summary>D-182: the most accounts one Account Progress bulk edit may change.</summary>
    public int BulkEditMaxAccounts { get; init; }

    /// <summary>D-220: the most rows one report export (CSV or Excel) may hold.</summary>
    public int ExportMaxRows { get; init; }

    /// <summary>D-444: the largest scheduled report attached to its email, in MB (1 to 50); bigger ones are sent as a link.</summary>
    public int ScheduledReportMaxAttachmentMb { get; init; }

    /// <summary>D-444: the email domains a scheduled report may go to ("a.com, b.org"); null = only the subscriber's own address.</summary>
    public string? ScheduledReportRecipientDomains { get; init; }

    /// <summary>D-243: the expiry given to a new API key, in days (1 to 365).</summary>
    public int ApiKeyDefaultLifetimeDays { get; init; }

    /// <summary>D-243: the most requests one API key may make in a minute.</summary>
    public int ApiRateLimitPerMinute { get; init; }

    /// <summary>D-243: how many days before an API key expires its owner is reminded.</summary>
    public int ApiKeyReminderLeadDays { get; init; }

    /// <summary>D-243: how many days an expired API key is kept before it is deleted (0 = never).</summary>
    public int ApiKeyExpiredRetentionDays { get; init; }

    /// <summary>D-359: how many days the Progress Rules log (each run and each account a rule changed) is kept, 1 to 3650.</summary>
    public int ProgressRuleLogDays { get; init; }

    /// <summary>D-393: accounts deleted in their source this many days ago are removed (0 = never; else 30 to 3650).</summary>
    public int DeletedAccountRetentionDays { get; init; }

    /// <summary>D-393: daily history snapshots older than this many days are removed (0 = never; else 30 to 3650).</summary>
    public int HistoryRetentionDays { get; init; }

    /// <summary>D-393: Import and Load runs, import, backup and notification logs older than this many days are removed (0 = never; else 30 to 3650).</summary>
    public int RunLogRetentionDays { get; init; }

    /// <summary>D-294: the number and date format of emails and run summaries (a culture name, e.g. en-US).</summary>
    public string FormatCulture { get; init; } = Formatting.ServerTextCulture.DefaultName;

    // D-186: decommission and ignored-safe name patterns (Mode: Off / Prefix
    // / Suffix / Regex). RegexSupported is read-only: whether this SQL
    // Server can run Regex patterns (2025, compatibility level 170).
    public required string SafeDecomMode { get; init; }
    public string? SafeDecomValue { get; init; }
    public required string AccountDecomMode { get; init; }
    public string? AccountDecomValue { get; init; }
    public required string SafeIgnoreMode { get; init; }
    public string? SafeIgnoreValue { get; init; }
    public bool RegexSupported { get; init; }

    /// <summary>D-224: the address people open BlueTrack at (e.g. https://bluetrack.company.com); emails link to pages under it. Null = not set.</summary>
    public string? SiteUrl { get; init; }
}

public sealed class SaveGlobalApplicationConfigRequest
{
    public int IdleTimeoutMinutes { get; init; }
    public required string BreadcrumbPosition { get; init; }
    public required string ExceptionIdPattern { get; init; }
    public int LockTimeoutMinutes { get; init; }
    public int? RetentionDays { get; init; }
    public bool LogReadEvents { get; init; }
    public string? BackupFolder { get; init; }
    /// <summary>D-414: ignored: the algorithm is set on Admin > Risk Score > Algorithm. Kept so older callers' requests still bind.</summary>
    public string? ActiveRiskAlgorithm { get; init; }
    public bool EnforceRiskExceptionSegregationOfDuties { get; init; }

    /// <summary>D-426: null = unchanged.</summary>
    public int? ExceptionApprovalsRequired { get; init; }

    /// <summary>D-426: null = unchanged.</summary>
    public bool? RejectedExceptionsCanResubmit { get; init; }

    /// <summary>D-427: null = unchanged; "" = no reminders. Normalized by the controller before it is saved.</summary>
    public string? ExceptionReminderDays { get; set; }

    /// <summary>D-427: null = unchanged.</summary>
    public string? ExceptionExpiryAction { get; init; }

    /// <summary>D-427: null = unchanged.</summary>
    public int? ExceptionExpiryGraceDays { get; init; }

    /// <summary>D-427: null = unchanged.</summary>
    public int? ExceptionExpiryAccountStatusKey { get; init; }

    // D-181: optional, so a caller sending the older shape leaves these
    // settings as they are (null = unchanged), rather than resetting them.
    public string? DataFeedRunTime { get; init; }
    public int? DataFeedRunRetentionDays { get; init; }

    /// <summary>D-200: null = unchanged; "" = off; else "HH:mm".</summary>
    public string? ScheduledBackupTime { get; init; }

    /// <summary>D-200: null = unchanged.</summary>
    public int? ScheduledBackupRetentionDays { get; init; }

    /// <summary>D-434: null = unchanged.</summary>
    public bool? VerifyScheduledBackups { get; init; }

    /// <summary>D-434: null = unchanged.</summary>
    public bool? HealthEndpointEnabled { get; init; }

    public string? BusinessHoursStart { get; init; }
    public string? BusinessHoursEnd { get; init; }
    public string? BusinessDays { get; init; }

    /// <summary>D-182: null = unchanged.</summary>
    public int? BulkEditMaxAccounts { get; init; }

    /// <summary>D-220: null = unchanged.</summary>
    public int? ExportMaxRows { get; init; }

    /// <summary>D-444: null = unchanged.</summary>
    public int? ScheduledReportMaxAttachmentMb { get; init; }

    /// <summary>D-444: null = unchanged; "" = none. Settable: the controller saves the cleaned list.</summary>
    public string? ScheduledReportRecipientDomains { get; set; }

    /// <summary>D-243: null = unchanged.</summary>
    public int? ApiKeyDefaultLifetimeDays { get; init; }

    /// <summary>D-243: null = unchanged.</summary>
    public int? ApiRateLimitPerMinute { get; init; }

    /// <summary>D-243: null = unchanged.</summary>
    public int? ApiKeyReminderLeadDays { get; init; }

    /// <summary>D-243: null = unchanged.</summary>
    public int? ApiKeyExpiredRetentionDays { get; init; }

    /// <summary>D-359: null = unchanged.</summary>
    public int? ProgressRuleLogDays { get; init; }

    /// <summary>D-393: null = unchanged.</summary>
    public int? DeletedAccountRetentionDays { get; init; }

    /// <summary>D-393: null = unchanged.</summary>
    public int? HistoryRetentionDays { get; init; }

    /// <summary>D-393: null = unchanged.</summary>
    public int? RunLogRetentionDays { get; init; }

    /// <summary>D-294: null = unchanged; the controller stores the culture's own spelling of the name.</summary>
    public string? FormatCulture { get; set; }

    /// <summary>D-186: each pattern's Mode and Value; a null Mode leaves that pattern unchanged.</summary>
    public string? SafeDecomMode { get; init; }
    public string? SafeDecomValue { get; init; }
    public string? AccountDecomMode { get; init; }
    public string? AccountDecomValue { get; init; }
    public string? SafeIgnoreMode { get; init; }
    public string? SafeIgnoreValue { get; init; }

    /// <summary>
    /// D-224: null = unchanged; "" = not set; else an absolute https URL
    /// (http only for localhost). Settable: the controller replaces it with
    /// the normalized form (SiteLinks.TryNormalize) before saving.
    /// </summary>
    public string? SiteUrl { get; set; }
}
