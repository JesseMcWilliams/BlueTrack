using System.Globalization;
using Dapper;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using BlueTrack.Api.Data;

namespace BlueTrack.Api.HealthChecks;

/// <summary>
/// D-96 Part 3.2: a real, trivial query through the existing
/// IDbConnectionFactory -- a genuine connectivity check, not a stub.
/// D-389: the description also gives the database's size, data and log, from
/// sys.database_files (readable by the app's own login). A size it can't read
/// doesn't change the status.
/// </summary>
public sealed class SqlServerHealthCheck(IDbConnectionFactory connectionFactory, ILogger<SqlServerHealthCheck> logger) : IHealthCheck
{
    private const string SizeSql = """
        SELECT SUM(CASE WHEN type = 0 THEN CAST(size AS bigint) END) * 8192 AS DataBytes,
               SUM(CASE WHEN type = 0 THEN CAST(FILEPROPERTY(name, 'SpaceUsed') AS bigint) END) * 8192 AS DataUsedBytes,
               SUM(CASE WHEN type = 1 THEN CAST(size AS bigint) END) * 8192 AS LogBytes,
               SUM(CASE WHEN type = 1 THEN CAST(FILEPROPERTY(name, 'SpaceUsed') AS bigint) END) * 8192 AS LogUsedBytes
        FROM sys.database_files
        """;

    public sealed record DatabaseSize(long? DataBytes, long? DataUsedBytes, long? LogBytes, long? LogUsedBytes);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var connection = connectionFactory.Create();
            await connection.QuerySingleAsync<int>(new CommandDefinition("SELECT 1", cancellationToken: cancellationToken));
            string size;
            try
            {
                size = Describe(await connection.QuerySingleAsync<DatabaseSize>(new CommandDefinition(SizeSql, cancellationToken: cancellationToken)));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Couldn't read the database size.");
                size = "Database size: couldn't be read.";
            }
            return HealthCheckResult.Healthy($"SQL Server connection succeeded. {size}");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("SQL Server connection failed.", ex);
        }
    }

    /// <summary>"Database size: 3.1 GB (data 136 MB, 68 MB used; log 2.9 GB, 98% used)."</summary>
    public static string Describe(DatabaseSize size)
    {
        if (size.DataBytes is null && size.LogBytes is null)
            return "Database size: couldn't be read.";
        var total = (size.DataBytes ?? 0) + (size.LogBytes ?? 0);
        var data = size.DataBytes is { } d ? $"data {Bytes(d)}" + (size.DataUsedBytes is { } du ? $", {Bytes(du)} used" : "") : null;
        var log = size.LogBytes is { } l ? $"log {Bytes(l)}" + (size.LogUsedBytes is { } lu && l > 0 ? $", {Percent(lu, l)} used" : "") : null;
        return $"Database size: {Bytes(total)} ({string.Join("; ", new[] { data, log }.Where(p => p is not null))}).";
    }

    private static string Bytes(long bytes)
    {
        const double mb = 1024d * 1024, gb = mb * 1024;
        return bytes >= gb
            ? (bytes / gb).ToString("0.0", CultureInfo.InvariantCulture) + " GB"
            : Math.Round(bytes / mb).ToString("0", CultureInfo.InvariantCulture) + " MB";
    }

    private static string Percent(long part, long whole) =>
        Math.Round(100d * part / whole).ToString("0", CultureInfo.InvariantCulture) + "%";
}
