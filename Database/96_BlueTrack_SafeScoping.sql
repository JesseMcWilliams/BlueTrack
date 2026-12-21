/* ============================================================================
   96_BlueTrack_SafeScoping.sql

   RUN THIS AFTER 01-95. Guarded -- safe to re-run.

   D-429: scoping by Safe membership (the feature gaps plan, step 9, option A).
   - web.app_role.SeesAllData: 1 = the role's users see every account, as
     before. 0 = they see only the Safes where they hold "List accounts" in
     the Vault (directly, through a Vault group, or through an AD group read
     by AD Discovery). A user sees everything if any of their roles does.
     Upgrade (anyone has signed in before): every existing role gets 1, so
     nothing changes until an admin turns it off. New install: Admin,
     Auditor and Approver get 1; Analyst and Viewer get 0. A role added
     later starts at 0 (the Roles page shows the switch).
   - The Auditor role (upgrade and new install, the user, 2026-12-19) gets
     the data-reading permissions (dashboard, reports, discovered accounts,
     the SoD report) as well as the Audit Log, and sees all data. Read-only
     settings pages for it come later (Planning_Backlog.md).
   - web.user_scope_identity: the names and SID a user signed in with, and
     when their Safes were last worked out.
   - web.user_safe_scope: the Safes a scoped user can see. Filled by
     web.usp_Refresh_UserSafeScope, which the API runs at most every 10
     minutes per user (and on Reload Rights).
   - Row-level security (web.SafeScopePolicy) on dbo.dim_safe,
     dbo.fact_account, dbo.fact_safe_entitlement, dbo.fact_account_progress
     and web.risk_exception. A row is filtered only when the connection's
     SESSION_CONTEXT(N'BlueTrack.ScopeUserKey') is set, which the API does
     only for a scoped user's request. ETL, SQL Agent jobs, background work
     and every other connection see all rows, as before.

   NOTE for later scripts: the policy is schema-bound. A script that alters
   or drops dbo.dim_safe.SafeKey, dbo.fact_account.SafeKey,
   dbo.fact_safe_entitlement.SafeKey, dbo.fact_account_progress.AccountKey,
   or web.risk_exception.AccountKey / ApplicationKey must drop
   web.SafeScopePolicy first and create it again after (Database/README.md).
   ============================================================================ */
USE $DatabaseName$;
GO

/* ----------------------------------------------------------------------------
   1. web.app_role.SeesAllData, set before the column exists only for the
      upgrade / new-install decision.
   ---------------------------------------------------------------------------- */
IF COL_LENGTH('web.app_role', 'SeesAllData') IS NULL
BEGIN
    DECLARE @IsUpgrade BIT = CASE WHEN EXISTS (
        SELECT 1 FROM web.audit_event e
        JOIN web.dim_audit_event_type t ON t.AuditEventTypeKey = e.AuditEventTypeKey
        WHERE t.EventTypeName = 'Logon') THEN 1 ELSE 0 END;

    ALTER TABLE web.app_role ADD SeesAllData BIT NOT NULL CONSTRAINT DF_app_role_SeesAllData DEFAULT 0;

    IF @IsUpgrade = 1
        EXEC (N'UPDATE web.app_role SET SeesAllData = 1;');
    ELSE
        EXEC (N'UPDATE web.app_role SET SeesAllData = 1 WHERE RoleName IN (N''Admin'', N''Auditor'', N''Approver'');');

    -- The Auditor reads every page, report and export, not only the Audit Log.
    INSERT INTO web.role_permission (RoleKey, PermissionKey)
    SELECT r.AppRoleKey, p.PermissionKey
    FROM web.app_role r
    JOIN web.app_permission p ON p.PermissionName IN (N'ViewDashboard', N'ViewRiskReport', N'ViewDiscoveredAccounts', N'ViewRiskExceptionSodReport')
    WHERE r.RoleName = N'Auditor'
      AND NOT EXISTS (SELECT 1 FROM web.role_permission rp WHERE rp.RoleKey = r.AppRoleKey AND rp.PermissionKey = p.PermissionKey);

    UPDATE web.app_role
    SET Description = N'Read-only access to every page, report and export, and the Audit Log.'
    WHERE RoleName = N'Auditor'
      AND Description = N'Read-only access to the Audit Log Viewer only -- no dashboard/account-progress access implied.';
END
GO

/* ----------------------------------------------------------------------------
   2. Who a user signed in as, and the Safes they can see.
   ---------------------------------------------------------------------------- */
