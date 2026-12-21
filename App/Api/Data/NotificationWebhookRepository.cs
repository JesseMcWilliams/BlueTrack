using BlueTrack.Api.Models;
using Dapper;

namespace BlueTrack.Api.Data;

/// <summary>D-432: web.notification_webhook and the notification types each one posts (web.notification_webhook_type).</summary>
public sealed class NotificationWebhookRepository(IDbConnectionFactory connectionFactory)
{
    /// <summary>What NotificationWebhookDispatcher needs to post: never the URL itself, which stays in the credential.</summary>
    public sealed record Target(int WebhookKey, string DisplayName, string Format, int CredentialKey);

    public async Task<IReadOnlyList<NotificationWebhook>> GetAllAsync()
    {
        using var connection = connectionFactory.Create();
        var rows = await connection.QueryAsync<NotificationWebhook>("""
            SELECT w.WebhookKey, w.DisplayName, w.Format, w.CredentialKey, c.CredentialName, w.IsActive, w.LastPostedAt, w.LastOutcome
            FROM web.notification_webhook w
            LEFT JOIN web.credential c ON c.CredentialKey = w.CredentialKey
            ORDER BY w.DisplayName
            """);
        var types = (await connection.QueryAsync<(int WebhookKey, string NotificationTypeName)>("""
            SELECT wt.WebhookKey, nt.NotificationTypeName
            FROM web.notification_webhook_type wt
            JOIN web.dim_notification_type nt ON nt.NotificationTypeKey = wt.NotificationTypeKey
            ORDER BY nt.NotificationTypeName
            """)).ToLookup(t => t.WebhookKey, t => t.NotificationTypeName);
        return rows.Select(r => r with { NotificationTypeNames = types[r.WebhookKey].ToList() }).ToList();
    }

    public async Task<NotificationWebhook?> GetAsync(int webhookKey) =>
        (await GetAllAsync()).SingleOrDefault(w => w.WebhookKey == webhookKey);

    /// <summary>The active webhooks that post this type.</summary>
    public async Task<IReadOnlyList<Target>> GetTargetsAsync(string notificationTypeName)
    {
        using var connection = connectionFactory.Create();
        return (await connection.QueryAsync<Target>("""
            SELECT w.WebhookKey, w.DisplayName, w.Format, w.CredentialKey
            FROM web.notification_webhook w
            JOIN web.notification_webhook_type wt ON wt.WebhookKey = w.WebhookKey
            JOIN web.dim_notification_type nt ON nt.NotificationTypeKey = wt.NotificationTypeKey
            WHERE w.IsActive = 1 AND nt.NotificationTypeName = @notificationTypeName
            ORDER BY w.WebhookKey
            """, new { notificationTypeName })).AsList();
    }

    public async Task<Target?> GetTargetAsync(int webhookKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<Target>(
            "SELECT WebhookKey, DisplayName, Format, CredentialKey FROM web.notification_webhook WHERE WebhookKey = @webhookKey", new { webhookKey });
    }

    /// <summary>The type names that exist, so a save can refuse an unknown one.</summary>
    public async Task<IReadOnlySet<string>> GetTypeNamesAsync()
    {
        using var connection = connectionFactory.Create();
        return (await connection.QueryAsync<string>("SELECT NotificationTypeName FROM web.dim_notification_type"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public async Task<int> CreateAsync(SaveNotificationWebhookRequest request, int? modifiedBy)
    {
        using var connection = connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();
        var key = await connection.QuerySingleAsync<int>("""
            INSERT INTO web.notification_webhook (DisplayName, Format, CredentialKey, IsActive, ModifiedBy)
            OUTPUT inserted.WebhookKey VALUES (@DisplayName, @Format, @CredentialKey, @IsActive, @modifiedBy)
            """, new { request.DisplayName, request.Format, request.CredentialKey, request.IsActive, modifiedBy }, transaction);
        await SetTypesAsync(connection, transaction, key, request.NotificationTypeNames);
        transaction.Commit();
        return key;
    }

    public async Task UpdateAsync(int webhookKey, SaveNotificationWebhookRequest request, int? modifiedBy)
    {
        using var connection = connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();
        await connection.ExecuteAsync("""
            UPDATE web.notification_webhook
            SET DisplayName = @DisplayName, Format = @Format, CredentialKey = @CredentialKey, IsActive = @IsActive,
                ModifiedBy = @modifiedBy, ModifiedDate = SYSUTCDATETIME()
            WHERE WebhookKey = @webhookKey
            """, new { webhookKey, request.DisplayName, request.Format, request.CredentialKey, request.IsActive, modifiedBy }, transaction);
        await SetTypesAsync(connection, transaction, webhookKey, request.NotificationTypeNames);
        transaction.Commit();
    }

    private static async Task SetTypesAsync(System.Data.IDbConnection connection, System.Data.IDbTransaction transaction, int webhookKey, IReadOnlyList<string> typeNames)
    {
        await connection.ExecuteAsync("DELETE FROM web.notification_webhook_type WHERE WebhookKey = @webhookKey", new { webhookKey }, transaction);
        await connection.ExecuteAsync("""
            INSERT INTO web.notification_webhook_type (WebhookKey, NotificationTypeKey)
            SELECT @webhookKey, NotificationTypeKey FROM web.dim_notification_type WHERE NotificationTypeName = @typeName
            """, typeNames.Distinct(StringComparer.OrdinalIgnoreCase).Select(typeName => new { webhookKey, typeName }), transaction);
    }

    public async Task DeleteAsync(int webhookKey)
    {
        using var connection = connectionFactory.Create();
        await connection.ExecuteAsync("DELETE FROM web.notification_webhook WHERE WebhookKey = @webhookKey", new { webhookKey });
    }

    /// <summary>The last post's outcome, for the list: "OK", or what went wrong (never the URL).</summary>
    public async Task RecordOutcomeAsync(int webhookKey, string outcome)
    {
        using var connection = connectionFactory.Create();
        await connection.ExecuteAsync("""
            UPDATE web.notification_webhook SET LastPostedAt = SYSUTCDATETIME(), LastOutcome = LEFT(@outcome, 500) WHERE WebhookKey = @webhookKey
            """, new { webhookKey, outcome });
    }
}
