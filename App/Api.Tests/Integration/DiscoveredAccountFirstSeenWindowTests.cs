using BlueTrack.Api.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace BlueTrack.Api.Tests.Integration;

/// <summary>
/// D-385 notification window: an account first seen a millisecond after its discovery run started, or just before it
/// finished, is in the run's "new account in a discovery OU" list. The run's times used to go as SQL datetime
/// (1/300 s), which rounded the start up past such an account (seen on CI as AdAccountDiscoveryMultiDomainTests
/// counting 1 new account of 4, when the faked run took a few milliseconds).
/// </summary>
public class DiscoveredAccountFirstSeenWindowTests
{
    [Fact]
    public async Task AccountsSeenWithinMillisecondsOfTheRunsStartAndEnd_AreFirstSeenInIt()
    {
        var domain = $"win{Guid.NewGuid():N}"[..12] + ".local";
        // .1251 s rounds up to .127 as datetime; .1262 s is after the start but before that.
        var startedAt = new DateTime(2026, 12, 22, 19, 31, 47, DateTimeKind.Unspecified).AddTicks(1_251_000);
        var finishedAt = startedAt.AddTicks(30_000);   // 3 ms later: .1281, which rounds down to .127 as datetime
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        try
        {
            await connection.ExecuteAsync("""
                INSERT INTO web.discovered_account (DomainName, SamAccountName, FoundBy, DiscoveredDate)
                VALUES (@domain, 'first', 'OU', @first), (@domain, 'last', 'Both', @last), (@domain, 'before', 'OU', @before)
                """, new
            {
                domain,
                first = new DbString { Value = startedAt.AddTicks(11_000).ToString("yyyy-MM-dd HH:mm:ss.fffffff"), IsAnsi = true },
                last = new DbString { Value = finishedAt.AddTicks(-2_000).ToString("yyyy-MM-dd HH:mm:ss.fffffff"), IsAnsi = true },
                before = new DbString { Value = startedAt.AddTicks(-5_000).ToString("yyyy-MM-dd HH:mm:ss.fffffff"), IsAnsi = true }
            });

            var (accounts, _) = await new DiscoveredAccountRepository(new TestDbConnectionFactory()).GetFirstSeenByOuAsync(startedAt, finishedAt, 500);

            Assert.Equal(["first", "last"], accounts.Where(a => a.DomainName == domain).Select(a => a.SamAccountName).Order(StringComparer.Ordinal).ToArray());
        }
        finally
        {
            await connection.ExecuteAsync("DELETE FROM web.discovered_account WHERE DomainName = @domain", new { domain });
        }
    }
}
