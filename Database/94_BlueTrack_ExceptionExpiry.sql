/* ============================================================================
   94_BlueTrack_ExceptionExpiry.sql

   RUN THIS AFTER 01-93. Guarded -- safe to re-run.

   D-427: Risk Exception reminders and what happens at expiry (the feature
   gaps plan, step 7).
   - web.app_config.ExceptionReminderDays (default '30,7,1'): the days before
     an Active exception's review date on which its requester and approvers
     are emailed (notification type RiskExceptionReminders, at the daily
     digest time). Empty = no reminders.
   - web.app_config.ExceptionExpiryAction (default 'NotifyOnly'): what
     happens to an Active exception still past its review date after the
     grace period. NotifyOnly keeps the old behaviour (the Overdue Reviews
     digest); Reject sets it to Rejected with reason Expiration and moves
     every account linked to it to ExceptionExpiryAccountStatusKey.
   - web.app_config.ExceptionExpiryGraceDays (default 7, 0 to 90).
   - web.app_config.ExceptionExpiryAccountStatusKey (default In Progress).
   - The 'BlueTrack Risk Exceptions (system)' user, which the rejection at
     expiry is attributed to (nobody can sign in as it: S-1-0-0-exceptions
     is no real Windows SID).
   - Notification type RiskExceptionReminders, off until an administrator
     turns it on (as every other type).
   - The Expired status is retired: an exception marked Expired becomes
     Rejected with reason Expiration (its accounts are left as they are),
     and the status row is removed.
   ============================================================================ */
USE $DatabaseName$;
GO

IF COL_LENGTH('web.app_config', 'ExceptionReminderDays') IS NULL
    ALTER TABLE web.app_config ADD
        ExceptionReminderDays NVARCHAR(100) NOT NULL CONSTRAINT DF_app_config_ExceptionReminderDays DEFAULT N'30,7,1';
GO
IF COL_LENGTH('web.app_config', 'ExceptionExpiryAction') IS NULL
    ALTER TABLE web.app_config ADD
        ExceptionExpiryAction NVARCHAR(20) NOT NULL CONSTRAINT DF_app_config_ExceptionExpiryAction DEFAULT N'NotifyOnly'
            CONSTRAINT CK_app_config_ExceptionExpiryAction CHECK (ExceptionExpiryAction IN (N'NotifyOnly', N'Reject'));
GO
IF COL_LENGTH('web.app_config', 'ExceptionExpiryGraceDays') IS NULL
    ALTER TABLE web.app_config ADD
        ExceptionExpiryGraceDays INT NOT NULL CONSTRAINT DF_app_config_ExceptionExpiryGraceDays DEFAULT 7
            CONSTRAINT CK_app_config_ExceptionExpiryGraceDays CHECK (ExceptionExpiryGraceDays BETWEEN 0 AND 90);
GO
IF COL_LENGTH('web.app_config', 'ExceptionExpiryAccountStatusKey') IS NULL
    ALTER TABLE web.app_config ADD
        ExceptionExpiryAccountStatusKey INT NULL
            CONSTRAINT FK_app_config_ExceptionExpiryAccountStatusKey REFERENCES dbo.dim_progress_status(StatusKey);
GO
UPDATE web.app_config
SET ExceptionExpiryAccountStatusKey = (SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = N'In Progress')
WHERE ExceptionExpiryAccountStatusKey IS NULL;
GO

DECLARE @WinIntProviderKey INT = (SELECT TOP (1) ProviderKey FROM web.identity_provider_config WHERE ProviderType = 'WindowsIntegrated');
IF NOT EXISTS (SELECT 1 FROM web.app_user WHERE ProviderKey = @WinIntProviderKey AND ExternalIdentifier = 'S-1-0-0-exceptions')
    INSERT INTO web.app_user (ProviderKey, ExternalIdentifier, DisplayName)
    VALUES (@WinIntProviderKey, 'S-1-0-0-exceptions', 'BlueTrack Risk Exceptions (system)');
GO

INSERT INTO web.dim_notification_type (NotificationTypeName, Description, IsEnabled)
SELECT 'RiskExceptionReminders', 'Daily, at the daily digest time: each requester and approver of an Active Risk Exception is reminded on the set days before its review date (Global Application Configuration), and told when it is rejected at expiry (D-427). Sent to them, not to a list.', 0
WHERE NOT EXISTS (SELECT 1 FROM web.dim_notification_type WHERE NotificationTypeName = 'RiskExceptionReminders');
GO

-- Retire Expired: nothing in BlueTrack set it; only an import could (Status column).
DECLARE @Expired INT = (SELECT ExceptionStatusKey FROM web.dim_exception_status WHERE StatusName = N'Expired');
DECLARE @Rejected INT = (SELECT ExceptionStatusKey FROM web.dim_exception_status WHERE StatusName = N'Rejected');
IF @Expired IS NOT NULL AND @Rejected IS NOT NULL
BEGIN
    UPDATE web.risk_exception
    SET ExceptionStatusKey = @Rejected,
        RejectedReason = N'Expiration',
        RejectedComment = COALESCE(RejectedComment, N'Marked Expired before script 94 retired that status.')
    WHERE ExceptionStatusKey = @Expired;

    IF NOT EXISTS (SELECT 1 FROM web.risk_exception WHERE ExceptionStatusKey = @Expired)
        DELETE FROM web.dim_exception_status WHERE ExceptionStatusKey = @Expired;
END
GO

PRINT '94_BlueTrack_ExceptionExpiry.sql complete.';
GO
