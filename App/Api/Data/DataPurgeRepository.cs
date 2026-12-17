using Dapper;

namespace BlueTrack.Api.Data;

/// <summary>
/// D-393: removes data older than its retention setting (web.app_config: DeletedAccountRetentionDays,
/// HistoryRetentionDays, RunLogRetentionDays; 0 keeps it for ever) and records each purge in web.data_purge_run.
/// Deletes go in small batches, each its own transaction, so one purge never holds a huge transaction in the log.
/// </summary>
public sealed class DataPurgeRepository(IDbConnectionFactory connectionFactory)
{
    /// <summary>Accounts removed per transaction: each takes its history, progress and other rows with it.</summary>
    public const int AccountBatchSize = 200;
    /// <summary>History snapshot rows removed per statement.</summary>
    public const int HistoryBatchSize = 20000;

    public sealed class Settings
    {
        public int DeletedAccountRetentionDays { get; init; }
        public int HistoryRetentionDays { get; init; }
        public int RunLogRetentionDays { get; init; }
        public bool AnyOn => DeletedAccountRetentionDays > 0 || HistoryRetentionDays > 0 || RunLogRetentionDays > 0;
    }

    public sealed class PurgeRun
    {
        public long PurgeRunKey { get; init; }
        public DateTime StartedAt { get; init; }
        public DateTime? FinishedAt { get; init; }
        public string Status { get; init; } = "";
        public int AccountsRemoved { get; init; }
        public long HistoryRowsRemoved { get; init; }
        public int RunLogRowsRemoved { get; init; }
        public string? ErrorMessage { get; init; }
    }

