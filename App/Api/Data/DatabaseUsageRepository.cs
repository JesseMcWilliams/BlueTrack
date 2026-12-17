using Dapper;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Data;

/// <summary>
/// D-392: Admin > Database Usage: where BlueTrack's database space goes. Everything here is read from catalog views
/// the app's own login can read without VIEW DATABASE STATE (checked on the dev site, 2026-12-17): the files
/// (sys.database_files and FILEPROPERTY, as the SQL Server health check reads them, D-389), the recovery model and
/// why the log can't be reused (sys.databases), each table's rows and pages (sys.partitions and sys.allocation_units),
/// and the last backups (msdb.dbo.backupset, which a login may not be able to read: then they are left out).
/// </summary>
public sealed class DatabaseUsageRepository(IDbConnectionFactory connectionFactory, ILogger<DatabaseUsageRepository> logger)
{
    private const string SummarySql = """
        SELECT DB_NAME() AS DatabaseName, d.recovery_model_desc AS RecoveryModel, d.log_reuse_wait_desc AS LogReuseWait,
               f.DataBytes, f.DataUsedBytes, f.LogBytes, f.LogUsedBytes
        FROM sys.databases d
        CROSS JOIN (
            SELECT SUM(CASE WHEN type = 0 THEN CAST(size AS bigint) END) * 8192 AS DataBytes,
                   SUM(CASE WHEN type = 0 THEN CAST(FILEPROPERTY(name, 'SpaceUsed') AS bigint) END) * 8192 AS DataUsedBytes,
                   SUM(CASE WHEN type = 1 THEN CAST(size AS bigint) END) * 8192 AS LogBytes,
                   SUM(CASE WHEN type = 1 THEN CAST(FILEPROPERTY(name, 'SpaceUsed') AS bigint) END) * 8192 AS LogUsedBytes
            FROM sys.database_files
        ) f
        WHERE d.database_id = DB_ID();
        """;

    // A table's rows are its heap's or clustered index's; its pages are every allocation unit of every index
    // (in-row, row-overflow and LOB). Data is the heap's or clustered index's used pages, the rest of the used pages
    // are its other indexes, and reserved but unused pages are free space inside the table.
    private const string TablesSql = """
        WITH r AS (
            SELECT p.object_id, SUM(p.rows) AS RowCnt FROM sys.partitions p WHERE p.index_id IN (0, 1) GROUP BY p.object_id
        ),
        pages AS (
            SELECT p.object_id, SUM(a.total_pages) AS Reserved, SUM(a.used_pages) AS Used,
                   SUM(CASE WHEN p.index_id IN (0, 1) THEN a.used_pages ELSE 0 END) AS DataPages
            FROM sys.partitions p
            JOIN sys.allocation_units a ON a.container_id = CASE WHEN a.type IN (1, 3) THEN p.hobt_id ELSE p.partition_id END
            GROUP BY p.object_id
        )
        SELECT s.name AS SchemaName, t.name AS TableName, ISNULL(r.RowCnt, 0) AS [RowCount],
               ISNULL(pages.Reserved, 0) * 8192 AS ReservedBytes, ISNULL(pages.DataPages, 0) * 8192 AS DataBytes,
               ISNULL(pages.Used - pages.DataPages, 0) * 8192 AS IndexBytes, ISNULL(pages.Reserved - pages.Used, 0) * 8192 AS UnusedBytes
        FROM sys.tables t
        JOIN sys.schemas s ON s.schema_id = t.schema_id
        LEFT JOIN r ON r.object_id = t.object_id
        LEFT JOIN pages ON pages.object_id = t.object_id
        WHERE t.is_ms_shipped = 0
        ORDER BY ReservedBytes DESC, s.name, t.name;
        """;

    private const string BackupsSql = """
        SELECT MAX(CASE WHEN b.type = 'D' THEN b.backup_finish_date END) AS LastFullBackup,
               MAX(CASE WHEN b.type = 'I' THEN b.backup_finish_date END) AS LastDifferentialBackup,
               MAX(CASE WHEN b.type = 'L' THEN b.backup_finish_date END) AS LastLogBackup
        FROM msdb.dbo.backupset b
        WHERE b.database_name = DB_NAME();
        """;

    public async Task<DatabaseUsage> GetAsync()
    {
        using var connection = connectionFactory.Create();
        var summary = await connection.QuerySingleAsync<DatabaseUsageSummary>(SummarySql);
        var tables = (await connection.QueryAsync<DatabaseTableUsage>(TablesSql, commandTimeout: 120)).ToList();
        DatabaseBackups? backups = null;
        try
        {
            backups = await connection.QuerySingleAsync<DatabaseBackups>(BackupsSql);
        }
        catch (Microsoft.Data.SqlClient.SqlException ex)
        {
            // msdb's backup history isn't readable by every login; the page then says it couldn't tell.
            logger.LogInformation(ex, "Database usage: msdb backup history couldn't be read.");
        }
        foreach (var table in tables) table.Area = DatabaseUsageAreas.Of(table.SchemaName, table.TableName);
        return new DatabaseUsage
        {
            Summary = summary,
            Backups = backups,
            Tables = tables,
            Areas = tables.GroupBy(t => t.Area)
                .Select(g => new DatabaseAreaUsage
                {
                    Area = g.Key, TableCount = g.Count(), RowCount = g.Sum(t => t.RowCount), ReservedBytes = g.Sum(t => t.ReservedBytes)
                })
                .OrderByDescending(a => a.ReservedBytes).ThenBy(a => a.Area, StringComparer.Ordinal)
                .ToList(),
            Findings = DatabaseUsageFindings.For(summary, backups)
        };
    }
}
