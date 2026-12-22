/* ============================================================================
   102_BlueTrack_DirectoryOwners.sql

   RUN THIS AFTER 01-101 (the Migrator runs scripts by number, D-433).
   Guarded -- safe to re-run.

   D-436: owners from the directory (the feature gaps plan, step 13a).
     web.directory_person          a person read from a directory: today
                                   Active Directory over LDAP (the domains
                                   with Use for integration on); Entra ID
                                   later. One row per directory object
                                   (DirectoryType + ExternalId: the SID).
                                   DirectoryState: Active, Disabled (the
                                   account is disabled) or NotFound (no
                                   longer in its domain) -- a person who
                                   isn't Active gets no owner emails.
     fact_account_progress.OwnerPersonKey
                                   the account's owner, when it is a
                                   directory person; OwnerName keeps the
                                   text (the person's display name when
                                   picked, or what an import or edit typed).
     web.dim_application.OwnerPersonKey, TechnicalPersonKey
                                   the same for an Application's owner and
                                   technical contact; OwnerName/OwnerEmail
                                   and TechnicalName/TechnicalEmail keep
                                   the text.
   Adding a column doesn't touch a column web.SafeScopePolicy is bound to,
   so the policy stays in place (D-429).
   ============================================================================ */
USE $DatabaseName$;
GO

IF OBJECT_ID('web.directory_person', 'U') IS NULL
BEGIN
    CREATE TABLE web.directory_person (
        DirectoryPersonKey   INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_directory_person PRIMARY KEY,
        DirectoryType        NVARCHAR(20)   NOT NULL CONSTRAINT DF_directory_person_DirectoryType DEFAULT N'AD',
        ExternalId           NVARCHAR(100)  NOT NULL,   -- AD: the objectSid as S-1-5-...
        DomainName           NVARCHAR(255)  NOT NULL,   -- AD: web.ldap_config.DomainName
        SamAccountName       NVARCHAR(256)  NOT NULL,
        UserPrincipalName    NVARCHAR(320)  NULL,
        Email                NVARCHAR(320)  NULL,
        DisplayName          NVARCHAR(300)  NULL,
        DirectoryState       NVARCHAR(20)   NOT NULL CONSTRAINT DF_directory_person_DirectoryState DEFAULT N'Active',
        LastReadAt           DATETIME2      NOT NULL CONSTRAINT DF_directory_person_LastReadAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_directory_person_External UNIQUE (DirectoryType, ExternalId),
        CONSTRAINT CK_directory_person_DirectoryType CHECK (DirectoryType IN (N'AD')),
        CONSTRAINT CK_directory_person_DirectoryState CHECK (DirectoryState IN (N'Active', N'Disabled', N'NotFound'))
    );
END
GO

IF COL_LENGTH('dbo.fact_account_progress', 'OwnerPersonKey') IS NULL
    ALTER TABLE dbo.fact_account_progress ADD OwnerPersonKey INT NULL
        CONSTRAINT FK_fact_account_progress_OwnerPerson REFERENCES web.directory_person(DirectoryPersonKey);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_fact_account_progress_OwnerPersonKey' AND object_id = OBJECT_ID('dbo.fact_account_progress'))
    CREATE INDEX IX_fact_account_progress_OwnerPersonKey ON dbo.fact_account_progress (OwnerPersonKey) WHERE OwnerPersonKey IS NOT NULL;
GO

IF COL_LENGTH('web.dim_application', 'OwnerPersonKey') IS NULL
    ALTER TABLE web.dim_application ADD OwnerPersonKey INT NULL
        CONSTRAINT FK_dim_application_OwnerPerson REFERENCES web.directory_person(DirectoryPersonKey);
GO

IF COL_LENGTH('web.dim_application', 'TechnicalPersonKey') IS NULL
    ALTER TABLE web.dim_application ADD TechnicalPersonKey INT NULL
        CONSTRAINT FK_dim_application_TechnicalPerson REFERENCES web.directory_person(DirectoryPersonKey);
GO

-- The nightly refresh and the matching of free-text owners to directory people,
-- recorded once per run that changed something (as the system user).
INSERT INTO web.dim_audit_event_type (EventTypeName, Description)
SELECT v.EventTypeName, v.Description
FROM (VALUES
    ('DirectoryOwnersMatched', 'Owners typed as text were matched to directory people, or directory owners were re-read (D-436)')
) v(EventTypeName, Description)
WHERE NOT EXISTS (SELECT 1 FROM web.dim_audit_event_type t WHERE t.EventTypeName = v.EventTypeName);
GO

PRINT '102_BlueTrack_DirectoryOwners.sql complete.';
GO
