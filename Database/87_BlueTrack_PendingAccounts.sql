/* ============================================================================
   87_BlueTrack_PendingAccounts.sql

   RUN THIS AFTER 01-86. Guarded -- safe to re-run.

   D-391: CyberArk's Pending Accounts list (the accounts its discovery found,
   not yet onboarded) as a source of its own, read by Self-Hosted Direct.
   - web.cyberark_source_config.ReadPendingAccounts: the option on Edit
     CyberArk sources, off by default. PVWA's Get discovered accounts needs
     the pull's user in Vault Admins or PVWAAccountsFeedAdmins.
   - web.pending_account: the list as the last pull read it, replaced by each
     pull that read it, and emptied by a pull while the option is off. Like
     DNA (D-342), an account in it can be tracked in BlueTrack: it becomes an
     account of the source PENDING at the first stage. TrackedAccountKey is
     the BlueTrack account it is (its own, tracked before, or one from another
     source with the same user name and address, or the same SID).
   - dbo.dim_source_system PENDING. A tracked pending account is a feed
     account to dbo.usp_Link_FeedAccounts, so once CyberArk has it (same user
     name and address) it is linked and moves to Onboarded.
   ============================================================================ */
USE $DatabaseName$;
GO

IF COL_LENGTH('web.cyberark_source_config', 'ReadPendingAccounts') IS NULL
    ALTER TABLE web.cyberark_source_config ADD
        ReadPendingAccounts BIT NOT NULL CONSTRAINT DF_cyberark_source_config_ReadPendingAccounts DEFAULT 0;
GO

IF NOT EXISTS (SELECT 1 FROM dbo.dim_source_system WHERE SourceSystemCode = 'PENDING')
    INSERT INTO dbo.dim_source_system (SourceSystemCode, SourceSystemName) VALUES ('PENDING', 'CyberArk Pending Accounts');
GO

IF OBJECT_ID('web.pending_account', 'U') IS NULL
    CREATE TABLE web.pending_account (
        PendingAccountKey     INT IDENTITY(1,1) CONSTRAINT PK_pending_account PRIMARY KEY,
        PendingId             NVARCHAR(100)  NOT NULL,   -- PVWA's id, in the PasswordManager_Pending Safe
        FileName              NVARCHAR(500)  NULL,       -- its name in that Safe
        UserName              NVARCHAR(300)  NOT NULL,
        Address               NVARCHAR(300)  NOT NULL,
        Domain                NVARCHAR(300)  NULL,
        PlatformType          NVARCHAR(100)  NULL,       -- Windows Server Local, Windows Domain, Unix, ...
        AccountType           NVARCHAR(100)  NULL,       -- additionalProperties.AccountType (Local, Domain)
        IsPrivileged          BIT            NULL,
        PrivilegedCriteria    NVARCHAR(1000) NULL,
        IsEnabled             BIT            NULL,
        OsGroups              NVARCHAR(2000) NULL,
        OsVersion             NVARCHAR(300)  NULL,
        OsFamily              NVARCHAR(50)   NULL,
        UserDisplayName       NVARCHAR(300)  NULL,
        Description           NVARCHAR(1000) NULL,
        OrganizationalUnit    NVARCHAR(1000) NULL,
        Sid                   NVARCHAR(200)  NULL,
        DiscoveredAt          DATETIME2      NULL,
        LastLogonAt           DATETIME2      NULL,
        PasswordLastSetAt     DATETIME2      NULL,
        PasswordExpiresAt     DATETIME2      NULL,
        PasswordNeverExpires  BIT            NULL,
        DependencyCount       INT            NULL,
        ReadAt                DATETIME2      NOT NULL,
        TrackedAccountKey     BIGINT         NULL,
        TrackedBy             NVARCHAR(250)  NULL        -- a person's name; NULL when it matched a BlueTrack account by itself
    );
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_pending_account_UserAddress' AND object_id = OBJECT_ID('web.pending_account'))
    CREATE INDEX IX_pending_account_UserAddress ON web.pending_account (UserName, Address);
GO

INSERT INTO web.dim_audit_event_type (EventTypeName, Description)
SELECT v.EventTypeName, v.Description
FROM (VALUES
    ('PendingAccountsTracked', 'Accounts from CyberArk''s Pending Accounts list were tracked in BlueTrack (D-391)')
) v(EventTypeName, Description)
WHERE NOT EXISTS (SELECT 1 FROM web.dim_audit_event_type t WHERE t.EventTypeName = v.EventTypeName);
GO

PRINT '87_BlueTrack_PendingAccounts.sql complete.';
GO
