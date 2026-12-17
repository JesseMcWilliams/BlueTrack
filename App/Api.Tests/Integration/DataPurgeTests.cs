using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BlueTrack.Api.Data;
using BlueTrack.Api.DataPurge;
using BlueTrack.Api.Tests.Contract;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BlueTrack.Api.Tests.Integration;

/// <summary>
/// D-393: old data is removed after its retention period. The purge is database-wide, so these tests date their own
/// rows years back and use cut-offs just after them (or the longest period, 3,650 days), so nothing else in the test
/// database is old enough to be touched.
/// </summary>
public class DataPurgeTests(BlueTrackWebApplicationFactory factory) : IClassFixture<BlueTrackWebApplicationFactory>
{
    private static readonly DateTime LongAgo = new(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly string _tag = $"Purge{Guid.NewGuid():N}"[..16];

    private HttpClient Admin()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, "TestUser.Admin");
        return client;
    }

    private DataPurgeService Service() => factory.Services.GetRequiredService<DataPurgeService>();

    private async Task<long> AccountAsync(SqlConnection connection, string name, bool deletedInSource = false, bool deleted = false, DateTime? deletedInSourceAt = null)
    {
        var key = await connection.QuerySingleAsync<long>("""
            INSERT INTO dbo.fact_account (SourceSystemKey, SourceAccountId, AccountName, UserName, SafeKey, IsDeleted, IsDeletedInSource, DeletedInSourceAt)
            OUTPUT inserted.AccountKey VALUES (1, @id, @name, @name, 1, @deleted, @deletedInSource, @deletedInSourceAt)
            """, new { id = $"{_tag}_{Guid.NewGuid():N}", name = $"{_tag}-{name}", deleted = deleted || deletedInSource, deletedInSource, deletedInSourceAt });
        await connection.ExecuteAsync("""
            INSERT INTO dbo.fact_account_progress (AccountKey, CurrentStageKey, CurrentStatusKey)
            SELECT @key, (SELECT TOP (1) StageKey FROM dbo.dim_blueprint_stage ORDER BY StageOrder),
                   (SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = 'In Progress');
            INSERT INTO dbo.fact_account_progress_history (SnapshotDateKey, AccountKey, StageKey, StatusKey)
            SELECT 20260101, AccountKey, CurrentStageKey, CurrentStatusKey FROM dbo.fact_account_progress WHERE AccountKey = @key;
            """, new { key });
        return key;
    }

    private async Task CleanUpAccountsAsync(SqlConnection connection)
    {
        await connection.ExecuteAsync("""
            DECLARE @mine TABLE (AccountKey BIGINT PRIMARY KEY);
            INSERT INTO @mine SELECT AccountKey FROM dbo.fact_account WHERE AccountName LIKE @prefix;
            UPDATE dbo.fact_account SET LinkedLogonAccountKey = NULL WHERE LinkedLogonAccountKey IN (SELECT AccountKey FROM @mine);
            DELETE FROM dbo.account_reconciliation WHERE LegacyAccountKey IN (SELECT AccountKey FROM @mine) OR CurrentAccountKey IN (SELECT AccountKey FROM @mine);
            DELETE FROM dbo.fact_account_progress_history WHERE AccountKey IN (SELECT AccountKey FROM @mine);
            DELETE FROM dbo.fact_account_progress WHERE AccountKey IN (SELECT AccountKey FROM @mine);
            DELETE FROM dbo.fact_account WHERE AccountKey IN (SELECT AccountKey FROM @mine);
            """, new { prefix = $"{_tag}-%" });
    }

    private static Task<bool> ExistsAsync(SqlConnection connection, long accountKey) =>
        connection.QuerySingleAsync<bool>("SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.fact_account WHERE AccountKey = @accountKey) THEN 1 ELSE 0 END", new { accountKey });

    [Fact]
    public async Task OldAccountsDeletedInTheirSource_GoWithTheirRows_OthersStay()
    {
        var repository = new DataPurgeRepository(new TestDbConnectionFactory());
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        try
        {
            var gone = await AccountAsync(connection, "gone", deletedInSource: true, deletedInSourceAt: LongAgo);
            var user = await AccountAsync(connection, "user");            // logs on with the removed account
            var feed = await AccountAsync(connection, "feed");            // a feed account linked to it
            var migrated = await AccountAsync(connection, "migrated", deletedInSource: true, deletedInSourceAt: LongAgo);
            var current = await AccountAsync(connection, "current");
            var bluetrackOnly = await AccountAsync(connection, "bluetrack-only", deleted: true);
            var recent = await AccountAsync(connection, "recent", deletedInSource: true, deletedInSourceAt: DateTime.UtcNow);
            await connection.ExecuteAsync("""
                UPDATE dbo.fact_account SET LinkedLogonAccountKey = @gone WHERE AccountKey = @user;
                INSERT INTO dbo.account_reconciliation (LegacyAccountKey, CurrentAccountKey, MatchMethod, MatchConfidence, IsConfirmed)
                VALUES (@feed, @gone, N'FeedUserAddress', N'High', 1), (@migrated, @current, N'SafeFileID_ExactMatch', N'High', 1);
                """, new { gone, user, feed, migrated, current });

            int removed;
            do removed = await repository.PurgeDeletedAccountsBatchAsync(LongAgo.AddDays(30));
            while (removed == DataPurgeRepository.AccountBatchSize);

            Assert.False(await ExistsAsync(connection, gone));
            Assert.Equal(0, await connection.QuerySingleAsync<int>("""
                SELECT (SELECT COUNT(*) FROM dbo.fact_account_progress WHERE AccountKey = @gone)
                     + (SELECT COUNT(*) FROM dbo.fact_account_progress_history WHERE AccountKey = @gone)
                     + (SELECT COUNT(*) FROM dbo.account_reconciliation WHERE CurrentAccountKey = @gone)
                """, new { gone }));
            Assert.Null(await connection.QuerySingleAsync<long?>("SELECT LinkedLogonAccountKey FROM dbo.fact_account WHERE AccountKey = @user", new { user }));
            Assert.True(await ExistsAsync(connection, feed));
            Assert.True(await ExistsAsync(connection, migrated));       // in a Self-Hosted to Privilege Cloud match
            Assert.True(await ExistsAsync(connection, bluetrackOnly));  // still in CyberArk: a load would bring it back
            Assert.True(await ExistsAsync(connection, recent));
        }
        finally
        {
            await CleanUpAccountsAsync(connection);
        }
    }

    [Fact]
    public async Task HistorySnapshots_BeforeTheCutOff_AreRemoved()
    {
        var repository = new DataPurgeRepository(new TestDbConnectionFactory());
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        try
        {
            var account = await AccountAsync(connection, "history");   // a snapshot on 2026-01-01
            await connection.ExecuteAsync("""
                INSERT INTO dbo.fact_account_progress_history (SnapshotDateKey, AccountKey, StageKey, StatusKey)
                SELECT d.DateKey, h.AccountKey, h.StageKey, h.StatusKey
                FROM dbo.fact_account_progress_history h CROSS JOIN (VALUES (20260102), (20260110)) d(DateKey)
                WHERE h.AccountKey = @account
                """, new { account });

            await repository.PurgeHistoryBatchAsync(20260105);

            Assert.Equal([20260110], await connection.QueryAsync<int>(
                "SELECT SnapshotDateKey FROM dbo.fact_account_progress_history WHERE AccountKey = @account", new { account }));
        }
        finally
        {
            await CleanUpAccountsAsync(connection);
        }
    }

    [Fact]
    public async Task ThePurge_StampsDeletedAccounts_RemovesOldOnes_AndOldRunLogs_KeepingTheNewest_AndIsAudited()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var file = $"{_tag}.csv";
        var original = await connection.QuerySingleAsync<(int Accounts, int History, int RunLogs)>(
            "SELECT DeletedAccountRetentionDays, HistoryRetentionDays, RunLogRetentionDays FROM web.app_config");
        var etl = new List<long>();
        long oldBackup = 0, newBackup = 0, oldNotice = 0, newNotice = 0;
        try
        {
            // With every setting 0, nothing is removed and no run is recorded, but deletions are stamped.
            await connection.ExecuteAsync("UPDATE web.app_config SET DeletedAccountRetentionDays = 0, HistoryRetentionDays = 0, RunLogRetentionDays = 0");
            var stamped = await AccountAsync(connection, "stamped", deletedInSource: true);
            var cameBack = await AccountAsync(connection, "came-back", deletedInSourceAt: LongAgo);
            Assert.Null(await Service().RunOnceAsync(CancellationToken.None));
            Assert.NotNull(await connection.QuerySingleAsync<DateTime?>("SELECT DeletedInSourceAt FROM dbo.fact_account WHERE AccountKey = @stamped", new { stamped }));
            Assert.Null(await connection.QuerySingleAsync<DateTime?>("SELECT DeletedInSourceAt FROM dbo.fact_account WHERE AccountKey = @cameBack", new { cameBack }));

            var gone = await AccountAsync(connection, "gone", deletedInSource: true, deletedInSourceAt: LongAgo);
            foreach (var at in new[] { LongAgo, LongAgo.AddDays(1) })
            {
                etl.Add(await connection.QuerySingleAsync<long>("""
                    INSERT INTO dbo.etl_run_log (StepName, StartedAt, CompletedAt, Status) OUTPUT inserted.EtlRunKey VALUES ('Load', @at, @at, 'Succeeded')
                    """, new { at }));
                await connection.ExecuteAsync("""
                    INSERT INTO dbo.import_log (SourceSystemKey, SourceFileName, RowsLoaded, StartedAt, CompletedAt, Status) VALUES (1, @file, 1, @at, @at, 'Succeeded')
                    """, new { file, at });
            }
            etl.Add(await connection.QuerySingleAsync<long>("""
                INSERT INTO dbo.etl_run_log (StepName, StartedAt, CompletedAt, Status) OUTPUT inserted.EtlRunKey VALUES ('Load', SYSUTCDATETIME(), SYSUTCDATETIME(), 'Succeeded')
                """));
            oldBackup = await connection.QuerySingleAsync<long>("""
                INSERT INTO web.backup_run (TriggerType, StartedAt, FinishedAt, Outcome) OUTPUT inserted.BackupRunKey VALUES ('Manual', @LongAgo, @LongAgo, 'Succeeded')
                """, new { LongAgo });
            newBackup = await connection.QuerySingleAsync<long>("""
                INSERT INTO web.backup_run (TriggerType, StartedAt, FinishedAt, Outcome) OUTPUT inserted.BackupRunKey VALUES ('Manual', SYSUTCDATETIME(), SYSUTCDATETIME(), 'Succeeded')
                """);
            oldNotice = await connection.QuerySingleAsync<long>("INSERT INTO web.notification_log (NotificationTypeKey, SentDate, Detail) OUTPUT inserted.NotificationLogKey VALUES (1, @LongAgo, @tag)", new { LongAgo, tag = _tag });
            newNotice = await connection.QuerySingleAsync<long>("INSERT INTO web.notification_log (NotificationTypeKey, SentDate, Detail) OUTPUT inserted.NotificationLogKey VALUES (1, SYSUTCDATETIME(), @tag)", new { tag = _tag });

            // The longest periods: only rows from years before this database was made are old enough.
            await connection.ExecuteAsync("UPDATE web.app_config SET DeletedAccountRetentionDays = 3650, HistoryRetentionDays = 3650, RunLogRetentionDays = 3650");
            var result = await Service().RunOnceAsync(CancellationToken.None);

            Assert.NotNull(result);
            Assert.True(result.AccountsRemoved >= 1);
            Assert.True(result.RunLogRowsRemoved >= 4);
            Assert.False(await ExistsAsync(connection, gone));
            Assert.True(await ExistsAsync(connection, stamped));   // stamped today
            Assert.Equal([etl[2]], await connection.QueryAsync<long>("SELECT EtlRunKey FROM dbo.etl_run_log WHERE EtlRunKey IN @etl", new { etl }));
            Assert.Equal([LongAgo.AddDays(1)], await connection.QueryAsync<DateTime>("SELECT StartedAt FROM dbo.import_log WHERE SourceFileName = @file", new { file }));   // the newest import of the file
            Assert.Equal([newBackup], await connection.QueryAsync<long>("SELECT BackupRunKey FROM web.backup_run WHERE BackupRunKey IN (@oldBackup, @newBackup)", new { oldBackup, newBackup }));
            Assert.Equal([newNotice], await connection.QueryAsync<long>("SELECT NotificationLogKey FROM web.notification_log WHERE NotificationLogKey IN (@oldNotice, @newNotice)", new { oldNotice, newNotice }));

            var run = await connection.QuerySingleAsync<(string Status, int Accounts, int RunLogs)>(
                "SELECT TOP (1) Status, AccountsRemoved, RunLogRowsRemoved FROM web.data_purge_run ORDER BY PurgeRunKey DESC");
            Assert.Equal(("Succeeded", result.AccountsRemoved, result.RunLogRowsRemoved), run);
            var audited = await connection.QuerySingleAsync<string>("""
                SELECT TOP (1) e.Detail FROM web.audit_event e
                JOIN web.dim_audit_event_type t ON t.AuditEventTypeKey = e.AuditEventTypeKey
                WHERE t.EventTypeName = 'DataPurged' ORDER BY e.AuditEventKey DESC
                """);
            Assert.Contains("accounts deleted in their source more than 3650 days ago", audited);

            // Admin > Database Usage shows the settings and this purge.
            var purge = (await Admin().GetFromJsonAsync<JsonObject>("/api/admin/database-usage"))!["purge"]!.AsObject();
            Assert.Equal(3650, purge["historyRetentionDays"]!.GetValue<int>());
            Assert.Equal("Succeeded", purge["lastRun"]!["status"]!.GetValue<string>());

            // A purge started in the last 23 hours means the hourly check doesn't run another.
            Assert.Null(await Service().RunIfDueAsync(CancellationToken.None));
        }
        finally
        {
            await connection.ExecuteAsync("""
                UPDATE web.app_config SET DeletedAccountRetentionDays = @Accounts, HistoryRetentionDays = @History, RunLogRetentionDays = @RunLogs;
                DELETE FROM dbo.etl_run_log WHERE EtlRunKey IN @etl;
                DELETE FROM dbo.import_log WHERE SourceFileName = @file;
                DELETE FROM web.backup_run WHERE BackupRunKey IN (@oldBackup, @newBackup);
                DELETE FROM web.notification_log WHERE NotificationLogKey IN (@oldNotice, @newNotice);
                """, new { original.Accounts, original.History, original.RunLogs, etl, file, oldBackup, newBackup, oldNotice, newNotice });
            await CleanUpAccountsAsync(connection);
        }
    }

    [Fact]
    public async Task TheSettings_Are0_OrFrom30To3650_AndAudited()
    {
        var admin = Admin();
        var original = (await admin.GetFromJsonAsync<JsonObject>("/api/admin/configuration"))!;
        Assert.Equal(0, original["historyRetentionDays"]!.GetValue<int>());
        JsonObject With(string field, int days)
        {
            var body = JsonNode.Parse(original.ToJsonString())!.AsObject();
            body[field] = days;
            return body;
        }
        try
        {
            foreach (var field in new[] { "deletedAccountRetentionDays", "historyRetentionDays", "runLogRetentionDays" })
            {
                Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/admin/configuration", With(field, 29))).StatusCode);
                Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/admin/configuration", With(field, -1))).StatusCode);
                Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/admin/configuration", With(field, 3651))).StatusCode);
            }
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/api/admin/configuration", With("historyRetentionDays", 365))).StatusCode);
            Assert.Equal(365, (await admin.GetFromJsonAsync<JsonObject>("/api/admin/configuration"))!["historyRetentionDays"]!.GetValue<int>());

            await using var connection = new SqlConnection(TestDatabase.ConnectionString);
            Assert.True(await connection.QuerySingleAsync<bool>("""
                SELECT CASE WHEN EXISTS (SELECT 1 FROM web.audit_field_change WHERE FieldName = 'HistoryRetentionDays' AND NewValue = '365') THEN 1 ELSE 0 END
                """));
        }
        finally
        {
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/api/admin/configuration", original)).StatusCode);
        }
    }
}
