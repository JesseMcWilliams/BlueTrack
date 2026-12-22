using Dapper;
using BlueTrack.Api.Formatting;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Data;

/// <summary>
/// web.app_config and web.audit_config are both singletons (exactly one
/// row each, seeded in 04_BlueTrack_Baseline_WebSchema.sql) -- merged into
/// one shape for the Global Application Configuration admin page.
/// </summary>
public sealed class AppConfigRepository(IDbConnectionFactory connectionFactory)
{
    public async Task<GlobalApplicationConfig> GetAsync()
    {
        using var connection = connectionFactory.Create();
        const string sql = """
            SELECT ac.IdleTimeoutMinutes, ac.BreadcrumbPosition, ac.ExceptionIdPattern, ac.LockTimeoutMinutes,
                   ac.BackupFolder, ac.ActiveRiskAlgorithm, ac.EnforceRiskExceptionSegregationOfDuties,
                   CAST(ac.ExceptionApprovalsRequired AS INT) AS ExceptionApprovalsRequired, ac.RejectedExceptionsCanResubmit,
                   ac.ExceptionReminderDays, ac.ExceptionExpiryAction, ac.ExceptionExpiryGraceDays, ac.ExceptionExpiryAccountStatusKey,
                   auc.RetentionDays, auc.LogReadEvents,
                   CONVERT(varchar(5), ac.DataFeedRunTime, 108) AS DataFeedRunTime, ac.DataFeedRunRetentionDays,
                   CONVERT(varchar(5), ac.ScheduledBackupTime, 108) AS ScheduledBackupTime, ac.ScheduledBackupRetentionDays,
                   ac.ScheduledBackupTimeSetAt, ac.VerifyScheduledBackups, ac.HealthEndpointEnabled,
                   CONVERT(varchar(5), ac.BusinessHoursStart, 108) AS BusinessHoursStart,
                   CONVERT(varchar(5), ac.BusinessHoursEnd, 108) AS BusinessHoursEnd, ac.BusinessDays,
                   ac.BulkEditMaxAccounts, ac.ExportMaxRows, ac.ApiKeyDefaultLifetimeDays, ac.ApiRateLimitPerMinute, ac.ApiKeyReminderLeadDays, ac.ApiKeyExpiredRetentionDays, ac.ProgressRuleLogDays,
                   ac.DeletedAccountRetentionDays, ac.HistoryRetentionDays, ac.RunLogRetentionDays,
                   ac.SafeDecomMode, ac.SafeDecomValue, ac.AccountDecomMode, ac.AccountDecomValue,
                   ac.SafeIgnoreMode, ac.SafeIgnoreValue, dbo.fn_RegexSupported() AS RegexSupported,
                   ac.SiteUrl, ac.FormatCulture, ac.ScheduledReportMaxAttachmentMb, ac.ScheduledReportRecipientDomains
            FROM web.app_config ac
            CROSS JOIN web.audit_config auc
            """;
        var config = await connection.QuerySingleAsync<GlobalApplicationConfig>(sql);
        ServerTextCulture.Set(config.FormatCulture);   // D-294
        config.ExceptionExpiryAccountStatusOptions = (await connection.QueryAsync<DropdownOption>(
            $"SELECT StatusKey AS [Key], StatusName AS [Name] FROM dbo.dim_progress_status WHERE StatusName NOT IN ({ExpiryExcludedStatusList}) ORDER BY StatusName")).AsList();   // D-427
        return config;
    }

    /// <summary>D-427: statuses an account can't be given when its exception is rejected at expiry.</summary>
    public static readonly string[] ExpiryExcludedStatuses = ["Risk Accepted / Excluded", "Complete"];
    private const string ExpiryExcludedStatusList = "N'Risk Accepted / Excluded', N'Complete'";

    /// <summary>D-427: whether <paramref name="statusKey"/> is a status an account can be given at expiry.</summary>
    public async Task<bool> IsExpiryAccountStatusAllowedAsync(int statusKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<int>(
            $"SELECT COUNT(*) FROM dbo.dim_progress_status WHERE StatusKey = @statusKey AND StatusName NOT IN ({ExpiryExcludedStatusList})",
            new { statusKey }) > 0;
    }

