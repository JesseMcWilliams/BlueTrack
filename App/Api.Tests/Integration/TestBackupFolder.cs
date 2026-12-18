using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace BlueTrack.Api.Tests.Integration;

/// <summary>
/// A folder a test owns for a real BACKUP DATABASE: under the test's own output
/// directory (which the CI runner's non-admin account can write and delete),
/// opened up to SQL Server's service account, which writes the backup file.
/// Delete it when the test ends, so backups don't pile up on the server (they
/// did in SQL Server's default backup folder: about 19 GB by 2026-12-17).
/// </summary>
public static class TestBackupFolder
{
    public static async Task<string> CreateAsync()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, $"IntegrationTest_backup_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);

        string? serviceAccount = null;
        try
        {
            await using var connection = new SqlConnection(TestDatabase.ConnectionString);
            serviceAccount = await connection.QuerySingleOrDefaultAsync<string>(
                "SELECT TOP 1 service_account FROM sys.dm_server_services WHERE filename LIKE '%sqlservr.exe%'");
        }
        catch (SqlException)
        {
            // Needs VIEW SERVER STATE; fall back to the default instance's service account.
        }
        serviceAccount ??= @"NT SERVICE\MSSQLSERVER";

        using var icacls = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("icacls", [folder, "/grant", $"{serviceAccount}:(OI)(CI)M"])
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
        await icacls.WaitForExitAsync();
        Assert.True(icacls.ExitCode == 0, $"Could not grant {serviceAccount} access to the test folder: {await icacls.StandardError.ReadToEndAsync()}");
        return folder;
    }
}
