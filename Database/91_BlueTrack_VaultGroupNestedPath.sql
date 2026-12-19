/* ============================================================================
   91_BlueTrack_VaultGroupNestedPath.sql

   RUN THIS AFTER 01-90. Guarded -- safe to re-run.

   D-411: a Vault group can have directory (LDAP) groups as members; PVWA's
   group list (UserGroups?includeMembers=true) gives each group's member ids,
   and a member id that is another group's id is that group. "Via Vault
   group" now names the groups between the Safe's member group and the
   person, as "Via AD group" does (D-333): "Via Vault group: Vault Admins >
   CyberArk Vault Admins".
   - bridge_group_membership.NestedPath: the groups in between, outermost
     first, joined with ' > '; NULL for a direct member and for Privilege
     Cloud (its export lists users only).
   - usp_Load_GroupMembership (as in 48, Self-Hosted block changed) walks
     nested groups up to 10 deep, so a nested group's users count as the outer
     group's members even when PVWA's list for the outer group leaves them
     out. A user listed directly and through a nested group gets the shortest
     nested path: the group is the likelier reason.
   - vw_safe_access_people (as in 66) and vw_cyberark_application_account_access
     (as in 48) add the path. AccessPath widens to NVARCHAR(1300).
   ============================================================================ */

USE $DatabaseName$;
GO

IF COL_LENGTH('dbo.bridge_group_membership', 'NestedPath') IS NULL
    ALTER TABLE dbo.bridge_group_membership ADD NestedPath NVARCHAR(1000) NULL;
GO