    /// <summary>D-224: the address the emails link to pages under; null when not set.</summary>
    public async Task<string?> GetSiteUrlAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<string?>("SELECT SiteUrl FROM web.app_config");
    }

    /// <summary>D-294: re-reads the installation's format culture into ServerTextCulture, before writing text for people.</summary>
    public async Task RefreshFormatCultureAsync()
    {
        using var connection = connectionFactory.Create();
        ServerTextCulture.Set(await connection.QuerySingleOrDefaultAsync<string?>("SELECT FormatCulture FROM web.app_config"));
    }

    /// <summary>D-434: whether the anonymous GET /api/health answers. Its one query is also the health probe.</summary>
    public async Task<bool> IsHealthEndpointEnabledAsync(CancellationToken cancellationToken = default)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<bool>(new CommandDefinition(
            "SELECT HealthEndpointEnabled FROM web.app_config", commandTimeout: 5, cancellationToken: cancellationToken));
    }

    /// <summary>D-243: the most requests one API key may make in a minute.</summary>
    public async Task<int> GetApiRateLimitPerMinuteAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<int>("SELECT ApiRateLimitPerMinute FROM web.app_config");
    }

    /// <summary>D-35/D-83: checked on every detail-view GET before logging a RecordViewed event.</summary>
    public async Task<bool> IsLogReadEventsEnabledAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<bool>("SELECT LogReadEvents FROM web.audit_config");
    }

    public async Task UpdateAsync(SaveGlobalApplicationConfigRequest request, int modifiedByUserKey)
    {
        using var connection = connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();

        await connection.ExecuteAsync("""
            UPDATE web.app_config
            SET IdleTimeoutMinutes = @IdleTimeoutMinutes, BreadcrumbPosition = @BreadcrumbPosition,
                ExceptionIdPattern = @ExceptionIdPattern, LockTimeoutMinutes = @LockTimeoutMinutes,
                BackupFolder = @BackupFolder,   -- D-414: ActiveRiskAlgorithm is saved by RiskDefaultsRepository.SetActiveRiskAlgorithmAsync
                EnforceRiskExceptionSegregationOfDuties = @EnforceRiskExceptionSegregationOfDuties,
                ExceptionApprovalsRequired = COALESCE(@ExceptionApprovalsRequired, ExceptionApprovalsRequired),   -- D-426
                RejectedExceptionsCanResubmit = COALESCE(@RejectedExceptionsCanResubmit, RejectedExceptionsCanResubmit),   -- D-426
                ExceptionReminderDays = COALESCE(@ExceptionReminderDays, ExceptionReminderDays),   -- D-427
                ExceptionExpiryAction = COALESCE(@ExceptionExpiryAction, ExceptionExpiryAction),
                ExceptionExpiryGraceDays = COALESCE(@ExceptionExpiryGraceDays, ExceptionExpiryGraceDays),
                ExceptionExpiryAccountStatusKey = COALESCE(@ExceptionExpiryAccountStatusKey, ExceptionExpiryAccountStatusKey),
                -- D-181: null = leave unchanged (older callers don't send these).
                DataFeedRunTime = COALESCE(CAST(@DataFeedRunTime AS time(0)), DataFeedRunTime),
                DataFeedRunRetentionDays = COALESCE(@DataFeedRunRetentionDays, DataFeedRunRetentionDays),
                -- D-200: null = unchanged, '' = off.
                -- D-434: when the time is set or changed (the old value is read here, before this UPDATE applies).
                ScheduledBackupTimeSetAt = CASE WHEN @ScheduledBackupTime IS NULL THEN ScheduledBackupTimeSetAt
                                                WHEN @ScheduledBackupTime = '' THEN NULL
                                                WHEN ScheduledBackupTime IS NULL OR ScheduledBackupTime <> CAST(@ScheduledBackupTime AS time(0)) THEN SYSUTCDATETIME()
                                                ELSE ScheduledBackupTimeSetAt END,
                ScheduledBackupTime = CASE WHEN @ScheduledBackupTime IS NULL THEN ScheduledBackupTime
                                           WHEN @ScheduledBackupTime = '' THEN NULL
                                           ELSE CAST(@ScheduledBackupTime AS time(0)) END,
                ScheduledBackupRetentionDays = COALESCE(@ScheduledBackupRetentionDays, ScheduledBackupRetentionDays),
                VerifyScheduledBackups = COALESCE(@VerifyScheduledBackups, VerifyScheduledBackups),   -- D-434
                HealthEndpointEnabled = COALESCE(@HealthEndpointEnabled, HealthEndpointEnabled),   -- D-434
                BusinessHoursStart = COALESCE(CAST(@BusinessHoursStart AS time(0)), BusinessHoursStart),
                BusinessHoursEnd = COALESCE(CAST(@BusinessHoursEnd AS time(0)), BusinessHoursEnd),
                BusinessDays = COALESCE(@BusinessDays, BusinessDays),
                BulkEditMaxAccounts = COALESCE(@BulkEditMaxAccounts, BulkEditMaxAccounts),
                ExportMaxRows = COALESCE(@ExportMaxRows, ExportMaxRows),   -- D-220
                ScheduledReportMaxAttachmentMb = COALESCE(@ScheduledReportMaxAttachmentMb, ScheduledReportMaxAttachmentMb),   -- D-444
                ScheduledReportRecipientDomains = CASE WHEN @ScheduledReportRecipientDomains IS NULL THEN ScheduledReportRecipientDomains
                                                       WHEN @ScheduledReportRecipientDomains = '' THEN NULL
                                                       ELSE @ScheduledReportRecipientDomains END,
                ApiKeyDefaultLifetimeDays = COALESCE(@ApiKeyDefaultLifetimeDays, ApiKeyDefaultLifetimeDays),   -- D-243
                ApiRateLimitPerMinute = COALESCE(@ApiRateLimitPerMinute, ApiRateLimitPerMinute),   -- D-243
                ApiKeyReminderLeadDays = COALESCE(@ApiKeyReminderLeadDays, ApiKeyReminderLeadDays),   -- D-243
                ApiKeyExpiredRetentionDays = COALESCE(@ApiKeyExpiredRetentionDays, ApiKeyExpiredRetentionDays),   -- D-243
                ProgressRuleLogDays = COALESCE(@ProgressRuleLogDays, ProgressRuleLogDays),   -- D-359
                DeletedAccountRetentionDays = COALESCE(@DeletedAccountRetentionDays, DeletedAccountRetentionDays),   -- D-393
                HistoryRetentionDays = COALESCE(@HistoryRetentionDays, HistoryRetentionDays),   -- D-393
                RunLogRetentionDays = COALESCE(@RunLogRetentionDays, RunLogRetentionDays),   -- D-393
                -- D-186: a pattern's value changes only when its mode is sent; Off clears it.
                SafeDecomValue = CASE WHEN @SafeDecomMode IS NULL THEN SafeDecomValue WHEN @SafeDecomMode = 'Off' THEN NULL ELSE @SafeDecomValue END,
                SafeDecomMode = COALESCE(@SafeDecomMode, SafeDecomMode),
                AccountDecomValue = CASE WHEN @AccountDecomMode IS NULL THEN AccountDecomValue WHEN @AccountDecomMode = 'Off' THEN NULL ELSE @AccountDecomValue END,
                AccountDecomMode = COALESCE(@AccountDecomMode, AccountDecomMode),
                SafeIgnoreValue = CASE WHEN @SafeIgnoreMode IS NULL THEN SafeIgnoreValue WHEN @SafeIgnoreMode = 'Off' THEN NULL ELSE @SafeIgnoreValue END,
                SafeIgnoreMode = COALESCE(@SafeIgnoreMode, SafeIgnoreMode),
                -- D-224: null = unchanged, '' = not set.
                SiteUrl = CASE WHEN @SiteUrl IS NULL THEN SiteUrl WHEN @SiteUrl = '' THEN NULL ELSE @SiteUrl END,
                FormatCulture = COALESCE(@FormatCulture, FormatCulture)   -- D-294
            """, new
        {
            request.IdleTimeoutMinutes,
            request.BreadcrumbPosition,
            request.ExceptionIdPattern,
            request.LockTimeoutMinutes,
            request.BackupFolder,
            request.EnforceRiskExceptionSegregationOfDuties,
            request.ExceptionApprovalsRequired,
            request.RejectedExceptionsCanResubmit,
            request.ExceptionReminderDays,
            request.ExceptionExpiryAction,
            request.ExceptionExpiryGraceDays,
            request.ExceptionExpiryAccountStatusKey,
            request.DataFeedRunTime,
            request.DataFeedRunRetentionDays,
            request.ScheduledBackupTime,
            request.ScheduledBackupRetentionDays,
            request.VerifyScheduledBackups,
            request.HealthEndpointEnabled,
            request.BusinessHoursStart,
            request.BusinessHoursEnd,
            request.BusinessDays,
            request.BulkEditMaxAccounts,
            request.ExportMaxRows,
            request.ScheduledReportMaxAttachmentMb,
            request.ScheduledReportRecipientDomains,
            request.ApiKeyDefaultLifetimeDays,
            request.ApiRateLimitPerMinute,
            request.ApiKeyReminderLeadDays,
            request.ApiKeyExpiredRetentionDays,
            request.ProgressRuleLogDays,
            request.DeletedAccountRetentionDays,
            request.HistoryRetentionDays,
            request.RunLogRetentionDays,
            request.SafeDecomMode,
            request.SafeDecomValue,
            request.AccountDecomMode,
            request.AccountDecomValue,
            request.SafeIgnoreMode,
            request.SafeIgnoreValue,
            request.SiteUrl,
            request.FormatCulture
        }, transaction);

        await connection.ExecuteAsync("""
            UPDATE web.audit_config
            SET RetentionDays = @RetentionDays, LogReadEvents = @LogReadEvents,
                ModifiedBy = @ModifiedByUserKey, ModifiedDate = SYSUTCDATETIME()
            """, new
        {
            request.RetentionDays,
            request.LogReadEvents,
            ModifiedByUserKey = modifiedByUserKey
        }, transaction);

        transaction.Commit();
    }
}
