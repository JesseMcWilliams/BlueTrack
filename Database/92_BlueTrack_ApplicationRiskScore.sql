/* ============================================================================
   92_BlueTrack_ApplicationRiskScore.sql

   RUN THIS AFTER 01-91. Guarded -- safe to re-run.

   D-413: a CyberArk Application's risk score: the highest risk score among
   the accounts it can retrieve (D-412), lowered for each kind of
   authentication method it has. CyberArk: "Using an application with no
   authentication method configured is not recommended in any scenario.
   Best practice is to configure all methods for each application."
   - web.app_auth_method_discount: each kind of method and how much it
     lowers the score (percent). "certificate" covers both certificate
     types (serial number, attributes). Seeded with the user's choice,
     2026-12-18: allowed machines 15, OS user 15, path 10, hash 20,
     certificate 25.
   - web.app_config.ApplicationRiskFloorPercent: the score never goes below
     this share of the highest score it can reach (40).
   The score is worked out when it is shown, so a change applies at once.
   ============================================================================ */
USE $DatabaseName$;
GO

IF OBJECT_ID('web.app_auth_method_discount') IS NULL
    CREATE TABLE web.app_auth_method_discount (
        MethodKind      NVARCHAR(50)  NOT NULL CONSTRAINT PK_app_auth_method_discount PRIMARY KEY,
        DisplayName     NVARCHAR(100) NOT NULL,
        Description     NVARCHAR(500) NOT NULL,
        SortOrder       INT           NOT NULL,
        DiscountPercent INT           NOT NULL CONSTRAINT CK_app_auth_method_discount_Percent CHECK (DiscountPercent BETWEEN 0 AND 100)
    );
GO

INSERT INTO web.app_auth_method_discount (MethodKind, DisplayName, Description, SortOrder, DiscountPercent)
SELECT v.MethodKind, v.DisplayName, v.Description, v.SortOrder, v.DiscountPercent
FROM (VALUES
    (N'machineAddress', N'Allowed machines', N'The machines (address, host name or subnet) the application may ask from.', 1, 15),
    (N'osUser', N'OS user', N'The OS users the application may run as.', 2, 15),
    (N'path', N'Path', N'The application''s file or folder. A path that is only folders counts half.', 3, 10),
    (N'hash', N'Hash', N'The hash of the application''s file.', 4, 20),
    (N'certificate', N'Certificate', N'A client certificate, by serial number or by its attributes (Central Credential Provider).', 5, 25)
) v(MethodKind, DisplayName, Description, SortOrder, DiscountPercent)
WHERE NOT EXISTS (SELECT 1 FROM web.app_auth_method_discount d WHERE d.MethodKind = v.MethodKind);
GO

IF COL_LENGTH('web.app_config', 'ApplicationRiskFloorPercent') IS NULL
    ALTER TABLE web.app_config ADD ApplicationRiskFloorPercent INT NOT NULL
        CONSTRAINT DF_app_config_ApplicationRiskFloorPercent DEFAULT 40
        CONSTRAINT CK_app_config_ApplicationRiskFloorPercent CHECK (ApplicationRiskFloorPercent BETWEEN 0 AND 100);
GO

PRINT '92_BlueTrack_ApplicationRiskScore.sql complete.';
GO
