/* ============================================================================
   109_BlueTrack_ScheduledReportRetryBackoff.sql

   RUN THIS AFTER 01-108 (the Migrator runs scripts by number, D-433).
   Guarded -- safe to re-run.

   D-445: a scheduled report that fails at the mail server is retried with a
   back-off: 5, 10, 20, 40, 80 and 160 minutes, never past its next scheduled
   run. web.report_subscription.RetryCount is how many retries the current
   failure has had (0 when none is pending).
   ============================================================================ */

USE $DatabaseName$;
GO

IF COL_LENGTH('web.report_subscription', 'RetryCount') IS NULL
    ALTER TABLE web.report_subscription ADD RetryCount TINYINT NOT NULL
        CONSTRAINT DF_report_subscription_RetryCount DEFAULT 0;
GO
