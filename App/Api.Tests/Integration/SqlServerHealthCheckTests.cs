using BlueTrack.Api.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static BlueTrack.Api.HealthChecks.SqlServerHealthCheck;

namespace BlueTrack.Api.Tests.Integration;

/// <summary>D-389: the SQL Server health check gives the database's size, data and log.</summary>
public class SqlServerHealthCheckTests
{
    private const long Mb = 1024L * 1024;

    [Fact]
    public async Task AgainstTheTestDatabase_IsHealthy_AndGivesTheSize()
    {
        var check = new SqlServerHealthCheck(new TestDbConnectionFactory(), NullLogger<SqlServerHealthCheck>.Instance);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.StartsWith("SQL Server connection succeeded. Database size: ", result.Description);
        Assert.Contains("data ", result.Description);
        Assert.Contains("log ", result.Description);
    }

    [Fact]
    public void Describe_GivesTheTotal_DataAndUsed_LogAndPercentUsed()
    {
        Assert.Equal("Database size: 3.1 GB (data 136 MB, 68 MB used; log 2.9 GB, 98% used).",
            Describe(new DatabaseSize(136 * Mb, 68 * Mb, 3016 * Mb, 2957 * Mb)));
    }

    [Fact]
    public void Describe_LeavesOutWhatItCouldNotRead()
    {
        Assert.Equal("Database size: 136 MB (data 136 MB; log 0 MB).", Describe(new DatabaseSize(136 * Mb, null, 0, 0)));
        Assert.Equal("Database size: couldn't be read.", Describe(new DatabaseSize(null, null, null, null)));
    }
}
