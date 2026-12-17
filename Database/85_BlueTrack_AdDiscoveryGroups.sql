/* ============================================================================
   85_BlueTrack_AdDiscoveryGroups.sql

   RUN THIS AFTER 01-84. Guarded -- safe to re-run.

   D-387 (Claude_Docs/Planning_AD-Discovery-By-OU.md, step 3): a discovery
   scope can also find groups, each of which becomes or updates an Access
   Group; a group the scope no longer finds is flagged, never deleted.

   - web.ad_discovery_scope: FindGroups (default off). An Include scope finds
     at least one of users, computers and groups.
   - web.dim_access_group: AdScopeKey (the scope that last found the group;
     NULL for a group discovery never found, or whose scope was deleted),
     AdLastFoundAt, and AdMissingSince (set when that scope's search no
     longer finds it; cleared when it is found again).
   - web.ad_discovery_run: GroupsFound, GroupsCreated, GroupsMissing.
   ============================================================================ */
USE $DatabaseName$;
GO

IF COL_LENGTH('web.ad_discovery_scope', 'FindGroups') IS NULL
    ALTER TABLE web.ad_discovery_scope ADD FindGroups BIT NOT NULL
        CONSTRAINT DF_ad_discovery_scope_FindGroups DEFAULT 0;
GO
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_ad_discovery_scope_FindsSomething'
           AND definition NOT LIKE '%FindGroups%')
    ALTER TABLE web.ad_discovery_scope DROP CONSTRAINT CK_ad_discovery_scope_FindsSomething;
GO
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_ad_discovery_scope_FindsSomething')
    ALTER TABLE web.ad_discovery_scope ADD CONSTRAINT CK_ad_discovery_scope_FindsSomething
        CHECK (IsExclude = 1 OR FindUsers = 1 OR FindComputers = 1 OR FindGroups = 1);
GO

IF COL_LENGTH('web.dim_access_group', 'AdScopeKey') IS NULL
    ALTER TABLE web.dim_access_group ADD AdScopeKey INT NULL
        CONSTRAINT FK_dim_access_group_AdScope REFERENCES web.ad_discovery_scope(AdDiscoveryScopeKey) ON DELETE SET NULL;
GO
IF COL_LENGTH('web.dim_access_group', 'AdLastFoundAt') IS NULL
    ALTER TABLE web.dim_access_group ADD AdLastFoundAt DATETIME2 NULL;
GO
IF COL_LENGTH('web.dim_access_group', 'AdMissingSince') IS NULL
    ALTER TABLE web.dim_access_group ADD AdMissingSince DATETIME2 NULL;
GO

IF COL_LENGTH('web.ad_discovery_run', 'GroupsFound') IS NULL
    ALTER TABLE web.ad_discovery_run ADD GroupsFound INT NULL;
GO
IF COL_LENGTH('web.ad_discovery_run', 'GroupsCreated') IS NULL
    ALTER TABLE web.ad_discovery_run ADD GroupsCreated INT NULL;
GO
IF COL_LENGTH('web.ad_discovery_run', 'GroupsMissing') IS NULL
    ALTER TABLE web.ad_discovery_run ADD GroupsMissing INT NULL;
GO

PRINT '85_BlueTrack_AdDiscoveryGroups.sql complete.';
GO
