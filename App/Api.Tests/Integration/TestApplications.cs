using Dapper;
using Microsoft.Data.SqlClient;

namespace BlueTrack.Api.Tests.Integration;

/// <summary>
/// Deletes the throwaway Applications a test made, clearing any account, Safe or Target still assigned to one. The app
/// refuses to delete an Application in use, so this deletes with SQL. Delete the Application's Risk Exceptions first
/// (see <see cref="CreatedRiskExceptions"/>).
/// </summary>
public static class TestApplications
{
    public static async Task DeleteAsync(params IEnumerable<int> applicationKeys)
    {
        var keys = applicationKeys.ToArray();
        if (keys.Length == 0)
            return;
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("""
            UPDATE dbo.fact_account_progress SET ApplicationKey = NULL WHERE ApplicationKey IN @keys;
            UPDATE dbo.dim_safe SET ApplicationKey = NULL WHERE ApplicationKey IN @keys;
            UPDATE web.dim_target SET ApplicationKey = NULL WHERE ApplicationKey IN @keys;
            DELETE FROM web.dim_application WHERE ApplicationKey IN @keys;
            """, new { keys });
    }
}
