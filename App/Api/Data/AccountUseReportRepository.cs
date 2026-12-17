using Dapper;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Data;

/// <summary>D-390 (86_BlueTrack_AccountUse.sql): Reports > Logon and Reconcile Accounts, from dbo.vw_account_use.</summary>
public sealed class AccountUseReportRepository(IDbConnectionFactory connectionFactory)
{
    /// <summary>
    /// Every account used as a logon or reconcile account: failing or deleted ones first (each stops the accounts that
    /// depend on it), then the most used.
    /// </summary>
    public async Task<IReadOnlyList<AccountUseReportRow>> GetAsync()
    {
        using var connection = connectionFactory.Create();
        return (await connection.QueryAsync<AccountUseReportRow>("""
            WITH g AS (
                SELECT au.UsedAccountKey,
                       CASE WHEN au.UsedAccountKey IS NULL THEN au.UsedAccountName END AS UntrackedName,
                       MIN(au.UsedAccountName) AS CyberArkName,
                       SUM(CASE WHEN au.UseType = N'Logon' THEN 1 ELSE 0 END) AS LogonUses,
                       SUM(CASE WHEN au.UseType = N'Reconcile' THEN 1 ELSE 0 END) AS ReconcileUses
                FROM dbo.vw_account_use au
                GROUP BY au.UsedAccountKey, CASE WHEN au.UsedAccountKey IS NULL THEN au.UsedAccountName END
            )
            SELECT CAST(g.UsedAccountKey AS BIGINT) AS AccountKey, g.CyberArkName, fa.UserName, fa.Address, sf.SafeKey, sf.SafeName, ss.SourceSystemName,
                   CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.fact_account_progress p WHERE p.AccountKey = g.UsedAccountKey) THEN 1 ELSE 0 END AS BIT) AS HasPage,
                   CAST(CASE WHEN fa.IsDeleted = 1 OR fa.IsDeletedInSource = 1 THEN 1 ELSE 0 END AS BIT) AS IsDeleted,
                   g.LogonUses, g.ReconcileUses, safes.UsingSafes,
                   fa.CPMStatus, fa.CpmFailureSince, fa.LastVerifiedDate, fa.LastReconciledDate, fa.LastCPMModifiedDate
            FROM g
            LEFT JOIN dbo.fact_account fa ON fa.AccountKey = g.UsedAccountKey
            LEFT JOIN dbo.dim_safe sf ON sf.SafeKey = fa.SafeKey
            LEFT JOIN dbo.dim_source_system ss ON ss.SourceSystemKey = fa.SourceSystemKey
            OUTER APPLY (
                SELECT STRING_AGG(CAST(s.SafeName AS NVARCHAR(MAX)), N', ') WITHIN GROUP (ORDER BY s.SafeName) AS UsingSafes
                FROM (SELECT DISTINCT us.SafeName
                      FROM dbo.vw_account_use a2
                      JOIN dbo.dim_safe us ON us.SafeKey = a2.SafeKey
                      WHERE (g.UsedAccountKey IS NOT NULL AND a2.UsedAccountKey = g.UsedAccountKey)
                         OR (g.UsedAccountKey IS NULL AND a2.UsedAccountKey IS NULL AND a2.UsedAccountName = g.UntrackedName)) s
            ) safes
            ORDER BY CASE WHEN fa.CPMStatus = N'failure' OR fa.IsDeleted = 1 OR fa.IsDeletedInSource = 1 THEN 0 ELSE 1 END,
                     g.LogonUses + g.ReconcileUses DESC, g.CyberArkName, g.UsedAccountKey
            """)).AsList();
    }
}
