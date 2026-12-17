/* ============================================================================
   86_BlueTrack_AccountUse.sql

   RUN THIS AFTER 01-85. Guarded -- safe to re-run.

   D-390: where an account is used as another account's logon or reconcile
   account. fact_account.LinkedLogonAccount / LinkedReconcileAccount (and
   their keys, when that account is in BlueTrack) come from PVWA's classic
   account details (D-280, Self-Hosted Direct only).

   - dbo.vw_account_use: one row per current use -- an account that is not
     deleted, in BlueTrack or in CyberArk, naming its logon or reconcile
     account. UsedAccountKey is NULL when BlueTrack doesn't track that
     account; UsedAccountName is always PVWA's "Safe\Name".
   - Indexes on the two key columns, for the account page's "Used by", the
     Accounts list's Used as column and filter, and the report.
   ============================================================================ */
USE $DatabaseName$;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_fact_account_LinkedLogonAccountKey' AND object_id = OBJECT_ID('dbo.fact_account'))
    CREATE NONCLUSTERED INDEX IX_fact_account_LinkedLogonAccountKey ON dbo.fact_account (LinkedLogonAccountKey);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_fact_account_LinkedReconcileAccountKey' AND object_id = OBJECT_ID('dbo.fact_account'))
    CREATE NONCLUSTERED INDEX IX_fact_account_LinkedReconcileAccountKey ON dbo.fact_account (LinkedReconcileAccountKey);
GO

CREATE OR ALTER VIEW dbo.vw_account_use AS
SELECT u.LinkedLogonAccountKey AS UsedAccountKey, u.LinkedLogonAccount AS UsedAccountName,
       CAST(N'Logon' AS NVARCHAR(10)) AS UseType, u.AccountKey, u.SafeKey
FROM dbo.fact_account u
WHERE u.LinkedLogonAccount IS NOT NULL AND u.IsDeleted = 0 AND u.IsDeletedInSource = 0
UNION ALL
SELECT u.LinkedReconcileAccountKey, u.LinkedReconcileAccount,
       CAST(N'Reconcile' AS NVARCHAR(10)), u.AccountKey, u.SafeKey
FROM dbo.fact_account u
WHERE u.LinkedReconcileAccount IS NOT NULL AND u.IsDeleted = 0 AND u.IsDeletedInSource = 0;
GO
