/* ============================================================================
   95_BlueTrack_ApiKeyPermissions.sql

   RUN THIS AFTER 01-94. Guarded -- safe to re-run.

   D-428: per-key API permissions (the feature gaps plan, step 8, option C).
   - web.api_key.LimitPermissions: 0 = the key has its role's permissions
     (every key made before this script, until it is edited); 1 = only the
     permissions listed for it in web.api_key_permission that its role also
     has. Either way never ApiAccessRules.NeverGranted, and never Admin.
   - web.api_key_permission: the permissions chosen for a key. Deleted with
     the key, or with the permission.
   ============================================================================ */
USE $DatabaseName$;
GO

IF COL_LENGTH('web.api_key', 'LimitPermissions') IS NULL
    ALTER TABLE web.api_key ADD
        LimitPermissions BIT NOT NULL CONSTRAINT DF_api_key_LimitPermissions DEFAULT 0;
GO

IF OBJECT_ID('web.api_key_permission', 'U') IS NULL
BEGIN
    CREATE TABLE web.api_key_permission (
        ApiKeyKey     INT NOT NULL CONSTRAINT FK_api_key_permission_ApiKey REFERENCES web.api_key(ApiKeyKey) ON DELETE CASCADE,
        PermissionKey INT NOT NULL CONSTRAINT FK_api_key_permission_Permission REFERENCES web.app_permission(PermissionKey) ON DELETE CASCADE,
        CONSTRAINT PK_api_key_permission PRIMARY KEY (ApiKeyKey, PermissionKey)
    );
END
GO

PRINT '95_BlueTrack_ApiKeyPermissions.sql complete.';
GO
