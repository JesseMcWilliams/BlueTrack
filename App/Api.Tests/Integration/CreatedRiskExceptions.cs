using Dapper;
using Microsoft.Data.SqlClient;

namespace BlueTrack.Api.Tests.Integration;

/// <summary>
/// Records the Risk Exceptions a test creates, with any Application or throwaway account made for them, and deletes
/// them afterwards. Revoking isn't enough: a revoked exception stays in the table, and the local test database kept
/// every one from earlier runs until one page of the Risk Exceptions list no longer held them. Nothing in the app
/// deletes an exception, so this deletes with SQL, unlinking whatever points at them first.
/// </summary>
public sealed class CreatedRiskExceptions
{
    private readonly List<int> _exceptions = [];
    private readonly List<int> _applications = [];
    private readonly List<long> _accounts = [];

    public int Add(int exceptionKey)
    {
        _exceptions.Add(exceptionKey);
        return exceptionKey;
    }

    /// <summary>An Application the test made; every exception on it is deleted with it.</summary>
    public int AddApplication(int applicationKey)
    {
        _applications.Add(applicationKey);
        return applicationKey;
    }

    /// <summary>A throwaway account the test made; every exception on it is deleted with it.</summary>
    public long AddAccount(long accountKey)
    {
        _accounts.Add(accountKey);
        return accountKey;
    }

    public async Task DeleteAsync()
    {
        if (_exceptions.Count == 0 && _applications.Count == 0 && _accounts.Count == 0)
            return;
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("""
            DECLARE @keys TABLE (ExceptionKey int PRIMARY KEY);
            INSERT INTO @keys SELECT ExceptionKey FROM web.risk_exception
            WHERE ExceptionKey IN @exceptions OR ApplicationKey IN @applications OR AccountKey IN @accounts;
            UPDATE dbo.fact_account_progress SET ExceptionKey = NULL WHERE ExceptionKey IN (SELECT ExceptionKey FROM @keys);
            DELETE FROM web.risk_exception WHERE ExceptionKey IN (SELECT ExceptionKey FROM @keys);

            DELETE FROM dbo.fact_account_progress_history WHERE AccountKey IN @accounts;
            DELETE FROM web.account_progress_lock WHERE AccountKey IN @accounts;
            DELETE FROM dbo.fact_account_progress WHERE AccountKey IN @accounts;
            DELETE FROM web.account_risk_score WHERE AccountKey IN @accounts;
            DELETE FROM dbo.fact_account WHERE AccountKey IN @accounts;
            """, new { exceptions = _exceptions, applications = _applications, accounts = _accounts });
        await TestApplications.DeleteAsync(_applications);
        _exceptions.Clear();
        _applications.Clear();
        _accounts.Clear();
    }
}
