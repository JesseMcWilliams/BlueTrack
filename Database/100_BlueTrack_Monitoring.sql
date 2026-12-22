/* ============================================================================
   100_BlueTrack_Monitoring.sql

   RUN THIS AFTER 01-99 (the Migrator runs scripts by number, D-433).
   Guarded -- safe to re-run.

   D-434: monitoring (the feature gaps plan, step 11).
     web.app_config.HealthEndpointEnabled     the anonymous GET /api/health
                                              (Healthy or Unhealthy, no
                                              detail); on by default.
     web.app_config.VerifyScheduledBackups    RESTORE VERIFYONLY after each
                                              scheduled backup; off by
                                              default (it reads the whole
                                              file again).
     web.app_config.ScheduledBackupTimeSetAt  when ScheduledBackupTime was
                                              last set, so a backup that
                                              never ran counts as missing
                                              25 hours later.
     BackupMissing                            a notification type, off: no
                                              successful scheduled backup
                                              for over 25 hours.
   ============================================================================ */
USE $DatabaseName$;
GO

IF COL_LENGTH('web.app_config', 'HealthEndpointEnabled') IS NULL
    ALTER TABLE web.app_config ADD HealthEndpointEnabled BIT NOT NULL
        CONSTRAINT DF_app_config_HealthEndpointEnabled DEFAULT 1;
GO

IF COL_LENGTH('web.app_config', 'VerifyScheduledBackups') IS NULL
    ALTER TABLE web.app_config ADD VerifyScheduledBackups BIT NOT NULL
        CONSTRAINT DF_app_config_VerifyScheduledBackups DEFAULT 0;
GO

IF COL_LENGTH('web.app_config', 'ScheduledBackupTimeSetAt') IS NULL
BEGIN
    ALTER TABLE web.app_config ADD ScheduledBackupTimeSetAt DATETIME2(0) NULL;
END
GO

-- An installation that already has a backup time: counted from now, so the
-- upgrade itself never reports a backup as missing.
UPDATE web.app_config SET ScheduledBackupTimeSetAt = SYSUTCDATETIME()
WHERE ScheduledBackupTime IS NOT NULL AND ScheduledBackupTimeSetAt IS NULL;
GO

INSERT INTO web.dim_notification_type (NotificationTypeName, Description, IsEnabled)
SELECT N'BackupMissing', N'Once a day while no scheduled backup has succeeded for over 25 hours (with a scheduled backup time set): when the last one succeeded, and the last one''s error (D-434).', 0
WHERE NOT EXISTS (SELECT 1 FROM web.dim_notification_type WHERE NotificationTypeName = N'BackupMissing');
GO

PRINT '100_BlueTrack_Monitoring.sql complete.';
GO
