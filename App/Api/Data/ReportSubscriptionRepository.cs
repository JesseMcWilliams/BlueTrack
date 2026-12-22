using BlueTrack.Api.Models;
using Dapper;

namespace BlueTrack.Api.Data;

/// <summary>
/// D-444: scheduled reports (web.report_subscription) and the rights a scheduled
/// run uses (web.user_rights_snapshot). Every write is one row.
/// </summary>
public sealed class ReportSubscriptionRepository(IDbConnectionFactory connectionFactory)
{
    public const int MaxNameLength = 200;
    public const int MaxTitleLength = 200;
    public const int MaxExportPathLength = 300;
    public const int MaxQueryLength = 4000;
    public const int MaxPagePathLength = 2000;
    public const int MaxRecipientsLength = 2000;
    public const int MaxDetailLength = 1000;

    private const string SelectSql = """
        SELECT s.SubscriptionKey, s.OwnerUserKey, COALESCE(u.DisplayName, u.ExternalIdentifier) AS OwnerName,
               s.SubscriptionName, s.ReportTitle, s.ExportPath, s.Query, s.PagePath, s.Format, s.Frequency,
               CONVERT(varchar(5), s.RunTime, 108) AS RunTime,
               CAST(s.RunDayOfWeek AS int) AS RunDayOfWeek, CAST(s.RunDayOfMonth AS int) AS RunDayOfMonth,
               s.Recipients, s.IsPaused, s.NextRunAt, s.RetryOf, CAST(s.RetryCount AS int) AS RetryCount, s.LastRunAt, s.LastResult, s.LastDetail,
               s.LastNotifiedResult, s.CreatedDate
        FROM web.report_subscription s
        JOIN web.app_user u ON u.UserKey = s.OwnerUserKey
        """;

    /// <summary>One user's subscriptions, or everyone's when <paramref name="ownerUserKey"/> is null.</summary>
    public async Task<IReadOnlyList<ReportSubscription>> GetAllAsync(int? ownerUserKey)
    {
        using var connection = connectionFactory.Create();
        return (await connection.QueryAsync<ReportSubscription>(
            SelectSql + " WHERE @ownerUserKey IS NULL OR s.OwnerUserKey = @ownerUserKey ORDER BY s.SubscriptionName, s.SubscriptionKey",
            new { ownerUserKey })).ToList();
    }

    public async Task<ReportSubscription?> GetAsync(int subscriptionKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<ReportSubscription>(
            SelectSql + " WHERE s.SubscriptionKey = @subscriptionKey", new { subscriptionKey });
    }

