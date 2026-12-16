/* ============================================================================
   82_BlueTrack_DataProtectionKeys.sql

   RUN THIS AFTER 01-81. Guarded -- safe to re-run.

   D-381 (the user, 2026-12-16: "Use the database."):
   web.data_protection_key holds the API's ASP.NET Core Data Protection key
   ring: the keys that sign and encrypt the sign-in cookie (and anything else
   the framework protects). Before this they were kept where the framework
   found room for the app pool's account (its user profile, the registry, or
   only in memory), so a recycle or a move to another server could sign
   everyone out.
   - One row per key (or revocation) the framework writes: its name
     ("key-<guid>") and its XML. Keys last 90 days and a new one is made
     before the old one expires, so the table grows by a few rows a year.
   - Each key's secret is encrypted with Windows DPAPI for this server
     (LocalMachine), so a copy of the table, or of a backup, is no use on
     another machine. Restored on another server, the keys can't be read:
     the API makes a new one and everyone signs in again.
   ============================================================================ */
USE $DatabaseName$;
GO

IF OBJECT_ID('web.data_protection_key', 'U') IS NULL
    CREATE TABLE web.data_protection_key (
        DataProtectionKeyId INT IDENTITY(1,1) CONSTRAINT PK_data_protection_key PRIMARY KEY,
        FriendlyName        NVARCHAR(200) NOT NULL,
        Xml                 NVARCHAR(MAX) NOT NULL,
        CreatedAt           DATETIME2     NOT NULL CONSTRAINT DF_data_protection_key_CreatedAt DEFAULT SYSUTCDATETIME()
    );
GO
