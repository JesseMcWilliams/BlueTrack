using System.Globalization;
using BlueTrack.Api.Data;
using Dapper;

namespace BlueTrack.Api.Notifications;

/// <summary>D-437: an account's owner who can be emailed: a directory person (D-436) who is Active and has an email address.</summary>
public sealed record AccountOwner(long AccountKey, int PersonKey, string Email, string? Name);

/// <summary>
/// D-437: the owners of accounts, for the account notification types whose "Email account owners" switch is on
/// (web.dim_notification_type.EmailAccountOwners). Only an owner linked to a directory person who is Active and has an
/// email address is emailed: text owners and people who left aren't. Each owner gets one email, listing only their
/// accounts, with its own DedupKey (<see cref="DedupKeyFor"/>), and it is never posted to webhooks.
/// </summary>
public sealed class AccountOwners(IDbConnectionFactory connectionFactory, NotificationRepository notificationRepository)
{
    /// <summary>The types that can email account owners.</summary>
    public static readonly IReadOnlySet<string> Types = new HashSet<string>(StringComparer.Ordinal)
    {
        RemediationOverdueCheck.TypeName, CpmHealthCheck.TypeName, OverdueRiskExceptionsCheck.TypeName, RiskExceptionRemindersCheck.TypeName
    };

    /// <summary>The Email is lower case in the key's hash, so two people sharing an address get one email.</summary>
    public static string DedupKeyFor(string baseKey, string email) => $"{baseKey}|accountowner:{RiskExceptionRemindersCheck.EmailHash(email)}";

    public static string Greeting(string? name) => string.IsNullOrWhiteSpace(name) ? "Hello" : "Hello " + name.Trim();

    public Task<bool> IsOnAsync(string notificationTypeName) => notificationRepository.EmailsAccountOwnersAsync(notificationTypeName);

    /// <summary>The emailable owners of these accounts (not deleted), at most one per account.</summary>
    public async Task<IReadOnlyList<AccountOwner>> ForAccountsAsync(IEnumerable<long> accountKeys)
    {
        var keys = string.Join(',', accountKeys.Distinct().Select(k => k.ToString(CultureInfo.InvariantCulture)));
        if (keys.Length == 0) return [];
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<AccountOwner>($"""
            SELECT fap.AccountKey, dp.DirectoryPersonKey AS PersonKey, LTRIM(RTRIM(dp.Email)) AS Email, dp.DisplayName AS Name
            FROM (SELECT DISTINCT CAST(value AS BIGINT) AS AccountKey FROM STRING_SPLIT(@keys, ',')) k
            JOIN dbo.fact_account_progress fap ON fap.AccountKey = k.AccountKey
            JOIN dbo.fact_account fa ON fa.AccountKey = fap.AccountKey
            {PersonJoinSql}
            WHERE fa.IsDeleted = 0
            """, new { keys });
        return rows.AsList();
    }

    /// <summary>
    /// Joins web.directory_person dp to fact_account_progress fap for an owner who can be emailed. Shared by the
    /// queries that list owners' rows (RemediationOverdueCheck, RiskExceptionRepository, RiskExceptionExpiryRepository).
    /// </summary>
    public const string PersonJoinSql = """
        JOIN web.directory_person dp ON dp.DirectoryPersonKey = fap.OwnerPersonKey
                                    AND dp.DirectoryState = N'Active' AND NULLIF(LTRIM(RTRIM(dp.Email)), N'') IS NOT NULL
        """;
}
