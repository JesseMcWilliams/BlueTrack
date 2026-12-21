/* ============================================================================
   97_BlueTrack_MoreNotifications.sql

   RUN THIS AFTER 01-96. Guarded -- safe to re-run.

   D-430: more notification types (the feature gaps plan, step 10, part a).
   All are added off; an admin turns each on at Admin > Notifications.
   - Failures, one email per run: DataFeedFailed (a data feed run that
     Failed, DNA feeds included), BackupFailed (a scheduled backup that
     Failed), AdDiscoveryFailed (an AD Account Discovery run that Failed or
     was Partial).
   - Risk Exception events, one email per event: RiskExceptionRequested (a
     new request, or a rejected one resubmitted: to approvers),
     RiskExceptionDecided (an approval or a rejection by an approver: to the
     requester), RiskExceptionEdited (a Pending one edited, so its
     approvals were cleared: to the approvers who had approved, and to
     approvers). "To approvers" is the type's recipients; the target role of
     both types starts as Approver, whose Notification Email and mapped AD
     groups (D-116) then get them.
   - Daily digests at the daily digest time: RemediationOverdue (accounts
     past their target remediation date) and SafeAccessPolicyFailing
     (Safes newly failing a Safe Access Policy).
   - web.safe_access_failure_notified: which failing Safe and policy pairs
     a SafeAccessPolicyFailing email has named (by the email's DedupKey), so
     each failure is named once, and again only after it was fixed.
   ============================================================================ */
USE $DatabaseName$;
GO

DECLARE @ApproverRoleKey INT = (SELECT AppRoleKey FROM web.app_role WHERE RoleName = N'Approver');

INSERT INTO web.dim_notification_type (NotificationTypeName, Description, TargetRoleKey, IsEnabled)
SELECT v.Name, v.Description, CASE WHEN v.ToApprovers = 1 THEN @ApproverRoleKey END, 0
FROM (VALUES
    (N'DataFeedFailed', N'When a data feed run fails (DNA feeds included), within 5 minutes: one email per run, with the feed, the file and the error (D-430).', 0),
    (N'BackupFailed', N'When a scheduled backup fails, within 5 minutes: one email per backup, with the error (D-430).', 0),
    (N'AdDiscoveryFailed', N'When an AD Account Discovery run fails or only partly succeeds, within 5 minutes: one email per run, with the message (D-430).', 0),
    (N'RiskExceptionRequested', N'When a Risk Exception is requested, or a rejected one is resubmitted, within 5 minutes: one email per request to the approvers (this type''s recipients; target role Approver at first) (D-430).', 1),
    (N'RiskExceptionDecided', N'When an approver approves or rejects a Risk Exception, within 5 minutes: one email to its requester (their email in BlueTrack), not to a list (D-430).', 0),
    (N'RiskExceptionEdited', N'When a Pending Risk Exception is edited, which clears its approvals, within 5 minutes: one email to the approvers who had approved it and to this type''s recipients (target role Approver at first) (D-430).', 1),
    (N'RemediationOverdue', N'Daily, at the daily digest time: the accounts past their target remediation date and not complete; not sent when there are none (D-430).', 0),
    (N'SafeAccessPolicyFailing', N'Daily, at the daily digest time: the Safes that started failing a Safe Access Policy since the last such email, with the problems found; not sent when there are none (D-430).', 0)
) AS v(Name, Description, ToApprovers)
WHERE NOT EXISTS (SELECT 1 FROM web.dim_notification_type t WHERE t.NotificationTypeName = v.Name);
GO

IF OBJECT_ID('web.safe_access_failure_notified', 'U') IS NULL
BEGIN
    CREATE TABLE web.safe_access_failure_notified (
        SafeKey             INT           NOT NULL,
        SafeAccessPolicyKey INT           NOT NULL,
        DedupKey            NVARCHAR(200) NOT NULL,
        NotifiedAt          DATETIME2(0)  NOT NULL CONSTRAINT DF_safe_access_failure_notified_NotifiedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_safe_access_failure_notified PRIMARY KEY (SafeKey, SafeAccessPolicyKey)
    );
END
GO

PRINT '97_BlueTrack_MoreNotifications.sql complete.';
GO
