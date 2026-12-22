/* ============================================================================
   103_BlueTrack_OwnerEmails.sql

   RUN THIS AFTER 01-102 (the Migrator runs scripts by number, D-433).
   Guarded -- safe to re-run.

   D-437: owner emails (the feature gaps plan, step 13b).
     web.dim_notification_type.EmailAccountOwners
                                   also email each account's owner (a
                                   directory person who is Active and has an
                                   email address, D-436) about their own
                                   accounts. Used by RemediationOverdue,
                                   CpmHealth, OverdueRiskExceptions and
                                   RiskExceptionReminders; off for every type,
                                   so nothing changes on upgrade.
     web.notification_config.ApplicationContactEmails
                                   who an Application's emails go to:
                                   Owner (as before), Technical (the
                                   technical contact) or Both.
   ============================================================================ */
USE $DatabaseName$;
GO

IF COL_LENGTH('web.dim_notification_type', 'EmailAccountOwners') IS NULL
    ALTER TABLE web.dim_notification_type ADD
        EmailAccountOwners BIT NOT NULL CONSTRAINT DF_dim_notification_type_EmailAccountOwners DEFAULT 0;
GO

IF COL_LENGTH('web.notification_config', 'ApplicationContactEmails') IS NULL
    ALTER TABLE web.notification_config ADD
        ApplicationContactEmails NVARCHAR(10) NOT NULL CONSTRAINT DF_notification_config_ApplicationContactEmails DEFAULT N'Owner'
            CONSTRAINT CK_notification_config_ApplicationContactEmails CHECK (ApplicationContactEmails IN (N'Owner', N'Technical', N'Both'));
GO

PRINT '103_BlueTrack_OwnerEmails.sql complete.';
GO