    public async Task<int> InsertAsync(SaveReportSubscriptionRequest s, int ownerUserKey, DateTime nextRunAt)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<int>("""
            INSERT INTO web.report_subscription
                (OwnerUserKey, SubscriptionName, ReportTitle, ExportPath, Query, PagePath, Format, Frequency,
                 RunTime, RunDayOfWeek, RunDayOfMonth, Recipients, NextRunAt)
            OUTPUT inserted.SubscriptionKey
            VALUES (@ownerUserKey, @SubscriptionName, @ReportTitle, @ExportPath, @Query, @PagePath, @Format, @Frequency,
                    CAST(@RunTime AS time(0)), @RunDayOfWeek, @RunDayOfMonth, @Recipients, @nextRunAt)
            """, new
        {
            ownerUserKey, s.SubscriptionName, s.ReportTitle, s.ExportPath, s.Query, s.PagePath, s.Format, s.Frequency,
            s.RunTime, s.RunDayOfWeek, s.RunDayOfMonth, s.Recipients, nextRunAt
        });
    }

    /// <summary>Saves the name, format, schedule and recipients; the report itself doesn't change.</summary>
    public async Task UpdateAsync(int subscriptionKey, SaveReportSubscriptionRequest s, DateTime nextRunAt)
    {
        using var connection = connectionFactory.Create();
        await connection.ExecuteAsync("""
            UPDATE web.report_subscription
            SET SubscriptionName = @SubscriptionName, Format = @Format, Frequency = @Frequency,
                RunTime = CAST(@RunTime AS time(0)), RunDayOfWeek = @RunDayOfWeek, RunDayOfMonth = @RunDayOfMonth,
                Recipients = @Recipients, NextRunAt = @nextRunAt, RetryOf = NULL, RetryCount = 0, ModifiedDate = SYSUTCDATETIME()
            WHERE SubscriptionKey = @subscriptionKey
            """, new { subscriptionKey, s.SubscriptionName, s.Format, s.Frequency, s.RunTime, s.RunDayOfWeek, s.RunDayOfMonth, s.Recipients, nextRunAt });
    }

    /// <summary>Pauses, or resumes from <paramref name="nextRunAt"/>.</summary>
    public async Task SetPausedAsync(int subscriptionKey, bool paused, DateTime nextRunAt)
    {
        using var connection = connectionFactory.Create();
        await connection.ExecuteAsync("""
            UPDATE web.report_subscription
            SET IsPaused = @paused, NextRunAt = @nextRunAt, RetryOf = NULL, RetryCount = 0, ModifiedDate = SYSUTCDATETIME()
            WHERE SubscriptionKey = @subscriptionKey
            """, new { subscriptionKey, paused, nextRunAt });
    }

    /// <summary>Makes it due now; the next check (within a minute) sends it.</summary>
    public async Task SendNowAsync(int subscriptionKey, DateTime now)
    {
        using var connection = connectionFactory.Create();
        await connection.ExecuteAsync(
            "UPDATE web.report_subscription SET NextRunAt = @now, RetryOf = NULL, RetryCount = 0 WHERE SubscriptionKey = @subscriptionKey AND IsPaused = 0",
            new { subscriptionKey, now });
    }

    public async Task<bool> DeleteAsync(int subscriptionKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.ExecuteAsync("DELETE FROM web.report_subscription WHERE SubscriptionKey = @subscriptionKey", new { subscriptionKey }) > 0;
    }

    /// <summary>The subscriptions due by <paramref name="now"/>, earliest first (IX_report_subscription_Due).</summary>
    public async Task<IReadOnlyList<ReportSubscription>> GetDueAsync(DateTime now, int top)
    {
        using var connection = connectionFactory.Create();
        return (await connection.QueryAsync<ReportSubscription>(
            SelectSql.Replace("SELECT s.", $"SELECT TOP ({top}) s.", StringComparison.Ordinal)
            + " WHERE s.IsPaused = 0 AND s.NextRunAt <= @now ORDER BY s.NextRunAt", new { now })).ToList();
    }

    /// <summary>
    /// Takes a due subscription for one run: moves NextRunAt on, only if nobody
    /// changed or ran it since it was read. False = leave it alone.
    /// </summary>
    public async Task<bool> ClaimAsync(int subscriptionKey, DateTime dueAt, DateTime nextRunAt)
    {
        using var connection = connectionFactory.Create();
        return await connection.ExecuteAsync("""
            UPDATE web.report_subscription SET NextRunAt = @nextRunAt
            WHERE SubscriptionKey = @subscriptionKey AND NextRunAt = @dueAt AND IsPaused = 0
            """, new { subscriptionKey, dueAt, nextRunAt }) > 0;
    }

    /// <summary>
    /// A run's result. <paramref name="retryAt"/> set: a mail-server failure, tried
    /// again then (NextRunAt), with <paramref name="retryOf"/> kept as when it first fell due
    /// and <paramref name="retryCount"/> the retries it has had so far (D-445; 0 when none is pending).
    /// </summary>
    public async Task RecordResultAsync(
        int subscriptionKey, DateTime ranAt, string result, string? detail, string? notifiedResult, DateTime? retryAt, DateTime? retryOf, int retryCount)
    {
        using var connection = connectionFactory.Create();
        await connection.ExecuteAsync("""
            UPDATE web.report_subscription
            SET LastRunAt = @ranAt, LastResult = @result, LastDetail = @detail, LastNotifiedResult = @notifiedResult,
                RetryOf = @retryOf, RetryCount = @retryCount, NextRunAt = COALESCE(@retryAt, NextRunAt)
            WHERE SubscriptionKey = @subscriptionKey
            """, new
        {
            subscriptionKey, ranAt, result, notifiedResult, retryAt, retryOf, retryCount,
            detail = detail is { Length: > MaxDetailLength } ? detail[..(MaxDetailLength - 3)] + "..." : detail
        });
    }

    public async Task<UserRightsSnapshot?> GetRightsAsync(int userKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<UserRightsSnapshot>("""
            SELECT u.UserKey, u.ExternalIdentifier, u.DisplayName, u.Email,
                   r.RoleNames, r.PermissionNames, r.SeesAllData, r.CapturedAt
            FROM web.user_rights_snapshot r
            JOIN web.app_user u ON u.UserKey = r.UserKey
            WHERE r.UserKey = @userKey
            """, new { userKey });
    }

    public async Task SaveRightsAsync(int userKey, IEnumerable<string> roleNames, IEnumerable<string> permissionNames, bool seesAllData)
    {
        using var connection = connectionFactory.Create();
        await connection.ExecuteAsync("""
            UPDATE web.user_rights_snapshot
            SET RoleNames = @roles, PermissionNames = @permissions, SeesAllData = @seesAllData, CapturedAt = SYSUTCDATETIME()
            WHERE UserKey = @userKey;
            IF @@ROWCOUNT = 0
                INSERT INTO web.user_rights_snapshot (UserKey, RoleNames, PermissionNames, SeesAllData)
                VALUES (@userKey, @roles, @permissions, @seesAllData);
            """, new
        {
            userKey, seesAllData,
            roles = Clip(string.Join('|', roleNames.Order(StringComparer.Ordinal)), 2000),
            permissions = Clip(string.Join('|', permissionNames.Order(StringComparer.Ordinal)), 4000)
        });
    }

    // A list longer than the column loses its tail whole names only: never half a name.
    private static string Clip(string value, int max) =>
        value.Length <= max ? value : value[..value.LastIndexOf('|', max - 1)];
}