/* As in 48_BlueTrack_SelfHostedDirectExtras.sql; the Self-Hosted block walks nested groups (D-411). */
CREATE OR ALTER PROCEDURE usp_Load_GroupMembership
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @PrivCloudKey INT = (SELECT SourceSystemKey FROM dim_source_system WHERE SourceSystemCode = 'PRIVCLOUD');
    DECLARE @SelfHostedKey INT = (SELECT SourceSystemKey FROM dim_source_system WHERE SourceSystemCode = 'SELFHOSTED');
    DECLARE @Today DATE = CAST(SYSUTCDATETIME() AS DATE);

    DELETE bgm FROM bridge_group_membership bgm
        JOIN dim_group g ON g.GroupKey = bgm.GroupKey
        WHERE g.SourceSystemKey = @PrivCloudKey;

    INSERT INTO bridge_group_membership (GroupKey, UserKey, MemberLevel, SnapshotDate)
    SELECT DISTINCT g.GroupKey, u.UserKey, gm.MemberLevel, @Today
    FROM stg_pc_groupmembers gm
    JOIN dim_group g ON g.SourceSystemKey = @PrivCloudKey AND g.GroupName = gm.RootGroupName
    JOIN dim_user u  ON u.SourceSystemKey = @PrivCloudKey AND u.SourceUserId = gm.MemberID
    WHERE gm.MemberType = 'User';   -- only direct User members are handled; a future export containing Group-type nested members would need group-to-group expansion, not covered here

    -- D-281: Self-Hosted, with Direct staging only (users and groups share one id space; a member that is a group isn't a user).
    -- D-411: a member that is a group brings its own members, with the groups in between as NestedPath.
    IF dbo.fn_SelfHostedStagedByDirect() = 1
    BEGIN
        CREATE TABLE #walk (RootId BIGINT NOT NULL, MemberId BIGINT NOT NULL, NestedPath NVARCHAR(1000) NULL, Depth INT NOT NULL);

        WITH gm AS (SELECT DISTINCT GroupId, MemberId FROM stg_shd_group_members),
        grp AS (SELECT GroupId, MAX(GroupName) AS GroupName FROM stg_shd_groups GROUP BY GroupId),
        walk AS (
            SELECT gm.GroupId AS RootId, gm.MemberId, CAST(NULL AS NVARCHAR(1000)) AS NestedPath,
                   CAST(N'|' + CAST(gm.GroupId AS NVARCHAR(30)) + N'|' AS NVARCHAR(4000)) AS Seen, 0 AS Depth
            FROM gm
            UNION ALL
            SELECT w.RootId, gm.MemberId, CAST(LEFT(ISNULL(w.NestedPath + N' > ', N'') + grp.GroupName, 1000) AS NVARCHAR(1000)),
                   CAST(w.Seen + CAST(w.MemberId AS NVARCHAR(30)) + N'|' AS NVARCHAR(4000)), w.Depth + 1
            FROM walk w
            JOIN grp ON grp.GroupId = w.MemberId
            JOIN gm ON gm.GroupId = w.MemberId
            WHERE w.Depth < 10 AND w.Seen NOT LIKE N'%|' + CAST(w.MemberId AS NVARCHAR(30)) + N'|%'
        )
        INSERT INTO #walk (RootId, MemberId, NestedPath, Depth)
        SELECT RootId, MemberId, NestedPath, Depth FROM walk;

        DELETE bgm FROM bridge_group_membership bgm
            JOIN dim_group g ON g.GroupKey = bgm.GroupKey
            WHERE g.SourceSystemKey = @SelfHostedKey;

        INSERT INTO bridge_group_membership (GroupKey, UserKey, MemberLevel, SnapshotDate, NestedPath)
        SELECT x.GroupKey, x.UserKey, NULL, @Today, x.NestedPath
        FROM (
            SELECT g.GroupKey, u.UserKey, w.NestedPath,
                   ROW_NUMBER() OVER (PARTITION BY g.GroupKey, u.UserKey
                                      ORDER BY CASE WHEN w.Depth = 0 THEN 1 ELSE 0 END, w.Depth, w.NestedPath) AS rn
            FROM #walk w
            JOIN dim_group g ON g.SourceSystemKey = @SelfHostedKey AND g.SourceGroupId = CAST(w.RootId AS NVARCHAR(100))
            JOIN dim_user u  ON u.SourceSystemKey = @SelfHostedKey AND u.SourceUserId = CAST(w.MemberId AS NVARCHAR(100))
        ) x
        WHERE x.rn = 1;
    END
END
GO

/* As in 66_BlueTrack_AdNestedGroupPath.sql; a Vault group member's AccessPath adds the nested groups (D-411). */
CREATE OR ALTER VIEW dbo.vw_safe_access_people AS
SELECT fse.SafeKey, fse.EntitlementKey, u.UserKey AS VaultUserKey, u.Username AS PersonName,
       CAST(NULL AS NVARCHAR(256)) AS DomainName, CAST(NULL AS NVARCHAR(256)) AS SamAccountName,
       NULLIF(LTRIM(CONCAT(u.FirstName, N' ', u.LastName)), N'') AS DisplayName, CAST(1 AS BIT) AS IsEnabled,
       CAST(N'Direct' AS NVARCHAR(1300)) AS AccessPath, u.UserType
FROM dbo.fact_safe_entitlement fse
JOIN dbo.dim_user u ON u.UserKey = fse.UserKey
WHERE fse.MemberType = 'User'
UNION ALL
SELECT fse.SafeKey, fse.EntitlementKey, u.UserKey, u.Username, NULL, NULL,
       NULLIF(LTRIM(CONCAT(u.FirstName, N' ', u.LastName)), N''), CAST(1 AS BIT),
       CAST(N'Via Vault group: ' + g.GroupName + ISNULL(N' > ' + bgm.NestedPath, N'') AS NVARCHAR(1300)), u.UserType
FROM dbo.fact_safe_entitlement fse
JOIN dbo.dim_group g ON g.GroupKey = fse.GroupKey
JOIN dbo.bridge_group_membership bgm ON bgm.GroupKey = g.GroupKey
JOIN dbo.dim_user u ON u.UserKey = bgm.UserKey
WHERE fse.MemberType = 'Group'
  AND NOT EXISTS (SELECT 1 FROM dbo.ad_group_read r WHERE r.GroupKey = g.GroupKey AND r.LastFoundAt IS NOT NULL)
UNION ALL
SELECT fse.SafeKey, fse.EntitlementKey, NULL, m.DomainName + N'\' + m.SamAccountName, m.DomainName, m.SamAccountName,
       m.DisplayName, m.IsEnabled, CAST(N'Via AD group: ' + g.GroupName + ISNULL(N' > ' + m.NestedPath, N'') AS NVARCHAR(1300)), NULL
FROM dbo.fact_safe_entitlement fse
JOIN dbo.dim_group g ON g.GroupKey = fse.GroupKey
JOIN dbo.ad_group_member m ON m.GroupKey = g.GroupKey
WHERE fse.MemberType = 'Group';
GO

/* As in 48_BlueTrack_SelfHostedDirectExtras.sql; "Via Vault group" adds the nested groups (D-411). */
CREATE OR ALTER VIEW dbo.vw_cyberark_application_account_access AS
SELECT fa.AccountKey, ca.CyberArkApplicationKey, ca.AppId, x.AccessPath, x.EntitlementKey
FROM dbo.fact_account fa
JOIN dbo.fact_safe_entitlement fse ON fse.SafeKey = fa.SafeKey
JOIN dbo.bridge_entitlement_permission bep ON bep.EntitlementKey = fse.EntitlementKey AND bep.IsGranted = 1
JOIN dbo.dim_permission p ON p.PermissionKey = bep.PermissionKey AND p.PermissionName = 'RetrieveAccounts'
CROSS APPLY (
    SELECT u.UserKey, CAST(N'Direct' AS NVARCHAR(1300)) AS AccessPath, fse.EntitlementKey
    FROM dbo.dim_user u WHERE fse.MemberType = 'User' AND u.UserKey = fse.UserKey
    UNION ALL
    SELECT bgm.UserKey, CAST(N'Via Vault group: ' + g.GroupName + ISNULL(N' > ' + bgm.NestedPath, N'') AS NVARCHAR(1300)), fse.EntitlementKey
    FROM dbo.dim_group g JOIN dbo.bridge_group_membership bgm ON bgm.GroupKey = g.GroupKey
    WHERE fse.MemberType = 'Group' AND g.GroupKey = fse.GroupKey
) x
JOIN dbo.dim_user au ON au.UserKey = x.UserKey AND au.UserType = '35'
JOIN dbo.dim_cyberark_application ca ON ca.SourceSystemKey = au.SourceSystemKey AND ca.AppId = au.Username AND ca.IsDeletedInSource = 0;
GO

PRINT '91_BlueTrack_VaultGroupNestedPath.sql complete.';
GO
