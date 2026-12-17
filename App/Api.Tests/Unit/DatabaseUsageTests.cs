using BlueTrack.Api.Models;
using Xunit;

namespace BlueTrack.Api.Tests.Unit;

/// <summary>D-392: which part of BlueTrack a table belongs to, and what the summary suggests.</summary>
public class DatabaseUsageAreaAndFindingTests
{
    [Theory]
    [InlineData("dbo", "fact_account_progress_history", DatabaseUsageAreas.History)]
    [InlineData("web", "account_deletion_history", DatabaseUsageAreas.History)]
    [InlineData("web", "audit_event", DatabaseUsageAreas.Audit)]
    [InlineData("web", "audit_field_change", DatabaseUsageAreas.Audit)]
    [InlineData("dbo", "stg_shd_accounts", DatabaseUsageAreas.Staging)]
    [InlineData("dbo", "etl_run_log", DatabaseUsageAreas.RunLogs)]
    [InlineData("dbo", "etl_run_step", DatabaseUsageAreas.RunLogs)]
    [InlineData("dbo", "cyberark_direct_pull_step", DatabaseUsageAreas.RunLogs)]
    [InlineData("web", "notification_log", DatabaseUsageAreas.RunLogs)]
    [InlineData("web", "data_feed_run", DatabaseUsageAreas.RunLogs)]
    [InlineData("web", "dna_account", DatabaseUsageAreas.Discovery)]
    [InlineData("web", "discovered_account", DatabaseUsageAreas.Discovery)]
    [InlineData("web", "pending_account", DatabaseUsageAreas.Discovery)]
    [InlineData("web", "dim_target", DatabaseUsageAreas.Targets)]
    [InlineData("web", "account_target_map", DatabaseUsageAreas.Targets)]
    [InlineData("web", "account_risk_score", DatabaseUsageAreas.Risk)]
    [InlineData("dbo", "fact_account", DatabaseUsageAreas.Accounts)]
    [InlineData("dbo", "bridge_entitlement_permission", DatabaseUsageAreas.Accounts)]
    [InlineData("dbo", "dim_safe", DatabaseUsageAreas.Accounts)]
    [InlineData("web", "app_config", DatabaseUsageAreas.Other)]
    public void ATable_BelongsToItsArea(string schema, string table, string area) =>
        Assert.Equal(area, DatabaseUsageAreas.Of(schema, table));

    private static DatabaseUsageSummary Summary(string model, string wait, long data, long log) =>
        new() { DatabaseName = "BlueTrack", RecoveryModel = model, LogReuseWait = wait, DataBytes = data, LogBytes = log };

    [Fact]
    public void AFullModelLogWaitingForALogBackup_AndALogBiggerThanTheData_AreFindings()
    {
        Assert.Equal([DatabaseUsageFindings.LogWaitsForLogBackup, DatabaseUsageFindings.LogLargerThanData],
            DatabaseUsageFindings.For(Summary("FULL", "LOG_BACKUP", 100, 3000), new DatabaseBackups { LastFullBackup = DateTime.UtcNow }));
    }

    [Fact]
    public void ASimpleModel_WithASmallLog_AndAFullBackup_HasNoFinding()
    {
        Assert.Empty(DatabaseUsageFindings.For(Summary("SIMPLE", "NOTHING", 3000, 100), new DatabaseBackups { LastFullBackup = DateTime.UtcNow }));
    }

    [Fact]
    public void NoFullBackupInTheHistory_IsAFinding_ButAnUnreadableHistoryIsNot()
    {
        Assert.Equal([DatabaseUsageFindings.NoFullBackupSeen], DatabaseUsageFindings.For(Summary("SIMPLE", "NOTHING", 3000, 100), new DatabaseBackups()));
        Assert.Empty(DatabaseUsageFindings.For(Summary("SIMPLE", "NOTHING", 3000, 100), null));
    }
}