IF OBJECT_ID('web.user_scope_identity', 'U') IS NULL
BEGIN
    CREATE TABLE web.user_scope_identity (
        UserKey     INT            NOT NULL CONSTRAINT PK_user_scope_identity PRIMARY KEY
                                   CONSTRAINT FK_user_scope_identity_User REFERENCES web.app_user(UserKey) ON DELETE CASCADE,
        Sid         NVARCHAR(200)  NULL,
        AccountName NVARCHAR(300)  NULL,
        Names       NVARCHAR(2000) NULL,
        SafeCount   INT            NOT NULL CONSTRAINT DF_user_scope_identity_SafeCount DEFAULT 0,
        RefreshedAt DATETIME2(0)   NOT NULL CONSTRAINT DF_user_scope_identity_RefreshedAt DEFAULT SYSUTCDATETIME()
    );
END
GO

IF OBJECT_ID('web.user_safe_scope', 'U') IS NULL
BEGIN
    CREATE TABLE web.user_safe_scope (
        UserKey INT NOT NULL CONSTRAINT FK_user_safe_scope_User REFERENCES web.app_user(UserKey) ON DELETE CASCADE,
        SafeKey INT NOT NULL,
        CONSTRAINT PK_user_safe_scope PRIMARY KEY (UserKey, SafeKey)
    );
END
GO

/* ----------------------------------------------------------------------------
   3. Works out one user's Safes: entitlements granting ListAccounts whose
      member is the user. @Names is '|'-separated (account name, UPN, email,
      preferred username) and is matched with the Vault user's Username or
      Email; @Sid and @AccountName (DOMAIN\sam) are matched with AD group
      members. A Vault group's own members are skipped once AD Discovery has
      read that group, as in vw_safe_access_people.
   ---------------------------------------------------------------------------- */
