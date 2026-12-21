using System.Globalization;
using BlueTrack.Api.Data;
using Dapper;

namespace BlueTrack.Api.Notifications;

/// <summary>An active recipient limited to some Applications (web.notification_recipient_application, D-431).</summary>
public sealed record LimitedRecipient(int RecipientKey, string Email, IReadOnlySet<int> ApplicationKeys)
{
    public bool Covers(IEnumerable<int> applicationKeys) => applicationKeys.Any(ApplicationKeys.Contains);
}

/// <summary>
/// D-431: the recipients limited to chosen Applications, and which Applications a record belongs to, so an
/// Application-related email can go to them with only their rows. An account belongs to its Safe's Application and to
/// the one set on its progress record; a Risk Exception to its own Application and to its account's; a Safe to its
/// Application (as OverdueRiskExceptionsCheck's application owners). A limited recipient's email has its own DedupKey
/// (<see cref="DedupKeyFor"/>), so each is claimed, sent and retried on its own.
/// </summary>
public sealed class ApplicationRecipients(IDbConnectionFactory connectionFactory)
{
    public static string DedupKeyFor(string baseKey, int recipientKey) =>
        $"{baseKey}|recipient:{recipientKey.ToString(CultureInfo.InvariantCulture)}";

    public async Task<IReadOnlyList<LimitedRecipient>> GetAsync()
    {
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<(int RecipientKey, string Email, int ApplicationKey)>("""
            SELECT r.RecipientKey, r.Email, ra.ApplicationKey
            FROM web.notification_recipient r
            JOIN web.notification_recipient_application ra ON ra.RecipientKey = r.RecipientKey
            WHERE r.IsActive = 1
            ORDER BY r.RecipientKey
            """);
        return rows.GroupBy(r => (r.RecipientKey, r.Email))
            .Select(g => new LimitedRecipient(g.Key.RecipientKey, g.Key.Email, g.Select(r => r.ApplicationKey).ToHashSet()))
            .ToList();
    }

    public async Task<IReadOnlyDictionary<long, IReadOnlySet<int>>> ForAccountsAsync(IEnumerable<long> accountKeys)
    {
        var keys = Csv(accountKeys);
        if (keys.Length == 0) return new Dictionary<long, IReadOnlySet<int>>();
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<(long Key, int ApplicationKey)>("""
            WITH k AS (SELECT DISTINCT CAST(value AS BIGINT) AS AccountKey FROM STRING_SPLIT(@keys, ','))
            SELECT k.AccountKey, ds.ApplicationKey FROM k
            JOIN dbo.fact_account fa ON fa.AccountKey = k.AccountKey JOIN dbo.dim_safe ds ON ds.SafeKey = fa.SafeKey
            WHERE ds.ApplicationKey IS NOT NULL
            UNION
            SELECT k.AccountKey, fap.ApplicationKey FROM k
            JOIN dbo.fact_account_progress fap ON fap.AccountKey = k.AccountKey
            WHERE fap.ApplicationKey IS NOT NULL
            """, new { keys });
        return Group(rows);
    }

    public async Task<IReadOnlyDictionary<long, IReadOnlySet<int>>> ForExceptionsAsync(IEnumerable<int> exceptionKeys)
    {
        var keys = Csv(exceptionKeys.Select(k => (long)k));
        if (keys.Length == 0) return new Dictionary<long, IReadOnlySet<int>>();
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<(long Key, int ApplicationKey)>("""
            WITH k AS (SELECT DISTINCT CAST(value AS INT) AS ExceptionKey FROM STRING_SPLIT(@keys, ','))
            SELECT CAST(re.ExceptionKey AS BIGINT), re.ApplicationKey FROM k
            JOIN web.risk_exception re ON re.ExceptionKey = k.ExceptionKey WHERE re.ApplicationKey IS NOT NULL
            UNION
            SELECT CAST(re.ExceptionKey AS BIGINT), ds.ApplicationKey FROM k
            JOIN web.risk_exception re ON re.ExceptionKey = k.ExceptionKey
            JOIN dbo.fact_account fa ON fa.AccountKey = re.AccountKey JOIN dbo.dim_safe ds ON ds.SafeKey = fa.SafeKey
            WHERE ds.ApplicationKey IS NOT NULL
            UNION
            SELECT CAST(re.ExceptionKey AS BIGINT), fap.ApplicationKey FROM k
            JOIN web.risk_exception re ON re.ExceptionKey = k.ExceptionKey
            JOIN dbo.fact_account_progress fap ON fap.AccountKey = re.AccountKey
            WHERE fap.ApplicationKey IS NOT NULL
            """, new { keys });
        return Group(rows);
    }

    public async Task<IReadOnlyDictionary<long, IReadOnlySet<int>>> ForSafesAsync(IEnumerable<int> safeKeys)
    {
        var keys = Csv(safeKeys.Select(k => (long)k));
        if (keys.Length == 0) return new Dictionary<long, IReadOnlySet<int>>();
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<(long Key, int ApplicationKey)>("""
            SELECT CAST(ds.SafeKey AS BIGINT), ds.ApplicationKey
            FROM (SELECT DISTINCT CAST(value AS INT) AS SafeKey FROM STRING_SPLIT(@keys, ',')) k
            JOIN dbo.dim_safe ds ON ds.SafeKey = k.SafeKey WHERE ds.ApplicationKey IS NOT NULL
            """, new { keys });
        return Group(rows);
    }

    /// <summary>The rows a limited recipient may see: those belonging to one of their Applications.</summary>
    public static List<T> RowsFor<T>(LimitedRecipient recipient, IEnumerable<T> rows, Func<T, long> key, IReadOnlyDictionary<long, IReadOnlySet<int>> applications) =>
        rows.Where(r => applications.TryGetValue(key(r), out var apps) && recipient.Covers(apps)).ToList();

    private static string Csv(IEnumerable<long> keys) => string.Join(',', keys.Distinct().Select(k => k.ToString(CultureInfo.InvariantCulture)));

    private static IReadOnlyDictionary<long, IReadOnlySet<int>> Group(IEnumerable<(long Key, int ApplicationKey)> rows) =>
        rows.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => (IReadOnlySet<int>)g.Select(r => r.ApplicationKey).ToHashSet());
}
