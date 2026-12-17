using BlueTrack.Api.AdDiscovery;
using BlueTrack.Api.Data;
using BlueTrack.Api.Models;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BlueTrack.Api.Tests.Integration;

/// <summary>
/// D-214: AD Account Discovery over two configured domains, with a fake
/// directory (only one real domain exists to test against). Each domain is
/// read on its own: a group found only in one domain gives that domain's
/// members, the same user name in both domains is two accounts, a user in two
/// groups of one domain is one account with both groups, and a domain that
/// fails doesn't stop the other. Everything the test adds is removed.
/// </summary>
public class AdAccountDiscoveryMultiDomainTests
{
    private sealed record Found(string DomainName, string SamAccountName, string? DisplayName, int GroupCount);

    private static DirectoryUser User(string sam, string domain) => new(sam, $"CN={sam},DC={domain}", null, $"{sam} ({domain})", true);

    [Fact]
    public async Task EachDomainIsReadOnItsOwn_AndAFailingDomainDoesNotStopTheOthers()
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        string domainA = $"ct-a-{id}.local", domainB = $"ct-b-{id}.local", domainDown = $"ct-down-{id}.local";
        string groupA = $"CT_GroupA_{id}", groupShared = $"CT_GroupShared_{id}";
        var factory = new TestDbConnectionFactory();
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var accessGroupKeys = new List<int>();
        try
        {
            foreach (var domain in new[] { domainA, domainB, domainDown })
            {
                await connection.ExecuteAsync(
                    "INSERT INTO web.ldap_config (DomainName, IsEnabled, UseTrustedConnection, UseSsl) VALUES (@domain, 1, 1, 0)", new { domain });
            }
            foreach (var group in new[] { groupA, groupShared })
            {
                accessGroupKeys.Add(await connection.QuerySingleAsync<int>("""
                    INSERT INTO web.dim_access_group (GroupName, GroupIdentifier, BaseRiskScore) OUTPUT inserted.AccessGroupKey
                    VALUES (@group, @group, 50)
                    """, new { group }));
            }

            var directory = new FakeAdDirectory(new()
            {
                // Domain A has both groups; svc_app is in both of them.
                [domainA] = new() { [groupA] = [User($"svc_app_{id}", "a"), User($"only_a_{id}", "a")], [groupShared] = [User($"svc_app_{id}", "a")] },
                // Domain B has only the shared group, with a user of the same name as one in A.
                [domainB] = new() { [groupShared] = [User($"svc_app_{id}", "b")] }
            }, failingDomain: domainDown);

            var classification = new AccountClassificationRepository(factory);
            var service = new AdAccountDiscoveryService(new LdapConfigRepository(factory), directory, new AccessGroupRepository(factory),
                new DiscoveredAccountRepository(factory), classification, new AccountClassificationService(classification),
                new AdDiscoveryScopeRepository(factory), NullLogger<AdAccountDiscoveryService>.Instance);
            await service.RunAsync();

            var found = (await connection.QueryAsync<Found>("""
                SELECT d.DomainName, d.SamAccountName, d.DisplayName,
                       (SELECT COUNT(*) FROM web.discovered_account_access_group_map m WHERE m.DiscoveredAccountKey = d.DiscoveredAccountKey) AS GroupCount
                FROM web.discovered_account d WHERE d.DomainName IN @domains ORDER BY d.DomainName, d.SamAccountName
                """, new { domains = new[] { domainA, domainB, domainDown } })).ToList();

            Assert.Equal(
                [new Found(domainA, $"only_a_{id}", $"only_a_{id} (a)", 1), new Found(domainA, $"svc_app_{id}", $"svc_app_{id} (a)", 2),
                 new Found(domainB, $"svc_app_{id}", $"svc_app_{id} (b)", 1)],
                found);
        }
        finally
        {
            await connection.ExecuteAsync("""
                DELETE m FROM web.discovered_account_access_group_map m JOIN web.discovered_account d ON d.DiscoveredAccountKey = m.DiscoveredAccountKey
                WHERE d.DomainName IN @domains;
                DELETE FROM web.discovered_account WHERE DomainName IN @domains;
                DELETE FROM web.ldap_config WHERE DomainName IN @domains;
                DELETE FROM web.dim_access_group WHERE AccessGroupKey IN @accessGroupKeys;
                """, new { domains = new[] { domainA, domainB, domainDown }, accessGroupKeys });
        }
    }
    private sealed record OuFound(string SamAccountName, string FoundBy, int? ScopeKey, int? ComputedRiskScore, string? AccountClass, string? ClassSource, DateTime? WhenCreated);

    // D-385: an Include scope's users are found (in pages), minus an Exclude scope's; a user found by OU and by group
    // is one account (Both) scored with both; the scope's class is applied by the reclassify; the notification lists
    // the accounts first seen by OU in the run.
    [Fact]
    public async Task UsersUnderAnIncludeScope_AreFound_MinusAnExcludeScope_AndMergedWithGroupMembers()
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        var domain = $"ct-ou-{id}.local";
        var group = $"CT_GroupOu_{id}";
        string svcOu = $"OU=Svc{id},DC=ct,DC=local", excludedOu = $"OU=Old,OU=Svc{id},DC=ct,DC=local";
        var created = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        DirectoryUser InOu(string sam, string ou) => new(sam, $"CN={sam},{ou}", null, sam, true) { WhenCreated = created, Attributes = new Dictionary<string, string>() };

        var factory = new TestDbConnectionFactory();
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var accessGroupKeys = new List<int>();
        int? runKey = null;
        try
        {
            var ldapConfigKey = await connection.QuerySingleAsync<int>(
                "INSERT INTO web.ldap_config (DomainName, IsEnabled, UseTrustedConnection, UseSsl) OUTPUT inserted.LdapConfigKey VALUES (@domain, 1, 1, 0)", new { domain });
            accessGroupKeys.Add(await connection.QuerySingleAsync<int>(
                "INSERT INTO web.dim_access_group (GroupName, GroupIdentifier, BaseRiskScore) OUTPUT inserted.AccessGroupKey VALUES (@group, @group, 50)", new { group }));
            var scopes = new AdDiscoveryScopeRepository(factory);
            var includeKey = await scopes.CreateAsync(new AdDiscoveryScope { LdapConfigKey = ldapConfigKey, DistinguishedName = svcOu, BaseRiskScore = 600, AssignClass = "Service" }, null);
            await scopes.CreateAsync(new AdDiscoveryScope { LdapConfigKey = ldapConfigKey, DistinguishedName = excludedOu, IsExclude = true }, null);

            var both = InOu($"both_{id}", svcOu);
            var directory = new FakeAdDirectory(
                new() { [domain] = new() { [group] = [both, User($"grp_{id}", "g")] } },
                new() { [domain] = [InOu($"svc1_{id}", svcOu), InOu($"svc2_{id}", svcOu), InOu($"svc3_{id}", svcOu), InOu($"old_{id}", excludedOu), InOu($"elsewhere_{id}", "OU=Users,DC=ct,DC=local")] })
            { PageSize = 2 };

            var classification = new AccountClassificationRepository(factory);
            var discovered = new DiscoveredAccountRepository(factory);
            var service = new AdAccountDiscoveryService(new LdapConfigRepository(factory), directory, new AccessGroupRepository(factory),
                discovered, classification, new AccountClassificationService(classification), scopes, NullLogger<AdAccountDiscoveryService>.Instance);
            var runs = new AdDiscoveryRunRepository(factory);
            runKey = await runs.StartAsync("Test");
            var summary = await service.RunAsync();
            await runs.FinishAsync(runKey.Value, summary.Status, summary, null);

            var found = (await connection.QueryAsync<OuFound>("""
                SELECT SamAccountName, FoundBy, ScopeKey, ComputedRiskScore, AccountClass, ClassSource, WhenCreated
                FROM web.discovered_account WHERE DomainName = @domain ORDER BY SamAccountName
                """, new { domain })).ToDictionary(f => f.SamAccountName);

            Assert.Equal([$"both_{id}", $"grp_{id}", $"svc1_{id}", $"svc2_{id}", $"svc3_{id}"], found.Keys.Order(StringComparer.Ordinal).ToArray());
            Assert.Equal([(svcOu, true)], directory.OuSearches.Where(s => s.Domain == domain).Select(s => (s.DistinguishedName, s.IncludeSubtree)).ToArray());

            var ouOnly = found[$"svc1_{id}"];
            Assert.Equal(("OU", (int?)includeKey, (int?)600, "Service", "Scope", (DateTime?)created),
                (ouOnly.FoundBy, ouOnly.ScopeKey, ouOnly.ComputedRiskScore, ouOnly.AccountClass, ouOnly.ClassSource, ouOnly.WhenCreated));

            var merged = found[$"both_{id}"];
            Assert.Equal(("Both", (int?)includeKey, "Service"), (merged.FoundBy, merged.ScopeKey, merged.AccountClass));
            Assert.Equal(await discovered.CalculateRiskScoreAsync(accessGroupKeys, 600), merged.ComputedRiskScore);
            Assert.True(merged.ComputedRiskScore > 600);

            var groupOnly = found[$"grp_{id}"];
            Assert.Equal(("Group", (int?)null), (groupOnly.FoundBy, groupOnly.ScopeKey));
            Assert.Equal(5, summary.AccountsFound);

            // The Found by filter and the new-account notification.
            var byOu = await discovered.GetListAsync(status: null, pageSize: 500, filter: new DiscoveredAccountFilter(FoundBy: "OU"));
            Assert.Equal([$"svc1_{id}", $"svc2_{id}", $"svc3_{id}"], byOu.Where(a => a.DomainName == domain).Select(a => a.SamAccountName).Order(StringComparer.Ordinal).ToArray());
            var check = new BlueTrack.Api.Notifications.AdDiscoveryNewOuAccountCheck(runs, discovered, new NotificationRepository(factory),
                new AppConfigRepository(factory), TimeProvider.System);
            var email = Assert.Single(await check.EvaluateAsync());
            Assert.Equal(BlueTrack.Api.Notifications.AdDiscoveryNewOuAccountCheck.DedupKeyFor(runKey.Value), email.DedupKey);
            Assert.Contains($"svc1_{id}", email.Body);
            Assert.Contains($"both_{id}", email.Body);
            Assert.DoesNotContain($"grp_{id}", email.Body);
        }
        finally
        {
            await connection.ExecuteAsync("""
                DELETE m FROM web.discovered_account_access_group_map m JOIN web.discovered_account d ON d.DiscoveredAccountKey = m.DiscoveredAccountKey
                WHERE d.DomainName = @domain;
                DELETE FROM web.discovered_account WHERE DomainName = @domain;
                DELETE FROM web.ad_owner_lookup WHERE DomainName = @domain;
                DELETE FROM web.ldap_config WHERE DomainName = @domain;   -- cascades to its scopes
                DELETE FROM web.dim_access_group WHERE AccessGroupKey IN @accessGroupKeys;
                DELETE FROM web.ad_discovery_run WHERE AdDiscoveryRunKey = @runKey;
                """, new { domain, accessGroupKeys, runKey });
        }
    }

    // D-324: a domain not used as a data source isn't read, even though it is enabled for its other uses.
    [Fact]
    public async Task ADomainNotUsedAsADataSource_IsNotRead()
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        string domainRead = $"ct-read-{id}.local", domainSkipped = $"ct-skip-{id}.local";
        var group = $"CT_GroupDs_{id}";
        var factory = new TestDbConnectionFactory();
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var accessGroupKeys = new List<int>();
        try
        {
            await connection.ExecuteAsync(
                "INSERT INTO web.ldap_config (DomainName, IsEnabled, UseTrustedConnection, UseSsl, UseAsDataSource) VALUES (@domainRead, 1, 1, 0, 1), (@domainSkipped, 1, 1, 0, 0)",
                new { domainRead, domainSkipped });
            accessGroupKeys.Add(await connection.QuerySingleAsync<int>(
                "INSERT INTO web.dim_access_group (GroupName, GroupIdentifier, BaseRiskScore) OUTPUT inserted.AccessGroupKey VALUES (@group, @group, 50)", new { group }));

            var directory = new FakeAdDirectory(new()
            {
                [domainRead] = new() { [group] = [User($"read_{id}", "r")] },
                [domainSkipped] = new() { [group] = [User($"skipped_{id}", "s")] }
            }, failingDomain: null);
            var classification = new AccountClassificationRepository(factory);
            var service = new AdAccountDiscoveryService(new LdapConfigRepository(factory), directory, new AccessGroupRepository(factory),
                new DiscoveredAccountRepository(factory), classification, new AccountClassificationService(classification),
                new AdDiscoveryScopeRepository(factory), NullLogger<AdAccountDiscoveryService>.Instance);
            await service.RunAsync();

            var found = (await connection.QueryAsync<string>(
                "SELECT DomainName FROM web.discovered_account WHERE DomainName IN @domains", new { domains = new[] { domainRead, domainSkipped } })).ToList();
            Assert.Equal([domainRead], found);
        }
        finally
        {
            await connection.ExecuteAsync("""
                DELETE m FROM web.discovered_account_access_group_map m JOIN web.discovered_account d ON d.DiscoveredAccountKey = m.DiscoveredAccountKey
                WHERE d.DomainName IN @domains;
                DELETE FROM web.discovered_account WHERE DomainName IN @domains;
                DELETE FROM web.ldap_config WHERE DomainName IN @domains;
                DELETE FROM web.dim_access_group WHERE AccessGroupKey IN @accessGroupKeys;
                """, new { domains = new[] { domainRead, domainSkipped }, accessGroupKeys });
        }
    }
}
