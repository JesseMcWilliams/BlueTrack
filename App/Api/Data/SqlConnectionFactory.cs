using System.Data;
using Microsoft.Data.SqlClient;

namespace BlueTrack.Api.Data;

/// <summary>
/// Reads ConnectionStrings:BlueTrackDb from appsettings.json -- Windows
/// Integrated Authentication (D-30), so no username/password ever appears
/// there. The app pool identity itself (a dedicated low-privilege domain
/// service account or gMSA, not the default ApplicationPoolIdentity) needs
/// a SQL Server login granted before this connects successfully.
///
/// D-429: during a scoped user's request (<see cref="DataScope"/>), each time
/// the connection opens it sets SESSION_CONTEXT(N'BlueTrack.ScopeUserKey'),
/// read-only, so row-level security shows only that user's Safes. A pooled
/// connection is reset when it is next opened, which clears the value, so
/// an unscoped request never inherits it.
/// </summary>
public sealed class SqlConnectionFactory(IConfiguration configuration) : IDbConnectionFactory
{
    private readonly string _connectionString =
        configuration.GetConnectionString("BlueTrackDb")
        ?? throw new InvalidOperationException("Missing ConnectionStrings:BlueTrackDb in configuration.");

    public IDbConnection Create()
    {
        var connection = new SqlConnection(_connectionString);
        if (DataScope.ScopeUserKey is int userKey)
        {
            connection.StateChange += (sender, e) =>
            {
                if (e.CurrentState == ConnectionState.Open && sender is SqlConnection opened)
                {
                    SetScope(opened, userKey);
                }
            };
        }
        return connection;
    }

    private static void SetScope(SqlConnection connection, int userKey)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "EXEC sys.sp_set_session_context @key = @key, @value = @value, @read_only = 1;";
        command.Parameters.Add(new SqlParameter("@key", SqlDbType.NVarChar, 128) { Value = DataScope.SessionKey });
        command.Parameters.Add(new SqlParameter("@value", SqlDbType.Int) { Value = userKey });
        command.ExecuteNonQuery();
    }
}
