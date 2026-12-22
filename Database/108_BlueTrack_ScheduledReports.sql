/* ============================================================================
   108_BlueTrack_ScheduledReports.sql

   RUN THIS AFTER 01-107 (the Migrator runs scripts by number, D-433).
   Guarded -- safe to re-run.

   D-444: scheduled report delivery (the feature gaps plan, step 18).
     web.user_rights_snapshot  each user's roles, permissions and whether
                               they see all data, as of their latest use of
                               BlueTrack. A scheduled run uses it (their
                               Safes are web.user_safe_scope); older than
                               30 days, their subscriptions wait.
     web.report_subscription   a page's export (its path and filters), a
                               format, a schedule (daily, weekly or monthly
                               at a time) and recipients. NextRunAt,
                               RetryOf and LastRunAt are server local time,
                               like the schedule; RetryOf is when a send that
                               failed at the mail server first fell due (it
                               is retried for an hour).
     web.app_config            ScheduledReportMaxAttachmentMb (10): over
                               it, the email links to the page instead;
                               ScheduledReportRecipientDomains: the email
                               domains a subscription may send to (empty:
                               only the subscriber's own address).
     Permission ScheduleReports  subscribe to a report; granted to Admin and
                               Analyst.
   ============================================================================ */

USE $DatabaseName$;
GO

IF OBJECT_ID('web.user_rights_snapshot', 'U') IS NULL
    CREATE TABLE web.user_rights_snapshot (
        UserKey          INT            NOT NULL CONSTRAINT PK_user_rights_snapshot PRIMARY KEY
                                        CONSTRAINT FK_user_rights_snapshot_user REFERENCES web.app_user (UserKey) ON DELETE CASCADE,
        RoleNames        NVARCHAR(2000) NOT NULL,
        PermissionNames  NVARCHAR(4000) NOT NULL,
        SeesAllData      BIT            NOT NULL,
        CapturedAt       DATETIME2(0)   NOT NULL CONSTRAINT DF_user_rights_snapshot_CapturedAt DEFAULT SYSUTCDATETIME()
    );
GO

IF OBJECT_ID('web.report_subscription', 'U') IS NULL
    CREATE TABLE web.report_subscription (
        SubscriptionKey     INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_report_subscription PRIMARY KEY,
        OwnerUserKey        INT            NOT NULL CONSTRAINT FK_report_subscription_owner REFERENCES web.app_user (UserKey),
        SubscriptionName    NVARCHAR(200)  NOT NULL,
        ReportTitle         NVARCHAR(200)  NOT NULL,
        ExportPath          NVARCHAR(300)  NOT NULL,
        Query               NVARCHAR(4000) NOT NULL,
        PagePath            NVARCHAR(2000) NOT NULL,
        Format              NVARCHAR(10)   NOT NULL CONSTRAINT CK_report_subscription_Format CHECK (Format IN (N'csv', N'xlsx')),
        Frequency           NVARCHAR(10)   NOT NULL CONSTRAINT CK_report_subscription_Frequency CHECK (Frequency IN (N'Daily', N'Weekly', N'Monthly')),
        RunTime             TIME(0)        NOT NULL,
        RunDayOfWeek        TINYINT        NULL CONSTRAINT CK_report_subscription_Day CHECK (RunDayOfWeek BETWEEN 0 AND 6),
        RunDayOfMonth       TINYINT        NULL CONSTRAINT CK_report_subscription_DayOfMonth CHECK (RunDayOfMonth BETWEEN 0 AND 28),
        Recipients          NVARCHAR(2000) NOT NULL,
        IsPaused            BIT            NOT NULL CONSTRAINT DF_report_subscription_IsPaused DEFAULT 0,
        NextRunAt           DATETIME2(0)   NOT NULL,
        RetryOf             DATETIME2(0)   NULL,
        LastRunAt           DATETIME2(0)   NULL,
        LastResult          NVARCHAR(30)   NULL,
        LastDetail          NVARCHAR(1000) NULL,
        LastNotifiedResult  NVARCHAR(30)   NULL,
        CreatedDate         DATETIME2(0)   NOT NULL CONSTRAINT DF_report_subscription_CreatedDate DEFAULT SYSUTCDATETIME(),
        ModifiedDate        DATETIME2(0)   NOT NULL CONSTRAINT DF_report_subscription_ModifiedDate DEFAULT SYSUTCDATETIME(),
        CONSTRAINT CK_report_subscription_Schedule CHECK (
            (Frequency = N'Daily' AND RunDayOfWeek IS NULL AND RunDayOfMonth IS NULL)
            OR (Frequency = N'Weekly' AND RunDayOfWeek IS NOT NULL AND RunDayOfMonth IS NULL)
            OR (Frequency = N'Monthly' AND RunDayOfMonth IS NOT NULL AND RunDayOfWeek IS NULL))
    );
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('web.report_subscription') AND name = 'IX_report_subscription_Due')
    CREATE NONCLUSTERED INDEX IX_report_subscription_Due ON web.report_subscription (NextRunAt) WHERE IsPaused = 0;
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('web.report_subscription') AND name = 'IX_report_subscription_Owner')
    CREATE NONCLUSTERED INDEX IX_report_subscription_Owner ON web.report_subscription (OwnerUserKey);
GO

IF COL_LENGTH('web.app_config', 'ScheduledReportMaxAttachmentMb') IS NULL
    ALTER TABLE web.app_config ADD ScheduledReportMaxAttachmentMb INT NOT NULL
        CONSTRAINT DF_app_config_ScheduledReportMaxAttachmentMb DEFAULT 10
        CONSTRAINT CK_app_config_ScheduledReportMaxAttachmentMb CHECK (ScheduledReportMaxAttachmentMb BETWEEN 1 AND 50);
GO
IF COL_LENGTH('web.app_config', 'ScheduledReportRecipientDomains') IS NULL
    ALTER TABLE web.app_config ADD ScheduledReportRecipientDomains NVARCHAR(1000) NULL;
GO

INSERT INTO web.app_permission (PermissionName, Description)
SELECT v.PermissionName, v.Description
FROM (VALUES
    ('ScheduleReports', 'Subscribe to a report or list export by email on a schedule (D-444)')
) v(PermissionName, Description)
WHERE NOT EXISTS (SELECT 1 FROM web.app_permission p WHERE p.PermissionName = v.PermissionName);
GO

INSERT INTO web.role_permission (RoleKey, PermissionKey)
SELECT r.AppRoleKey, p.PermissionKey
FROM web.app_role r
JOIN web.app_permission p ON p.PermissionName = 'ScheduleReports'
WHERE r.RoleName IN ('Admin', 'Analyst')
  AND NOT EXISTS (SELECT 1 FROM web.role_permission rp WHERE rp.RoleKey = r.AppRoleKey AND rp.PermissionKey = p.PermissionKey);
GO
