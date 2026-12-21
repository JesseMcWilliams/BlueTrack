/* ============================================================================
   99_BlueTrack_NotificationWebhooks.sql

   RUN THIS AFTER 01-98. Guarded -- safe to re-run.

   D-432: a webhook channel beside email (the feature gaps plan, step 10,
   part c). Each webhook posts the notification types it picks, in one
   format: generic JSON, Microsoft Teams (a Workflows webhook, Adaptive
   Card) or Slack (an incoming webhook). Its URL is a secret (Slack's and
   Teams' URLs carry their own key), so it is kept in the Secrets Store:
   the password of a web.credential, as the SMTP login is. Each post is
   claimed in web.notification_log under "<DedupKey>|webhook:<key>".
   ============================================================================ */
USE $DatabaseName$;
GO

IF OBJECT_ID('web.notification_webhook', 'U') IS NULL
BEGIN
    CREATE TABLE web.notification_webhook (
        WebhookKey    INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_notification_webhook PRIMARY KEY,
        DisplayName   NVARCHAR(200)  NOT NULL CONSTRAINT UQ_notification_webhook_DisplayName UNIQUE,
        Format        VARCHAR(10)    NOT NULL CONSTRAINT CK_notification_webhook_Format CHECK (Format IN ('Json', 'Teams', 'Slack')),
        CredentialKey INT            NOT NULL CONSTRAINT FK_notification_webhook_Credential REFERENCES web.credential(CredentialKey),
        IsActive      BIT            NOT NULL CONSTRAINT DF_notification_webhook_IsActive DEFAULT 1,
        LastPostedAt  DATETIME2(3)   NULL,
        LastOutcome   NVARCHAR(500)  NULL,
        ModifiedBy    INT            NULL,
        ModifiedDate  DATETIME2(3)   NOT NULL CONSTRAINT DF_notification_webhook_ModifiedDate DEFAULT SYSUTCDATETIME()
    );
END
GO

IF OBJECT_ID('web.notification_webhook_type', 'U') IS NULL
BEGIN
    CREATE TABLE web.notification_webhook_type (
        WebhookKey          INT NOT NULL CONSTRAINT FK_notification_webhook_type_Webhook
                                REFERENCES web.notification_webhook(WebhookKey) ON DELETE CASCADE,
        NotificationTypeKey INT NOT NULL CONSTRAINT FK_notification_webhook_type_Type
                                REFERENCES web.dim_notification_type(NotificationTypeKey),
        CONSTRAINT PK_notification_webhook_type PRIMARY KEY (WebhookKey, NotificationTypeKey)
    );
END
GO

PRINT '99_BlueTrack_NotificationWebhooks.sql complete.';
GO
