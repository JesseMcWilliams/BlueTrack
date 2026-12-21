/* ============================================================================
   93_BlueTrack_ExceptionApprovals.sql

   RUN THIS AFTER 01-92. Guarded -- safe to re-run.

   D-426: Risk Exception approvals (the feature gaps plan, step 6).
   - web.app_config.ExceptionApprovalsRequired (0 to 3, default 1, upgrades
     included): how many approvals a new exception needs. 0 keeps the old
     behaviour: only an approver creates one, and it is Active at once.
   - web.app_config.RejectedExceptionsCanResubmit (default off): whether a
     Rejected exception can be edited and sent back for approval.
   - web.dim_exception_status: Pending and Rejected.
   - web.risk_exception: who requested it and when, the number of approvals
     it needs (taken from the setting when it is requested, so changing the
     setting doesn't change exceptions already waiting), whether to set its
     account to Risk Accepted / Excluded on the final approval, and who
     rejected it, when, why and with what comment. ApprovalDate becomes
     NULL-able (a Pending exception has none). CK_risk_exception_Approver
     also accepts a requester, since a Pending exception has no approver.
   - web.risk_exception_approval: one row per approval (a user approves an
     exception once). An edit deletes them; the audit log keeps the record.
   - Permission RequestExceptions, granted to Admin and to every role that
     has EditAccountProgress.
   - Audit events ExceptionRequested, ExceptionRejected, ExceptionEdited.
   ============================================================================ */
USE $DatabaseName$;
GO

IF COL_LENGTH('web.app_config', 'ExceptionApprovalsRequired') IS NULL
    ALTER TABLE web.app_config ADD
        ExceptionApprovalsRequired TINYINT NOT NULL CONSTRAINT DF_app_config_ExceptionApprovalsRequired DEFAULT 1
            CONSTRAINT CK_app_config_ExceptionApprovalsRequired CHECK (ExceptionApprovalsRequired BETWEEN 0 AND 3);
GO
IF COL_LENGTH('web.app_config', 'RejectedExceptionsCanResubmit') IS NULL
    ALTER TABLE web.app_config ADD
        RejectedExceptionsCanResubmit BIT NOT NULL CONSTRAINT DF_app_config_RejectedExceptionsCanResubmit DEFAULT 0;
GO

INSERT INTO web.dim_exception_status (StatusName)
SELECT v.StatusName
FROM (VALUES ('Pending'), ('Rejected')) v(StatusName)
WHERE NOT EXISTS (SELECT 1 FROM web.dim_exception_status s WHERE s.StatusName = v.StatusName);
GO

IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('web.risk_exception') AND name = 'ApprovalDate' AND is_nullable = 0)
    ALTER TABLE web.risk_exception ALTER COLUMN ApprovalDate DATE NULL;
GO

IF COL_LENGTH('web.risk_exception', 'RequestedBy') IS NULL
    ALTER TABLE web.risk_exception ADD
        RequestedBy INT NULL CONSTRAINT FK_risk_exception_RequestedBy REFERENCES web.app_user(UserKey),
        RequestedAt DATETIME2 NULL,
        ApprovalsRequired TINYINT NOT NULL CONSTRAINT DF_risk_exception_ApprovalsRequired DEFAULT 0
            CONSTRAINT CK_risk_exception_ApprovalsRequired CHECK (ApprovalsRequired BETWEEN 0 AND 3),
        ApplyToAccountOnApproval BIT NOT NULL CONSTRAINT DF_risk_exception_ApplyToAccountOnApproval DEFAULT 0,
        RejectedBy INT NULL CONSTRAINT FK_risk_exception_RejectedBy REFERENCES web.app_user(UserKey),
        RejectedAt DATETIME2 NULL,
        RejectedReason NVARCHAR(50) NULL
            CONSTRAINT CK_risk_exception_RejectedReason CHECK (RejectedReason IN (N'Rejected by approver', N'Expiration')),
        RejectedComment NVARCHAR(2000) NULL;
GO

-- A Pending exception has a requester but no approver yet.
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_risk_exception_Approver'
           AND definition NOT LIKE '%RequestedBy%')
    ALTER TABLE web.risk_exception DROP CONSTRAINT CK_risk_exception_Approver;
GO
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_risk_exception_Approver')
    ALTER TABLE web.risk_exception ADD CONSTRAINT CK_risk_exception_Approver
        CHECK (ApprovedBy IS NOT NULL OR ApprovedByName IS NOT NULL OR RequestedBy IS NOT NULL);
GO

-- The approval worklist reads Pending exceptions; status is the leading filter.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_risk_exception_Status' AND object_id = OBJECT_ID('web.risk_exception'))
    CREATE INDEX IX_risk_exception_Status ON web.risk_exception (ExceptionStatusKey, ReviewDate);
GO

IF OBJECT_ID('web.risk_exception_approval', 'U') IS NULL
    CREATE TABLE web.risk_exception_approval (
        ExceptionApprovalKey  INT IDENTITY(1,1) CONSTRAINT PK_risk_exception_approval PRIMARY KEY,
        ExceptionKey          INT            NOT NULL CONSTRAINT FK_risk_exception_approval_Exception
                                  REFERENCES web.risk_exception(ExceptionKey) ON DELETE CASCADE,
        ApprovedBy            INT            NOT NULL CONSTRAINT FK_risk_exception_approval_User REFERENCES web.app_user(UserKey),
        ApprovedAt            DATETIME2      NOT NULL CONSTRAINT DF_risk_exception_approval_ApprovedAt DEFAULT SYSUTCDATETIME(),
        Comment               NVARCHAR(2000) NULL,
        CONSTRAINT UX_risk_exception_approval_User UNIQUE (ExceptionKey, ApprovedBy)
    );
GO

INSERT INTO web.app_permission (PermissionName, Description)
SELECT v.PermissionName, v.Description
FROM (VALUES
    ('RequestExceptions', 'Request a Risk Exception, which approvers then approve or reject (D-426)')
) v(PermissionName, Description)
WHERE NOT EXISTS (SELECT 1 FROM web.app_permission p WHERE p.PermissionName = v.PermissionName);
GO
-- Admin, and every role that can edit account progress (where an exception is asked for).
INSERT INTO web.role_permission (RoleKey, PermissionKey)
SELECT r.AppRoleKey, p.PermissionKey
FROM web.app_role r
JOIN web.app_permission p ON p.PermissionName = 'RequestExceptions'
WHERE (r.RoleName = 'Admin'
       OR EXISTS (SELECT 1 FROM web.role_permission rp2
                  JOIN web.app_permission p2 ON p2.PermissionKey = rp2.PermissionKey AND p2.PermissionName = 'EditAccountProgress'
                  WHERE rp2.RoleKey = r.AppRoleKey))
  AND NOT EXISTS (SELECT 1 FROM web.role_permission rp WHERE rp.RoleKey = r.AppRoleKey AND rp.PermissionKey = p.PermissionKey);
GO

INSERT INTO web.dim_audit_event_type (EventTypeName, Description)
SELECT v.EventTypeName, v.Description
FROM (VALUES
    ('ExceptionRequested', 'A risk exception was requested and is waiting for approval (D-426)'),
    ('ExceptionRejected',  'A risk exception was rejected by an approver (D-426)'),
    ('ExceptionEdited',    'A Pending or Rejected risk exception was edited; its approvals were cleared (D-426)')
) v(EventTypeName, Description)
WHERE NOT EXISTS (SELECT 1 FROM web.dim_audit_event_type t WHERE t.EventTypeName = v.EventTypeName);
GO
