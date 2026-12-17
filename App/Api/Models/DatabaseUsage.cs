namespace BlueTrack.Api.Models;

/// <summary>D-392: Admin > Database Usage.</summary>
public sealed class DatabaseUsage
{
    public required DatabaseUsageSummary Summary { get; init; }
    /// <summary>Null when msdb's backup history couldn't be read.</summary>
    public DatabaseBackups? Backups { get; init; }
    public IReadOnlyList<DatabaseAreaUsage> Areas { get; init; } = [];
    public IReadOnlyList<DatabaseTableUsage> Tables { get; init; } = [];
    /// <summary>What the numbers suggest, as codes the page words (see <see cref="DatabaseUsageFindings"/>).</summary>
    public IReadOnlyList<string> Findings { get; init; } = [];
    /// <summary>D-393: the retention settings and the last purge.</summary>
    public DataPurgeStatus? Purge { get; set; }
}

/// <summary>D-393: how long old data is kept (days; 0 = for ever) and the newest purge (null when none has run).</summary>
public sealed class DataPurgeStatus
{
    public int DeletedAccountRetentionDays { get; init; }
    public int HistoryRetentionDays { get; init; }
    public int RunLogRetentionDays { get; init; }
    public Data.DataPurgeRepository.PurgeRun? LastRun { get; init; }
}

public sealed class DatabaseUsageSummary
{
    public required string DatabaseName { get; init; }
    /// <summary>FULL, BULK_LOGGED or SIMPLE.</summary>
    public string? RecoveryModel { get; init; }
    /// <summary>Why SQL Server can't reuse the log now (sys.databases.log_reuse_wait_desc): NOTHING, LOG_BACKUP, ACTIVE_TRANSACTION, ...</summary>
    public string? LogReuseWait { get; init; }
    public long? DataBytes { get; init; }
    public long? DataUsedBytes { get; init; }
    public long? LogBytes { get; init; }
    public long? LogUsedBytes { get; init; }
}

public sealed class DatabaseBackups
{
    public DateTime? LastFullBackup { get; init; }
    public DateTime? LastDifferentialBackup { get; init; }
    public DateTime? LastLogBackup { get; init; }
}

public sealed class DatabaseAreaUsage
{
    public required string Area { get; init; }
    public int TableCount { get; init; }
    public long RowCount { get; init; }
    public long ReservedBytes { get; init; }
}

public sealed class DatabaseTableUsage
{
    public required string SchemaName { get; init; }
    public required string TableName { get; init; }
    /// <summary>The part of BlueTrack the table belongs to (<see cref="DatabaseUsageAreas"/>).</summary>
    public string Area { get; set; } = DatabaseUsageAreas.Other;
    public long RowCount { get; init; }
    /// <summary>Every page the table holds: data, its other indexes, and free space inside it.</summary>
    public long ReservedBytes { get; init; }
    public long DataBytes { get; init; }
    public long IndexBytes { get; init; }
    public long UnusedBytes { get; init; }
}

/// <summary>D-392: which part of BlueTrack a table belongs to, by its name; the first rule that matches wins. The page translates the keys.</summary>
public static class DatabaseUsageAreas
{
    public const string History = "History";
    public const string Audit = "Audit";
    public const string Staging = "Staging";
    public const string RunLogs = "RunLogs";
    public const string Discovery = "Discovery";
    public const string Targets = "Targets";
    public const string Risk = "Risk";
    public const string Accounts = "Accounts";
    public const string Other = "Other";

    private static readonly (string Area, Func<string, string, bool> Matches)[] Rules =
    [
        (History, (_, t) => t.EndsWith("_history", StringComparison.OrdinalIgnoreCase)),
        (Audit, (s, t) => s == "web" && t.StartsWith("audit_", StringComparison.OrdinalIgnoreCase)),
        (Staging, (s, t) => s == "dbo" && t.StartsWith("stg_", StringComparison.OrdinalIgnoreCase)),
        (RunLogs, (_, t) => t.EndsWith("_run", StringComparison.OrdinalIgnoreCase) || t.EndsWith("_log", StringComparison.OrdinalIgnoreCase)
            || t.Contains("_run_", StringComparison.OrdinalIgnoreCase) || t.StartsWith("cyberark_direct_pull", StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("shd_comparison_", StringComparison.OrdinalIgnoreCase)),
        (Discovery, (_, t) => t.StartsWith("discovered_", StringComparison.OrdinalIgnoreCase) || t.StartsWith("dna_", StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("pending_", StringComparison.OrdinalIgnoreCase) || t.StartsWith("ad_", StringComparison.OrdinalIgnoreCase)),
        (Targets, (_, t) => t.Contains("target", StringComparison.OrdinalIgnoreCase) || t.Contains("access_group", StringComparison.OrdinalIgnoreCase)),
        (Risk, (_, t) => t.Contains("risk", StringComparison.OrdinalIgnoreCase)),
        (Accounts, (s, t) => t.StartsWith("fact_", StringComparison.OrdinalIgnoreCase) || t.StartsWith("bridge_", StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("account_", StringComparison.OrdinalIgnoreCase) || t is "dim_safe" or "dim_user" or "dim_group" or "cyberark_direct_account_detail")
    ];

    public static string Of(string schema, string table) =>
        Rules.FirstOrDefault(r => r.Matches(schema, table)).Area ?? Other;
}

/// <summary>
/// D-392: what the summary suggests. Codes, worded by the page:
/// LogWaitsForLogBackup: the full or bulk-logged model keeps the log until a log backup, and none is reusing it;
/// LogLargerThanData: the log file is bigger than the data file;
/// NoFullBackupSeen: msdb has no full backup of this database.
/// </summary>
public static class DatabaseUsageFindings
{
    public const string LogWaitsForLogBackup = "LogWaitsForLogBackup";
    public const string LogLargerThanData = "LogLargerThanData";
    public const string NoFullBackupSeen = "NoFullBackupSeen";

    public static IReadOnlyList<string> For(DatabaseUsageSummary s, DatabaseBackups? backups)
    {
        var findings = new List<string>();
        if (s.RecoveryModel is "FULL" or "BULK_LOGGED" && string.Equals(s.LogReuseWait, "LOG_BACKUP", StringComparison.OrdinalIgnoreCase))
            findings.Add(LogWaitsForLogBackup);
        if (s.LogBytes is { } log && s.DataBytes is { } data && log > data) findings.Add(LogLargerThanData);
        if (backups is not null && backups.LastFullBackup is null) findings.Add(NoFullBackupSeen);
        return findings;
    }
}
