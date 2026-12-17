/* ============================================================================
   83_BlueTrack_AdDiscoveryScopes.sql

   RUN THIS AFTER 01-82. Guarded -- safe to re-run.

   D-385 (Claude_Docs/Planning_AD-Discovery-By-OU.md, step 1): AD Account
   Discovery also finds the users under chosen OUs, not only the members of
   inventoried Access Groups.

   - web.ad_discovery_scope: per LDAP domain, an OU to search (Include) or to
     leave out of the OU searches (Exclude), its whole subtree or that OU only,
     a base risk score (0-1000) for what is found there, and optionally a class
     to assign (applied before the classification rules).
   - web.discovered_account: FoundBy (Group | OU | Both), ScopeKey (the scope
     that found it), WhenCreated (the AD account's creation time). Existing
     rows were all found by group.
   - A fourth account class, Service, for rules, scopes and overrides.
   - usp_CalculateRiskScoreForAccessGroupSet and its two algorithms take an
     optional @ExtraRiskValue: the scope's base score, scored as one more value
     in the account's set (decision 3). Existing callers are unchanged.
   - Notification type AdDiscoveryNewOuAccount, off until turned on; audit
     event type AdDiscoveryScopeChanged.
   ============================================================================ */
USE $DatabaseName$;
GO

IF OBJECT_ID('web.ad_discovery_scope') IS NULL
BEGIN
    CREATE TABLE web.ad_discovery_scope (
        AdDiscoveryScopeKey INT IDENTITY(1,1) CONSTRAINT PK_ad_discovery_scope PRIMARY KEY,
        LdapConfigKey       INT            NOT NULL
            CONSTRAINT FK_ad_discovery_scope_LdapConfig REFERENCES web.ldap_config(LdapConfigKey) ON DELETE CASCADE,
        DistinguishedName   NVARCHAR(1000) NOT NULL,
        IsExclude           BIT            NOT NULL CONSTRAINT DF_ad_discovery_scope_IsExclude DEFAULT 0,
        IncludeSubtree      BIT            NOT NULL CONSTRAINT DF_ad_discovery_scope_IncludeSubtree DEFAULT 1,
        IsEnabled           BIT            NOT NULL CONSTRAINT DF_ad_discovery_scope_IsEnabled DEFAULT 1,
        BaseRiskScore       INT            NOT NULL CONSTRAINT DF_ad_discovery_scope_BaseRiskScore DEFAULT 0
            CONSTRAINT CK_ad_discovery_scope_BaseRiskScore CHECK (BaseRiskScore BETWEEN 0 AND 1000),
        AssignClass         NVARCHAR(20)   NULL
            CONSTRAINT CK_ad_discovery_scope_AssignClass CHECK (AssignClass IS NULL OR AssignClass IN ('Primary', 'Secondary', 'Admin', 'Service')),
        CreatedBy           INT            NULL CONSTRAINT FK_ad_discovery_scope_CreatedBy REFERENCES web.app_user(UserKey),
        CreatedDate         DATETIME2      NOT NULL CONSTRAINT DF_ad_discovery_scope_CreatedDate DEFAULT SYSUTCDATETIME(),
        ModifiedBy          INT            NULL CONSTRAINT FK_ad_discovery_scope_ModifiedBy REFERENCES web.app_user(UserKey),
        ModifiedDate        DATETIME2      NULL,
        CONSTRAINT UQ_ad_discovery_scope_Domain_Dn UNIQUE (LdapConfigKey, DistinguishedName)
    );
END
GO

IF COL_LENGTH('web.discovered_account', 'FoundBy') IS NULL
    ALTER TABLE web.discovered_account ADD FoundBy NVARCHAR(10) NOT NULL
        CONSTRAINT DF_discovered_account_FoundBy DEFAULT 'Group'
        CONSTRAINT CK_discovered_account_FoundBy CHECK (FoundBy IN ('Group', 'OU', 'Both'));
GO
IF COL_LENGTH('web.discovered_account', 'ScopeKey') IS NULL
    ALTER TABLE web.discovered_account ADD ScopeKey INT NULL
        CONSTRAINT FK_discovered_account_Scope REFERENCES web.ad_discovery_scope(AdDiscoveryScopeKey) ON DELETE SET NULL;
GO
IF COL_LENGTH('web.discovered_account', 'WhenCreated') IS NULL
    ALTER TABLE web.discovered_account ADD WhenCreated DATETIME2 NULL;
GO

-- The Service class: a rule can assign it, and so can a manual override.
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_account_classification_rule_AccountClass'
           AND definition NOT LIKE '%Service%')
    ALTER TABLE web.account_classification_rule DROP CONSTRAINT CK_account_classification_rule_AccountClass;
GO
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_account_classification_rule_AccountClass')
    ALTER TABLE web.account_classification_rule ADD CONSTRAINT CK_account_classification_rule_AccountClass
        CHECK (AccountClass IN ('Primary', 'Secondary', 'Admin', 'Service'));
