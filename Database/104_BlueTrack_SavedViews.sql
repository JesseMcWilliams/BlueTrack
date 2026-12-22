/* ============================================================================
   104_BlueTrack_SavedViews.sql

   RUN THIS AFTER 01-103 (the Migrator runs scripts by number, D-433).
   Guarded -- safe to re-run.

   D-440: saved views (the feature gaps plan, step 15a).
     web.saved_view          a named view of one list (accounts, safes,
                             risk-exceptions, targets, access-groups): the
                             list's address query (filters and sort, as
                             JSON) and, from step 15b, its columns. Private
                             to its owner unless IsShared.
     web.saved_view_default  the view a user's list opens with (one per user
                             per list); goes when the view is deleted.
     Permission ShareViews   share a view with everyone; granted to Admin
                             and Analyst.
     Audit event SharedView  a shared view was saved, changed, unshared or
                             deleted (private views aren't audited).
   ============================================================================ */
USE $DatabaseName$;
GO

IF OBJECT_ID('web.saved_view', 'U') IS NULL
    CREATE TABLE web.saved_view (
        SavedViewKey   INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_saved_view PRIMARY KEY,
        ListKey        NVARCHAR(40)   NOT NULL
            CONSTRAINT CK_saved_view_ListKey CHECK (ListKey IN (N'accounts', N'safes', N'risk-exceptions', N'targets', N'access-groups')),
        OwnerUserKey   INT            NOT NULL CONSTRAINT FK_saved_view_owner REFERENCES web.app_user (UserKey),
        ViewName       NVARCHAR(100)  NOT NULL,
        QueryJson      NVARCHAR(4000) NOT NULL,
        ColumnsJson    NVARCHAR(2000) NULL,
        IsShared       BIT            NOT NULL CONSTRAINT DF_saved_view_IsShared DEFAULT 0,
        CreatedDate    DATETIME2      NOT NULL CONSTRAINT DF_saved_view_CreatedDate DEFAULT SYSUTCDATETIME(),
        ModifiedDate   DATETIME2      NOT NULL CONSTRAINT DF_saved_view_ModifiedDate DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_saved_view_name UNIQUE (ListKey, OwnerUserKey, ViewName)
    );
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('web.saved_view') AND name = 'IX_saved_view_shared')
    CREATE NONCLUSTERED INDEX IX_saved_view_shared ON web.saved_view (ListKey, IsShared);
GO

IF OBJECT_ID('web.saved_view_default', 'U') IS NULL
    CREATE TABLE web.saved_view_default (
        UserKey       INT          NOT NULL CONSTRAINT FK_saved_view_default_user REFERENCES web.app_user (UserKey),
        ListKey       NVARCHAR(40) NOT NULL,
        SavedViewKey  INT          NOT NULL CONSTRAINT FK_saved_view_default_view REFERENCES web.saved_view (SavedViewKey) ON DELETE CASCADE,
        CONSTRAINT PK_saved_view_default PRIMARY KEY (UserKey, ListKey)
    );
GO

INSERT INTO web.app_permission (PermissionName, Description)
SELECT v.PermissionName, v.Description
FROM (VALUES
    ('ShareViews', 'Share a saved view of a list with everyone (D-440)')
) v(PermissionName, Description)
WHERE NOT EXISTS (SELECT 1 FROM web.app_permission p WHERE p.PermissionName = v.PermissionName);
GO

INSERT INTO web.role_permission (RoleKey, PermissionKey)
SELECT r.AppRoleKey, p.PermissionKey
FROM web.app_role r
JOIN web.app_permission p ON p.PermissionName = 'ShareViews'
WHERE r.RoleName IN ('Admin', 'Analyst')
  AND NOT EXISTS (SELECT 1 FROM web.role_permission rp WHERE rp.RoleKey = r.AppRoleKey AND rp.PermissionKey = p.PermissionKey);
GO

INSERT INTO web.dim_audit_event_type (EventTypeName, Description)
SELECT v.EventTypeName, v.Description
FROM (VALUES
    ('SharedView', 'A shared view of a list was saved, changed, unshared or deleted (D-440)')
) v(EventTypeName, Description)
WHERE NOT EXISTS (SELECT 1 FROM web.dim_audit_event_type t WHERE t.EventTypeName = v.EventTypeName);
GO
