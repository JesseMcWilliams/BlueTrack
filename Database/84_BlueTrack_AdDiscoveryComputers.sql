/* ============================================================================
   84_BlueTrack_AdDiscoveryComputers.sql

   RUN THIS AFTER 01-83. Guarded -- safe to re-run.

   D-386 (Claude_Docs/Planning_AD-Discovery-By-OU.md, step 2): a discovery
   scope can also find computers, each of which becomes or updates a Target.

   - web.ad_discovery_scope: FindUsers (default on, as every scope did) and
     FindComputers (default off). An Include scope finds at least one of them;
     an Exclude scope leaves out both.
   - web.ad_discovery_run: TargetsFound (computers read over all domains) and
     TargetsCreated (of those, new Targets).
   ============================================================================ */
USE $DatabaseName$;
GO

IF COL_LENGTH('web.ad_discovery_scope', 'FindUsers') IS NULL
    ALTER TABLE web.ad_discovery_scope ADD FindUsers BIT NOT NULL
        CONSTRAINT DF_ad_discovery_scope_FindUsers DEFAULT 1;
GO
IF COL_LENGTH('web.ad_discovery_scope', 'FindComputers') IS NULL
    ALTER TABLE web.ad_discovery_scope ADD FindComputers BIT NOT NULL
        CONSTRAINT DF_ad_discovery_scope_FindComputers DEFAULT 0;
GO
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_ad_discovery_scope_FindsSomething')
    ALTER TABLE web.ad_discovery_scope ADD CONSTRAINT CK_ad_discovery_scope_FindsSomething
        CHECK (IsExclude = 1 OR FindUsers = 1 OR FindComputers = 1);
GO

IF COL_LENGTH('web.ad_discovery_run', 'TargetsFound') IS NULL
    ALTER TABLE web.ad_discovery_run ADD TargetsFound INT NULL;
GO
IF COL_LENGTH('web.ad_discovery_run', 'TargetsCreated') IS NULL
    ALTER TABLE web.ad_discovery_run ADD TargetsCreated INT NULL;
GO

PRINT '84_BlueTrack_AdDiscoveryComputers.sql complete.';
GO