GO
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_discovered_account_ClassOverride'
           AND definition NOT LIKE '%Service%')
    ALTER TABLE web.discovered_account DROP CONSTRAINT CK_discovered_account_ClassOverride;
GO
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_discovered_account_ClassOverride')
    ALTER TABLE web.discovered_account ADD CONSTRAINT CK_discovered_account_ClassOverride
        CHECK (ClassOverride IS NULL OR ClassOverride IN ('Primary', 'Secondary', 'Admin', 'Service', 'Unknown'));
GO

-- Decision 3: the scope's base score is one more risk value in the set.
CREATE OR ALTER PROCEDURE usp_CalculateRiskScore_DominantPlusTail_ForAccessGroupSet
    @AccessGroupKeys web.AccessGroupKeyList READONLY,
    @Score INT OUTPUT,
    @ExtraRiskValue INT = NULL
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @Decay FLOAT = 0.4;

    ;WITH RiskValues AS (
        SELECT RiskValue FROM web.ufn_ReachableRiskValues_ForAccessGroupSet(@AccessGroupKeys)
        UNION ALL
        SELECT @ExtraRiskValue WHERE @ExtraRiskValue IS NOT NULL
    ),
    Ranked AS (
        SELECT RiskValue, ROW_NUMBER() OVER (ORDER BY RiskValue DESC) AS RankNum
        FROM RiskValues
    )
    SELECT @Score = SUM(CASE WHEN RankNum = 1 THEN RiskValue ELSE CAST(ROUND(RiskValue * POWER(@Decay, RankNum - 1), 0) AS INT) END)
    FROM Ranked;

    SET @Score = ISNULL(@Score, 0);
    IF @Score > 1000 SET @Score = 1000;
    IF @Score < 0 SET @Score = 0;
END
GO

CREATE OR ALTER PROCEDURE usp_CalculateRiskScore_CombinedExposure_ForAccessGroupSet
    @AccessGroupKeys web.AccessGroupKeyList READONLY,
    @Score INT OUTPUT,
    @ExtraRiskValue INT = NULL
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @Values TABLE (RiskValue INT NOT NULL);
    INSERT INTO @Values (RiskValue)
    SELECT RiskValue FROM web.ufn_ReachableRiskValues_ForAccessGroupSet(@AccessGroupKeys) WHERE RiskValue IS NOT NULL
    UNION ALL
    SELECT @ExtraRiskValue WHERE @ExtraRiskValue IS NOT NULL;

    IF EXISTS (SELECT 1 FROM @Values WHERE RiskValue >= 1000)
    BEGIN
        SET @Score = 1000;
        RETURN;
    END

    DECLARE @LogProduct FLOAT;
    SELECT @LogProduct = SUM(LOG(1.0 - RiskValue / 1000.0))
    FROM @Values
    WHERE RiskValue < 1000;

    IF @LogProduct IS NULL
    BEGIN
        SET @Score = 0;
        RETURN;
    END

    SET @Score = CAST(ROUND(1000.0 * (1.0 - EXP(@LogProduct)), 0) AS INT);
END
GO

CREATE OR ALTER PROCEDURE usp_CalculateRiskScoreForAccessGroupSet
    @AccessGroupKeys web.AccessGroupKeyList READONLY,
    @Score INT OUTPUT,
    @ExtraRiskValue INT = NULL
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @Algorithm NVARCHAR(50) = (SELECT ActiveRiskAlgorithm FROM web.app_config);

    IF @Algorithm = 'DominantPlusTail'
        EXEC usp_CalculateRiskScore_DominantPlusTail_ForAccessGroupSet @AccessGroupKeys, @Score OUTPUT, @ExtraRiskValue;
    ELSE IF @Algorithm = 'CombinedExposure'
        EXEC usp_CalculateRiskScore_CombinedExposure_ForAccessGroupSet @AccessGroupKeys, @Score OUTPUT, @ExtraRiskValue;
    ELSE
        SET @Score = 0;
END
GO

INSERT INTO web.dim_notification_type (NotificationTypeName, Description, IsEnabled)
SELECT 'AdDiscoveryNewOuAccount', 'AD Account Discovery found accounts in a discovery OU that it had not seen before (D-385). One email per discovery run that found any, listing them, so accounts created without telling the identity team are noticed.', 0
WHERE NOT EXISTS (SELECT 1 FROM web.dim_notification_type WHERE NotificationTypeName = 'AdDiscoveryNewOuAccount');
GO

INSERT INTO web.dim_audit_event_type (EventTypeName, Description)
SELECT 'AdDiscoveryScopeChanged', 'An AD discovery scope (an OU searched or left out by AD Account Discovery) was added, changed or deleted'
WHERE NOT EXISTS (SELECT 1 FROM web.dim_audit_event_type WHERE EventTypeName = 'AdDiscoveryScopeChanged');
GO

PRINT '83_BlueTrack_AdDiscoveryScopes.sql complete.';
GO