    public async Task<Settings> GetSettingsAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<Settings>(
            "SELECT DeletedAccountRetentionDays, HistoryRetentionDays, RunLogRetentionDays FROM web.app_config");
    }

    /// <summary>The newest purge, or null when none has run.</summary>
    public async Task<PurgeRun?> GetLastRunAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<PurgeRun>(
            "SELECT TOP (1) * FROM web.data_purge_run ORDER BY PurgeRunKey DESC");
    }

    /// <summary>True while an Import and Load run or a Self-Hosted pull has started in the last day and not finished.</summary>
    public async Task<bool> IsLoadRunningAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<bool>("""
            SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.etl_run_log WHERE CompletedAt IS NULL AND StartedAt > DATEADD(DAY, -1, SYSUTCDATETIME()))
                          OR EXISTS (SELECT 1 FROM dbo.cyberark_direct_pull WHERE CompletedAt IS NULL AND StartedAt > DATEADD(DAY, -1, SYSUTCDATETIME()))
                        THEN 1 ELSE 0 END
            """);
    }

    /// <summary>
    /// Stamps DeletedInSourceAt on accounts newly deleted in their source and clears it on any that came back.
    /// Runs whatever the settings, so the date is there when someone turns the purge on.
    /// </summary>
    public async Task StampDeletedInSourceAsync()
    {
        using var connection = connectionFactory.Create();
        await connection.ExecuteAsync("""
            UPDATE dbo.fact_account SET DeletedInSourceAt = SYSUTCDATETIME() WHERE IsDeletedInSource = 1 AND DeletedInSourceAt IS NULL;
            UPDATE dbo.fact_account SET DeletedInSourceAt = NULL WHERE IsDeletedInSource = 0 AND DeletedInSourceAt IS NOT NULL;
            """);
    }

    public async Task<long> StartRunAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.ExecuteScalarAsync<long>("""
            INSERT INTO web.data_purge_run DEFAULT VALUES;
            SELECT CAST(SCOPE_IDENTITY() AS BIGINT);
            """);
    }

    public async Task FinishRunAsync(long purgeRunKey, bool succeeded, int accounts, long historyRows, int runLogRows, string? error)
    {
        using var connection = connectionFactory.Create();
        await connection.ExecuteAsync("""
            UPDATE web.data_purge_run
            SET FinishedAt = SYSUTCDATETIME(), Status = @status, AccountsRemoved = @accounts, HistoryRowsRemoved = @historyRows,
                RunLogRowsRemoved = @runLogRows, ErrorMessage = LEFT(@error, 2000)
            WHERE PurgeRunKey = @purgeRunKey
            """, new { purgeRunKey, status = succeeded ? "Succeeded" : "Failed", accounts, historyRows, runLogRows, error });
    }

    /// <summary>
    /// Removes up to <see cref="AccountBatchSize"/> accounts deleted in their source before <paramref name="cutoffUtc"/>,
    /// with every row that refers to them, in one transaction; returns how many. An account deleted only in BlueTrack
    /// isn't deleted in its source, so it stays (the next load would bring it back undeleted). So does an account in a
    /// Self-Hosted to Privilege Cloud match: only feed links (MatchMethod Feed...) go with the account.
    /// </summary>
    public async Task<int> PurgeDeletedAccountsBatchAsync(DateTime cutoffUtc)
    {
        using var connection = connectionFactory.Create();
        return await connection.ExecuteScalarAsync<int>("""
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            DECLARE @ids TABLE (AccountKey BIGINT PRIMARY KEY);
            INSERT INTO @ids (AccountKey)
            SELECT TOP (@batch) fa.AccountKey
            FROM dbo.fact_account fa
            WHERE fa.IsDeletedInSource = 1 AND fa.DeletedInSourceAt < @cutoffUtc
              AND NOT EXISTS (SELECT 1 FROM dbo.account_reconciliation r
                              WHERE (r.LegacyAccountKey = fa.AccountKey OR r.CurrentAccountKey = fa.AccountKey)
                                AND r.MatchMethod NOT LIKE N'Feed%')
            ORDER BY fa.AccountKey;

            -- References that stay, now pointing at nothing.
            UPDATE fa SET LinkedLogonAccountKey = NULL FROM dbo.fact_account fa JOIN @ids i ON i.AccountKey = fa.LinkedLogonAccountKey;
            UPDATE fa SET LinkedReconcileAccountKey = NULL FROM dbo.fact_account fa JOIN @ids i ON i.AccountKey = fa.LinkedReconcileAccountKey;
            UPDATE d SET PossibleExistingAccountKey = NULL FROM web.discovered_account d JOIN @ids i ON i.AccountKey = d.PossibleExistingAccountKey;
            UPDATE d SET ResolvedAccountKey = NULL FROM web.discovered_account d JOIN @ids i ON i.AccountKey = d.ResolvedAccountKey;
            UPDATE d SET TrackedAccountKey = NULL FROM web.dna_account d JOIN @ids i ON i.AccountKey = d.TrackedAccountKey;
            UPDATE p SET TrackedAccountKey = NULL FROM web.pending_account p JOIN @ids i ON i.AccountKey = p.TrackedAccountKey;
            UPDATE p SET ExceptionKey = NULL
            FROM dbo.fact_account_progress p
            JOIN web.risk_exception e ON e.ExceptionKey = p.ExceptionKey
            JOIN @ids i ON i.AccountKey = e.AccountKey;

            -- Rows that belong to the accounts.
            DELETE x FROM dbo.fact_account_progress_history x JOIN @ids i ON i.AccountKey = x.AccountKey;
            DELETE x FROM dbo.fact_account_progress x JOIN @ids i ON i.AccountKey = x.AccountKey;
            DELETE x FROM dbo.account_reconciliation x JOIN @ids i ON i.AccountKey IN (x.LegacyAccountKey, x.CurrentAccountKey);
            DELETE x FROM web.account_access_group_map x JOIN @ids i ON i.AccountKey = x.AccountKey;
            DELETE x FROM web.account_compliance_review x JOIN @ids i ON i.AccountKey = x.AccountKey;
            DELETE x FROM web.account_deletion x JOIN @ids i ON i.AccountKey = x.AccountKey;
            DELETE x FROM web.account_deletion_history x JOIN @ids i ON i.AccountKey = x.AccountKey;
            DELETE x FROM web.account_progress_lock x JOIN @ids i ON i.AccountKey = x.AccountKey;
            DELETE x FROM web.account_risk_score x JOIN @ids i ON i.AccountKey = x.AccountKey;
            DELETE x FROM web.account_target_map x JOIN @ids i ON i.AccountKey = x.AccountKey;
            DELETE x FROM web.risk_finding x JOIN @ids i ON i.AccountKey = x.AccountKey;
            DELETE x FROM web.risk_exception x JOIN @ids i ON i.AccountKey = x.AccountKey;
            DELETE fa FROM dbo.fact_account fa JOIN @ids i ON i.AccountKey = fa.AccountKey;

            SELECT COUNT(*) FROM @ids;
            COMMIT TRANSACTION;
            """, new { batch = AccountBatchSize, cutoffUtc }, commandTimeout: 600);
    }

    /// <summary>Removes up to <see cref="HistoryBatchSize"/> history snapshot rows taken before <paramref name="cutoffDateKey"/> (yyyyMMdd); returns how many.</summary>
    public async Task<int> PurgeHistoryBatchAsync(int cutoffDateKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.ExecuteAsync(
            "DELETE TOP (@batch) FROM dbo.fact_account_progress_history WHERE SnapshotDateKey < @cutoffDateKey",
            new { batch = HistoryBatchSize, cutoffDateKey }, commandTimeout: 600);
    }

    /// <summary>
    /// Removes Import and Load runs (with their steps), import log entries, backup runs, sent notifications and earlier
    /// purges from before <paramref name="cutoffUtc"/>; returns how many rows. The newest of each is kept: the newest run,
    /// backup and purge, the newest import of each file, and the newest notification of each type (which its cooldown reads).
    /// </summary>
    public async Task<int> PurgeRunLogsAsync(DateTime cutoffUtc)
    {
        using var connection = connectionFactory.Create();
        return await connection.ExecuteScalarAsync<int>("""
            DECLARE @n INT = 0;
            DELETE FROM dbo.etl_run_log
            WHERE StartedAt < @cutoffUtc AND CompletedAt IS NOT NULL AND EtlRunKey < (SELECT MAX(EtlRunKey) FROM dbo.etl_run_log);
            SET @n += @@ROWCOUNT;
            DELETE il FROM dbo.import_log il
            WHERE il.StartedAt < @cutoffUtc
              AND il.StartedAt < (SELECT MAX(x.StartedAt) FROM dbo.import_log x
                                  WHERE x.SourceSystemKey = il.SourceSystemKey AND x.SourceFileName = il.SourceFileName);
            SET @n += @@ROWCOUNT;
            DELETE FROM web.backup_run
            WHERE StartedAt < @cutoffUtc AND BackupRunKey < (SELECT MAX(BackupRunKey) FROM web.backup_run);
            SET @n += @@ROWCOUNT;
            DELETE nl FROM web.notification_log nl
            WHERE nl.SentDate < @cutoffUtc
              AND nl.NotificationLogKey < (SELECT MAX(x.NotificationLogKey) FROM web.notification_log x WHERE x.NotificationTypeKey = nl.NotificationTypeKey);
            SET @n += @@ROWCOUNT;
            DELETE FROM web.data_purge_run
            WHERE StartedAt < @cutoffUtc AND Status <> N'Running' AND PurgeRunKey < (SELECT MAX(PurgeRunKey) FROM web.data_purge_run);
            SET @n += @@ROWCOUNT;
            SELECT @n;
            """, new { cutoffUtc }, commandTimeout: 600);
    }
}
