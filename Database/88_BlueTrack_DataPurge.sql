/* ============================================================================
   88_BlueTrack_DataPurge.sql

   RUN THIS AFTER 01-87. Guarded -- safe to re-run.

   D-393: drop old data after a set period, so the database stops growing.
   Three settings on Global Application Configuration, each in days, 0 (the
   default) keeping the data for ever, else 30 to 3,650:
   - web.app_config.DeletedAccountRetentionDays: accounts deleted in their
     source (IsDeletedInSource) that long ago are removed with everything
     that refers to them. An account deleted only in BlueTrack is kept: it is
     still in CyberArk, so the next load would bring it back as a new,
     undeleted account. So is an account in a Self-Hosted to Privilege Cloud
     match (dbo.account_reconciliation, other than feed links), which the
     migration reports need.
   - web.app_config.HistoryRetentionDays: daily snapshots in
     dbo.fact_account_progress_history older than that (Trends, the weekly
     summary and Power BI read them).
   - web.app_config.RunLogRetentionDays: Import and Load runs
     (dbo.etl_run_log, its steps, dbo.import_log), scheduled and manual
     backups (web.backup_run) and sent notifications (web.notification_log)
     older than that. The newest of each is always kept. Pulls, data feed
     runs, AD discovery runs, API runs, the Progress Rules log and DNA
     imports already have their own retention; the audit log keeps its own
     (D-142).
   - dbo.fact_account.DeletedInSourceAt: when an account was first seen as
     deleted in its source, stamped by the purge (so to within a day) and
     cleared if it comes back. Accounts already deleted are stamped now, so
     nothing is removed until a full period after this script.
   - web.data_purge_run: each purge, with what it removed.
   - Audit event DataPurged.
   ============================================================================ */
USE $DatabaseName$;
GO

IF COL_LENGTH('web.app_config', 'DeletedAccountRetentionDays') IS NULL
    ALTER TABLE web.app_config ADD
        DeletedAccountRetentionDays INT NOT NULL CONSTRAINT DF_app_config_DeletedAccountRetentionDays DEFAULT 0
            CONSTRAINT CK_app_config_DeletedAccountRetentionDays CHECK (DeletedAccountRetentionDays = 0 OR DeletedAccountRetentionDays BETWEEN 30 AND 3650);
GO
IF COL_LENGTH('web.app_config', 'HistoryRetentionDays') IS NULL
    ALTER TABLE web.app_config ADD
        HistoryRetentionDays INT NOT NULL CONSTRAINT DF_app_config_HistoryRetentionDays DEFAULT 0
            CONSTRAINT CK_app_config_HistoryRetentionDays CHECK (HistoryRetentionDays = 0 OR HistoryRetentionDays BETWEEN 30 AND 3650);
GO
IF COL_LENGTH('web.app_config', 'RunLogRetentionDays') IS NULL
    ALTER TABLE web.app_config ADD
        RunLogRetentionDays INT NOT NULL CONSTRAINT DF_app_config_RunLogRetentionDays DEFAULT 0
            CONSTRAINT CK_app_config_RunLogRetentionDays CHECK (RunLogRetentionDays = 0 OR RunLogRetentionDays BETWEEN 30 AND 3650);
GO

IF COL_LENGTH('dbo.fact_account', 'DeletedInSourceAt') IS NULL
BEGIN
    ALTER TABLE dbo.fact_account ADD DeletedInSourceAt DATETIME2 NULL;
    EXEC (N'UPDATE dbo.fact_account SET DeletedInSourceAt = SYSUTCDATETIME() WHERE IsDeletedInSource = 1;');
END
GO

IF OBJECT_ID('web.data_purge_run', 'U') IS NULL
    CREATE TABLE web.data_purge_run (
        PurgeRunKey          BIGINT IDENTITY(1,1) CONSTRAINT PK_data_purge_run PRIMARY KEY,
        StartedAt            DATETIME2      NOT NULL CONSTRAINT DF_data_purge_run_StartedAt DEFAULT SYSUTCDATETIME(),
        FinishedAt           DATETIME2      NULL,
        Status               NVARCHAR(20)   NOT NULL CONSTRAINT DF_data_purge_run_Status DEFAULT 'Running',
        AccountsRemoved      INT            NOT NULL CONSTRAINT DF_data_purge_run_Accounts DEFAULT 0,
        HistoryRowsRemoved   BIGINT         NOT NULL CONSTRAINT DF_data_purge_run_History DEFAULT 0,
        RunLogRowsRemoved    INT            NOT NULL CONSTRAINT DF_data_purge_run_RunLogs DEFAULT 0,
        ErrorMessage         NVARCHAR(2000) NULL,
        CONSTRAINT CK_data_purge_run_Status CHECK (Status IN ('Running', 'Succeeded', 'Failed'))
    );
GO

INSERT INTO web.dim_audit_event_type (EventTypeName, Description)
SELECT v.EventTypeName, v.Description
FROM (VALUES
    ('DataPurged', 'Old deleted accounts, history snapshots or run logs were removed after their retention period (D-393)')
) v(EventTypeName, Description)
WHERE NOT EXISTS (SELECT 1 FROM web.dim_audit_event_type t WHERE t.EventTypeName = v.EventTypeName);
GO

PRINT '88_BlueTrack_DataPurge.sql complete.';
GO
