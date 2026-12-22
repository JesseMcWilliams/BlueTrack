/* ============================================================================
   106_BlueTrack_RecordHistory.sql

   RUN THIS AFTER 01-105 (the Migrator runs scripts by number, D-433).
   Guarded -- safe to re-run.

   D-442: one record's change history (the feature gaps plan, step 16).
     IX_audit_event_Entity
         web.audit_event by (EntityName, EntityKey, OccurredAt), so a record's
         History and the Audit Log's record filter read only that record's
         events. Building it reads the audit table once, at the upgrade.
     IX_fact_account_progress_history_Account
         the nightly snapshot by account, so an account's History reads only
         its own days (the existing index is by snapshot date). About as
         large as the snapshot table's own rows.
   ============================================================================ */
USE $DatabaseName$;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('web.audit_event') AND name = 'IX_audit_event_Entity')
    CREATE NONCLUSTERED INDEX IX_audit_event_Entity
        ON web.audit_event (EntityName, EntityKey, OccurredAt)
        INCLUDE (AuditEventTypeKey, PerformedByUserKey);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.fact_account_progress_history') AND name = 'IX_fact_account_progress_history_Account')
    CREATE NONCLUSTERED INDEX IX_fact_account_progress_history_Account
        ON dbo.fact_account_progress_history (AccountKey, SnapshotDateKey)
        INCLUDE (StageKey, StatusKey, RiskLevelKey);
GO
