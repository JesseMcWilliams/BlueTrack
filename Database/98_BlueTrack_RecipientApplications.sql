/* ============================================================================
   98_BlueTrack_RecipientApplications.sql

   RUN THIS AFTER 01-97. Guarded -- safe to re-run.

   D-431: a notification recipient can be limited to chosen Applications
   (the feature gaps plan, step 10, part b). A recipient with rows here is
   limited: they get only the Application-related emails (Risk Exception
   requests and edits, overdue reviews and reminders, overdue remediation,
   newly failing Safes, CPM health), each listing only their Applications'
   rows, and none of the system emails. A recipient with no rows gets every
   email, as before. Deleted with the recipient or the Application.
   ============================================================================ */
USE $DatabaseName$;
GO

IF OBJECT_ID('web.notification_recipient_application', 'U') IS NULL
BEGIN
    CREATE TABLE web.notification_recipient_application (
        RecipientKey   INT NOT NULL CONSTRAINT FK_notification_recipient_application_Recipient
                           REFERENCES web.notification_recipient(RecipientKey) ON DELETE CASCADE,
        ApplicationKey INT NOT NULL CONSTRAINT FK_notification_recipient_application_Application
                           REFERENCES web.dim_application(ApplicationKey) ON DELETE CASCADE,
        CONSTRAINT PK_notification_recipient_application PRIMARY KEY (RecipientKey, ApplicationKey)
    );
END
GO

PRINT '98_BlueTrack_RecipientApplications.sql complete.';
GO