CREATE OR ALTER PROCEDURE web.usp_Refresh_UserSafeScope
    @UserKey     INT,
    @Sid         NVARCHAR(200)  = NULL,
    @AccountName NVARCHAR(300)  = NULL,
    @Names       NVARCHAR(2000) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    DECLARE @n TABLE (Name NVARCHAR(300) NOT NULL PRIMARY KEY);
    INSERT INTO @n (Name)
    SELECT DISTINCT LEFT(LTRIM(RTRIM(value)), 300)
    FROM STRING_SPLIT(ISNULL(@Names, N''), N'|')
    WHERE LTRIM(RTRIM(value)) <> N'';

    DECLARE @safes TABLE (SafeKey INT NOT NULL PRIMARY KEY);
    INSERT INTO @safes (SafeKey)
    SELECT DISTINCT fse.SafeKey
    FROM dbo.fact_safe_entitlement fse
    WHERE EXISTS (
            SELECT 1 FROM dbo.bridge_entitlement_permission bep
            JOIN dbo.dim_permission p ON p.PermissionKey = bep.PermissionKey
            WHERE bep.EntitlementKey = fse.EntitlementKey AND bep.IsGranted = 1 AND p.PermissionName = N'ListAccounts')
      AND (
            (fse.MemberType = 'User' AND EXISTS (
                SELECT 1 FROM dbo.dim_user u
                WHERE u.UserKey = fse.UserKey
                  AND (u.Username IN (SELECT Name FROM @n) OR u.Email IN (SELECT Name FROM @n))))
         OR (fse.MemberType = 'Group'
             AND NOT EXISTS (SELECT 1 FROM dbo.ad_group_read r WHERE r.GroupKey = fse.GroupKey AND r.LastFoundAt IS NOT NULL)
             AND EXISTS (
                SELECT 1 FROM dbo.bridge_group_membership bgm
                JOIN dbo.dim_user u ON u.UserKey = bgm.UserKey
                WHERE bgm.GroupKey = fse.GroupKey
                  AND (u.Username IN (SELECT Name FROM @n) OR u.Email IN (SELECT Name FROM @n))))
         OR (fse.MemberType = 'Group' AND EXISTS (
                SELECT 1 FROM dbo.ad_group_member m
                WHERE m.GroupKey = fse.GroupKey
                  AND ((@Sid IS NOT NULL AND m.ObjectSid = @Sid)
                    OR (@AccountName IS NOT NULL AND m.DomainName + N'\' + m.SamAccountName = @AccountName))))
          );

    BEGIN TRANSACTION;

    -- Two requests from one user at once each refresh: one at a time.
    DECLARE @lock NVARCHAR(255) = CONCAT(N'UserSafeScope:', @UserKey);
    EXEC sys.sp_getapplock @Resource = @lock, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 60000;

    DELETE FROM web.user_safe_scope WHERE UserKey = @UserKey;
    INSERT INTO web.user_safe_scope (UserKey, SafeKey) SELECT @UserKey, SafeKey FROM @safes;

    DECLARE @count INT = (SELECT COUNT(*) FROM @safes);
    UPDATE web.user_scope_identity
    SET Sid = @Sid, AccountName = @AccountName, Names = @Names, SafeCount = @count, RefreshedAt = SYSUTCDATETIME()
    WHERE UserKey = @UserKey;
    IF @@ROWCOUNT = 0
        INSERT INTO web.user_scope_identity (UserKey, Sid, AccountName, Names, SafeCount)
        VALUES (@UserKey, @Sid, @AccountName, @Names, @count);

    COMMIT TRANSACTION;

    SELECT @count AS SafeCount;
END
GO

/* ----------------------------------------------------------------------------
   4. Row-level security. Each predicate passes every row when the session
      has no BlueTrack.ScopeUserKey (the normal case), so only a scoped
      user's request pays for the lookup.
   ---------------------------------------------------------------------------- */
IF EXISTS (SELECT 1 FROM sys.security_policies WHERE name = 'SafeScopePolicy' AND SCHEMA_NAME(schema_id) = 'web')
    DROP SECURITY POLICY web.SafeScopePolicy;
GO

CREATE OR ALTER FUNCTION web.fn_SafeScopeBySafe(@SafeKey INT)
RETURNS TABLE
WITH SCHEMABINDING
AS
RETURN
    SELECT 1 AS IsVisible
    WHERE SESSION_CONTEXT(N'BlueTrack.ScopeUserKey') IS NULL
       OR EXISTS (SELECT 1 FROM web.user_safe_scope s
                  WHERE s.UserKey = CAST(SESSION_CONTEXT(N'BlueTrack.ScopeUserKey') AS INT) AND s.SafeKey = @SafeKey);
GO

CREATE OR ALTER FUNCTION web.fn_SafeScopeByAccount(@AccountKey BIGINT)
RETURNS TABLE
WITH SCHEMABINDING
AS
RETURN
    SELECT 1 AS IsVisible
    WHERE SESSION_CONTEXT(N'BlueTrack.ScopeUserKey') IS NULL
       OR EXISTS (SELECT 1 FROM dbo.fact_account a
                  JOIN web.user_safe_scope s ON s.SafeKey = a.SafeKey
                  WHERE a.AccountKey = @AccountKey
                    AND s.UserKey = CAST(SESSION_CONTEXT(N'BlueTrack.ScopeUserKey') AS INT));
GO

-- A Risk Exception is visible when its account is, or when it is for an application one of whose Safes is.
CREATE OR ALTER FUNCTION web.fn_SafeScopeByException(@AccountKey BIGINT, @ApplicationKey INT)
RETURNS TABLE
WITH SCHEMABINDING
AS
RETURN
    SELECT 1 AS IsVisible
    WHERE SESSION_CONTEXT(N'BlueTrack.ScopeUserKey') IS NULL
       OR EXISTS (SELECT 1 FROM dbo.fact_account a
                  JOIN web.user_safe_scope s ON s.SafeKey = a.SafeKey
                  WHERE a.AccountKey = @AccountKey
                    AND s.UserKey = CAST(SESSION_CONTEXT(N'BlueTrack.ScopeUserKey') AS INT))
       OR EXISTS (SELECT 1 FROM dbo.dim_safe d
                  JOIN web.user_safe_scope s ON s.SafeKey = d.SafeKey
                  WHERE d.ApplicationKey = @ApplicationKey
                    AND s.UserKey = CAST(SESSION_CONTEXT(N'BlueTrack.ScopeUserKey') AS INT));
GO

CREATE SECURITY POLICY web.SafeScopePolicy
    ADD FILTER PREDICATE web.fn_SafeScopeBySafe(SafeKey) ON dbo.dim_safe,
    ADD FILTER PREDICATE web.fn_SafeScopeBySafe(SafeKey) ON dbo.fact_account,
    ADD FILTER PREDICATE web.fn_SafeScopeBySafe(SafeKey) ON dbo.fact_safe_entitlement,
    ADD FILTER PREDICATE web.fn_SafeScopeByAccount(AccountKey) ON dbo.fact_account_progress,
    ADD FILTER PREDICATE web.fn_SafeScopeByException(AccountKey, ApplicationKey) ON web.risk_exception
WITH (STATE = ON, SCHEMABINDING = ON);
GO

PRINT '96_BlueTrack_SafeScoping.sql complete.';
GO
