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
// One at a time with the other "AdDiscoveryRuns" tests: a discovery run reads every LDAP domain in the database, so
// Run now would read the domains these tests add, and the new-account email reads the latest run, whichever test made it.
[Collection("AdDiscoveryRuns")]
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
                new AdDiscoveryScopeRepository(factory), new TargetRepository(factory), new BlueTrack.Api.RiskScoring.TargetMatchingService(factory),
                NullLogger<AdAccountDiscoveryService>.Instance);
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
                discovered, classification, new AccountClassificationService(classification), scopes, new TargetRepository(factory), new BlueTrack.Api.RiskScoring.TargetMatchingService(factory),
                NullLogger<AdAccountDiscoveryService>.Instance);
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
            // D-406: the higher of the group score and the scope's base score, not a combination.
            Assert.Equal(Math.Max(await discovered.CalculateRiskScoreAsync(accessGroupKeys), 600), merged.ComputedRiskScore);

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
                new AdDiscoveryScopeRepository(factory), new TargetRepository(factory), new BlueTrack.Api.RiskScoring.TargetMatchingService(factory),
                NullLogger<AdAccountDiscoveryService>.Instance);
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
    private sealed record TargetFound(int TargetKey, string TargetName, string TypeCode, int? RiskScore, string? Description, string? DiscoverySource);

    // D-386: computers under a scope become Targets: nested scopes (deepest wins), Exclude, disabled skipped, an
    // address-derived 'Other' target matched by hostname (type set, name and score kept), the same short hostname on
    // another computer (different ADGuid) not matched, a users-only scope not searched for computers and the reverse,
    // and a second run creates nothing.
    [Fact]
    public async Task ComputersUnderAScope_BecomeTargets()
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        var domain = $"ct-pc-{id}.local";
        string pcOu = $"OU=PCs{id},DC=ct,DC=local", serverOu = $"OU=Servers,OU=PCs{id},DC=ct,DC=local", retiredOu = $"OU=Retired,OU=PCs{id},DC=ct,DC=local";
        var userOu = $"OU=Users{id},DC=ct,DC=local";
        DirectoryComputer Pc(string name, string ou, string? os, bool enabled = true) =>
            new($"{name}$", $"CN={name},{ou}", Guid.NewGuid().ToString("D"), $"S-1-5-21-{id.GetHashCode() & 0xFFFF}-{name.GetHashCode() & 0xFFFF}", $"{name}.ct.local", os, enabled);

        var factory = new TestDbConnectionFactory();
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var runKeys = new List<int>();
        try
        {
            var ldapConfigKey = await connection.QuerySingleAsync<int>(
                "INSERT INTO web.ldap_config (DomainName, IsEnabled, UseTrustedConnection, UseSsl) OUTPUT inserted.LdapConfigKey VALUES (@domain, 1, 1, 0)", new { domain });
            var scopes = new AdDiscoveryScopeRepository(factory);
            await scopes.CreateAsync(new AdDiscoveryScope { LdapConfigKey = ldapConfigKey, DistinguishedName = pcOu, BaseRiskScore = 400, FindUsers = false, FindComputers = true }, null);
            await scopes.CreateAsync(new AdDiscoveryScope { LdapConfigKey = ldapConfigKey, DistinguishedName = serverOu, BaseRiskScore = 700, FindUsers = false, FindComputers = true }, null);
            await scopes.CreateAsync(new AdDiscoveryScope { LdapConfigKey = ldapConfigKey, DistinguishedName = retiredOu, IsExclude = true }, null);
            await scopes.CreateAsync(new AdDiscoveryScope { LdapConfigKey = ldapConfigKey, DistinguishedName = userOu, BaseRiskScore = 100 }, null);

            // An address-derived target (D-123) for one of the computers, and another computer's target with the same short hostname.
            var otherType = await connection.QuerySingleAsync<int>("SELECT TargetTypeKey FROM web.dim_target_type WHERE TypeCode = 'Other'");
            var addressTarget = await connection.QuerySingleAsync<int>(
                "INSERT INTO web.dim_target (TargetTypeKey, TargetName, RiskScore, DiscoverySource) OUTPUT inserted.TargetKey VALUES (@otherType, @name, 123, 'CyberArk ETL')",
                new { otherType, name = $"addr{id}" });
            await connection.ExecuteAsync("INSERT INTO web.target_identifier (TargetKey, IdentifierType, IdentifierValue) VALUES (@addressTarget, 'Hostname', @name)",
                new { addressTarget, name = $"ADDR{id}" });
            // D-123 stores a full DNS name as a Hostname too.
            var fqdnAddressTarget = await connection.QuerySingleAsync<int>(
                "INSERT INTO web.dim_target (TargetTypeKey, TargetName, RiskScore, DiscoverySource) OUTPUT inserted.TargetKey VALUES (@otherType, @name, 321, 'CyberArk ETL')",
                new { otherType, name = $"fq{id}.ct.local" });
            await connection.ExecuteAsync("INSERT INTO web.target_identifier (TargetKey, IdentifierType, IdentifierValue) VALUES (@fqdnAddressTarget, 'Hostname', @name)",
                new { fqdnAddressTarget, name = $"FQ{id}.CT.LOCAL" });
            var otherComputer = await connection.QuerySingleAsync<int>(
                "INSERT INTO web.dim_target (TargetTypeKey, TargetName, RiskScore, DiscoverySource) OUTPUT inserted.TargetKey VALUES (@otherType, @name, 50, 'Manual')",
                new { otherType, name = $"dup{id}.other.local" });
            await connection.ExecuteAsync("""
                INSERT INTO web.target_identifier (TargetKey, IdentifierType, IdentifierValue) VALUES (@otherComputer, 'Hostname', @name), (@otherComputer, 'ADGuid', @guid)
                """, new { otherComputer, name = $"dup{id}", guid = Guid.NewGuid().ToString("D") });

            var directory = new FakeAdDirectory(new() { [domain] = new() },
                new() { [domain] = [new DirectoryUser($"u_{id}", $"CN=u_{id},{userOu}", null, "u", true) { Attributes = new Dictionary<string, string>() }] })
            {
                PageSize = 2,
                ComputersByDomain = new()
                {
                    [domain] =
                    [
                        Pc($"ws{id}", pcOu, "Windows 11 Enterprise"),
                        Pc($"srv{id}", serverOu, "Windows Server 2022 Datacenter"),
                        Pc($"off{id}", pcOu, "Windows 10 Pro", enabled: false),
                        Pc($"old{id}", retiredOu, "Windows 10 Pro"),
                        Pc($"addr{id}", pcOu, "Windows 10 Enterprise"),
                        Pc($"dup{id}", pcOu, null),
                        Pc($"fq{id}", serverOu, "Windows Server 2019 Standard"),
                        Pc($"nouser{id}", userOu, "Windows 11 Pro")
                    ]
                }
            };

            var classification = new AccountClassificationRepository(factory);
            var service = new AdAccountDiscoveryService(new LdapConfigRepository(factory), directory, new AccessGroupRepository(factory),
                new DiscoveredAccountRepository(factory), classification, new AccountClassificationService(classification),
                scopes, new TargetRepository(factory), new BlueTrack.Api.RiskScoring.TargetMatchingService(factory),
                NullLogger<AdAccountDiscoveryService>.Instance);
            var runs = new AdDiscoveryRunRepository(factory);
            runKeys.Add(await runs.StartAsync("Test"));
            var summary = await service.RunAsync();
            await runs.FinishAsync(runKeys[0], summary.Status, summary, null);

            Assert.Equal((5, 3, 1), (summary.TargetsFound, summary.TargetsCreated, summary.AccountsFound));
            Assert.Equal([pcOu, serverOu], directory.ComputerOuSearches.Where(s => s.Domain == domain).Select(s => s.DistinguishedName).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal([userOu], directory.OuSearches.Where(s => s.Domain == domain).Select(s => s.DistinguishedName).ToArray());
            var run = (await runs.GetRecentAsync(20)).Single(r => r.AdDiscoveryRunKey == runKeys[0]);
            Assert.Equal((5, 3), (run.TargetsFound, run.TargetsCreated));

            async Task<Dictionary<string, TargetFound>> TargetsAsync() => (await connection.QueryAsync<TargetFound>("""
                SELECT t.TargetKey, t.TargetName, tt.TypeCode, t.RiskScore, t.Description, t.DiscoverySource
                FROM web.dim_target t JOIN web.dim_target_type tt ON tt.TargetTypeKey = t.TargetTypeKey
                WHERE t.TargetName LIKE @pattern
                """, new { pattern = $"%{id}%" })).ToDictionary(t => t.TargetName);
            var targets = await TargetsAsync();

            var ws = targets[$"ws{id}.ct.local"];
            Assert.Equal(("Desktop", (int?)400, "Windows 11 Enterprise", "AD discovery"), (ws.TypeCode, ws.RiskScore, ws.Description, ws.DiscoverySource));
            var wsIdentifiers = (await connection.QueryAsync<string>("SELECT IdentifierType FROM web.target_identifier WHERE TargetKey = @k", new { k = ws.TargetKey })).Order().ToArray();
            Assert.Equal(["ADGuid", "ADSid", "FQDN", "Hostname"], wsIdentifiers);
            Assert.Equal(("Server", (int?)700), (targets[$"srv{id}.ct.local"].TypeCode, targets[$"srv{id}.ct.local"].RiskScore));
            Assert.DoesNotContain($"off{id}.ct.local", targets.Keys);
            Assert.DoesNotContain($"old{id}.ct.local", targets.Keys);
            Assert.DoesNotContain($"nouser{id}.ct.local", targets.Keys);

            // Matched by hostname: the type is set; the name, score and source stay; the identifiers are added.
            var addr = targets[$"addr{id}"];
            Assert.Equal((addressTarget, "Desktop", (int?)123, "CyberArk ETL"), (addr.TargetKey, addr.TypeCode, addr.RiskScore, addr.DiscoverySource));
            Assert.Equal(4, await connection.QuerySingleAsync<int>("SELECT COUNT(*) FROM web.target_identifier WHERE TargetKey = @addressTarget", new { addressTarget }));

            // Its DNS name held as a Hostname: matched, retyped; its FQDN isn't added again, its short hostname is.
            var fq = targets[$"fq{id}.ct.local"];
            Assert.Equal((fqdnAddressTarget, "Server", (int?)321), (fq.TargetKey, fq.TypeCode, fq.RiskScore));
            Assert.Equal(["ADGuid", "ADSid", "Hostname", "Hostname"],
                (await connection.QueryAsync<string>("SELECT IdentifierType FROM web.target_identifier WHERE TargetKey = @k", new { k = fqdnAddressTarget })).Order().ToArray());

            // Same short hostname, another ADGuid: a new target, without the hostname (it stays the other computer's).
            var dup = targets[$"dup{id}.ct.local"];
            Assert.NotEqual(otherComputer, dup.TargetKey);
            Assert.Equal("Other", dup.TypeCode);
            Assert.Equal(["ADGuid", "ADSid", "FQDN"], (await connection.QueryAsync<string>("SELECT IdentifierType FROM web.target_identifier WHERE TargetKey = @k", new { k = dup.TargetKey })).Order().ToArray());
            Assert.Equal("Other", targets[$"dup{id}.other.local"].TypeCode);

            // A second run finds the same computers and changes nothing, even after an analyst changes a score.
            await connection.ExecuteAsync("UPDATE web.dim_target SET RiskScore = 900 WHERE TargetKey = @k", new { k = ws.TargetKey });
            runKeys.Add(await runs.StartAsync("Test"));
            var again = await service.RunAsync();
            await runs.FinishAsync(runKeys[1], again.Status, again, null);
            Assert.Equal((5, 0), (again.TargetsFound, again.TargetsCreated));
            var after = await TargetsAsync();
            Assert.Equal(targets.Count, after.Count);
            Assert.Equal((int?)900, after[$"ws{id}.ct.local"].RiskScore);
        }
        finally
        {
            await connection.ExecuteAsync("""
                DECLARE @keys TABLE (TargetKey INT);
                INSERT INTO @keys SELECT TargetKey FROM web.dim_target WHERE TargetName LIKE @pattern;
                DELETE FROM web.target_identifier WHERE TargetKey IN (SELECT TargetKey FROM @keys);
                DELETE FROM web.dim_target WHERE TargetKey IN (SELECT TargetKey FROM @keys);
                DELETE FROM web.discovered_account WHERE DomainName = @domain;
                DELETE FROM web.ldap_config WHERE DomainName = @domain;
                DELETE FROM web.ad_discovery_run WHERE AdDiscoveryRunKey IN @runKeys;
                """, new { pattern = $"%{id}%", domain, runKeys });
        }
    }
    private sealed record GroupFound(int AccessGroupKey, string GroupName, string GroupIdentifier, int BaseRiskScore, string? Description,
        string? DiscoverySource, string? SorAddress, int? AdScopeKey, DateTime? AdMissingSince);

    // D-387: security groups under a scope become Access Groups, and their members are read in the same run; a
    // distribution group and an excluded one are skipped; existing Access Groups named DOMAIN\name or by DN are matched
    // and keep their score; a bare name another domain's scope already found isn't matched; a group no longer found is
    // flagged, not deleted, and unflagged when it is found again.
    [Fact]
    public async Task GroupsUnderAScope_BecomeAccessGroups()
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        var seed = Math.Abs(BitConverter.ToInt32(Guid.NewGuid().ToByteArray(), 0));
        string domain = $"ct-grp-{id}.local", otherDomain = $"ct-grpo-{id}.local";
        string groupOu = $"OU=Groups{id},DC=ct,DC=local", oldOu = $"OU=Old,OU=Groups{id},DC=ct,DC=local";
        var label = $"ct-grp-{id}";
        DirectoryGroup Group(string name, string ou, int n, bool security = true) =>
            new(name, $"CN={name},{ou}", $"S-1-5-21-{seed}-7-{n}", $"{name} description", security);
        var g1 = Group($"g1{id}", groupOu, 1);
        var g2 = Group($"g2{id}", groupOu, 2);
        var g3 = Group($"g3{id}", groupOu, 3);
        var g4 = Group($"g4{id}", groupOu, 4);
        var list = Group($"list{id}", groupOu, 5, security: false);
        var old = Group($"old{id}", oldOu, 6);

        var factory = new TestDbConnectionFactory();
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var runKeys = new List<int>();
        try
        {
            var ldapConfigKey = await connection.QuerySingleAsync<int>(
                "INSERT INTO web.ldap_config (DomainName, IsEnabled, UseTrustedConnection, UseSsl) OUTPUT inserted.LdapConfigKey VALUES (@domain, 1, 1, 0)", new { domain });
            var otherConfigKey = await connection.QuerySingleAsync<int>(
                "INSERT INTO web.ldap_config (DomainName, IsEnabled, UseTrustedConnection, UseSsl, UseAsDataSource) OUTPUT inserted.LdapConfigKey VALUES (@otherDomain, 1, 1, 0, 0)", new { otherDomain });
            var scopes = new AdDiscoveryScopeRepository(factory);
            var scopeKey = await scopes.CreateAsync(new AdDiscoveryScope { LdapConfigKey = ldapConfigKey, DistinguishedName = groupOu, BaseRiskScore = 500, FindUsers = false, FindGroups = true }, null);
            await scopes.CreateAsync(new AdDiscoveryScope { LdapConfigKey = ldapConfigKey, DistinguishedName = oldOu, IsExclude = true }, null);
            var otherScopeKey = await scopes.CreateAsync(new AdDiscoveryScope { LdapConfigKey = otherConfigKey, DistinguishedName = "OU=X,DC=o", FindUsers = false, FindGroups = true }, null);

            async Task<int> AccessGroup(string name, string identifier, int score, int? adScopeKey = null) => await connection.QuerySingleAsync<int>("""
                INSERT INTO web.dim_access_group (GroupName, GroupIdentifier, BaseRiskScore, DiscoverySource, AdScopeKey)
                OUTPUT inserted.AccessGroupKey VALUES (@name, @identifier, @score, 'Manual', @adScopeKey)
                """, new { name, identifier, score, adScopeKey });
            var byLabel = await AccessGroup($"Group two {id}", $"{label}\\{g2.SamAccountName}", 77);
            var byDn = await AccessGroup($"Group three {id}", g3.DistinguishedName!, 88);
            var claimed = await AccessGroup($"Group four {id}", g4.SamAccountName, 99, otherScopeKey);

            var member = new DirectoryUser($"m1_{id}", $"CN=m1_{id},OU=Users,DC=ct,DC=local", null, "m1", true);
            var directory = new FakeAdDirectory(new() { [domain] = new() { [g1.ObjectSid!] = [member] } })
            {
                GroupsByDomain = new() { [domain] = [g1, g2, g3, g4, list, old] }
            };
            var classification = new AccountClassificationRepository(factory);
            var service = new AdAccountDiscoveryService(new LdapConfigRepository(factory), directory, new AccessGroupRepository(factory),
                new DiscoveredAccountRepository(factory), classification, new AccountClassificationService(classification),
                scopes, new TargetRepository(factory), new BlueTrack.Api.RiskScoring.TargetMatchingService(factory),
                NullLogger<AdAccountDiscoveryService>.Instance);
            var runs = new AdDiscoveryRunRepository(factory);
            async Task<AdDiscoveryRunSummary> RunAsync()
            {
                var key = await runs.StartAsync("Test");
                runKeys.Add(key);
                var summary = await service.RunAsync();
                await runs.FinishAsync(key, summary.Status, summary, null);
                return summary;
            }
            async Task<Dictionary<string, GroupFound>> GroupsAsync() => (await connection.QueryAsync<GroupFound>("""
                SELECT AccessGroupKey, GroupName, GroupIdentifier, BaseRiskScore, Description, DiscoverySource, SorAddress, AdScopeKey, AdMissingSince
                FROM web.dim_access_group WHERE GroupName LIKE @pattern
                """, new { pattern = $"%{id}%" })).ToDictionary(g => g.GroupName);

            var first = await RunAsync();
            Assert.Equal((4, 2, 0, 1), (first.GroupsFound, first.GroupsCreated, first.GroupsMissing, first.AccountsFound));
            var run = (await runs.GetRecentAsync(20)).Single(r => r.AdDiscoveryRunKey == runKeys[0]);
            Assert.Equal((4, 2, 0), (run.GroupsFound, run.GroupsCreated, run.GroupsMissing));

            var groups = await GroupsAsync();
            var created = groups[g1.SamAccountName];
            Assert.Equal((g1.ObjectSid, 500, $"g1{id} description", "AD discovery", domain, (int?)scopeKey, (DateTime?)null),
                (created.GroupIdentifier, created.BaseRiskScore, created.Description, created.DiscoverySource, created.SorAddress, created.AdScopeKey, created.AdMissingSince));
            Assert.Equal("Domain", await connection.QuerySingleAsync<string>(
                "SELECT st.SorTypeName FROM web.dim_access_group g JOIN web.dim_sor_type st ON st.SorTypeKey = g.SorTypeKey WHERE g.AccessGroupKey = @k", new { k = created.AccessGroupKey }));
            // Its member was read in the same run.
            Assert.Equal(created.AccessGroupKey, await connection.QuerySingleAsync<int>("""
                SELECT m.AccessGroupKey FROM web.discovered_account_access_group_map m
                JOIN web.discovered_account d ON d.DiscoveredAccountKey = m.DiscoveredAccountKey WHERE d.DomainName = @domain AND d.SamAccountName = @sam
                """, new { domain, sam = member.SamAccountName }));

            Assert.Equal((byLabel, 77, (int?)scopeKey), (groups[$"Group two {id}"].AccessGroupKey, groups[$"Group two {id}"].BaseRiskScore, groups[$"Group two {id}"].AdScopeKey));
            Assert.Equal((byDn, 88, (int?)scopeKey), (groups[$"Group three {id}"].AccessGroupKey, groups[$"Group three {id}"].BaseRiskScore, groups[$"Group three {id}"].AdScopeKey));
            // Another domain's scope found the bare name: not matched, a new group by SID instead.
            Assert.Equal((int?)otherScopeKey, groups[$"Group four {id}"].AdScopeKey);
            Assert.Equal(g4.ObjectSid, groups[g4.SamAccountName].GroupIdentifier);
            Assert.DoesNotContain(list.SamAccountName, groups.Keys);
            Assert.DoesNotContain(old.SamAccountName, groups.Keys);

            // g1 is gone from AD: flagged, kept; the date stays on the next run; it comes back: unflagged.
            directory.GroupsByDomain[domain] = [g2, g3, g4];
            var second = await RunAsync();
            Assert.Equal((3, 0, 1), (second.GroupsFound, second.GroupsCreated, second.GroupsMissing));
            var missingSince = (await GroupsAsync())[g1.SamAccountName].AdMissingSince;
            Assert.NotNull(missingSince);
            await RunAsync();
            Assert.Equal(missingSince, (await GroupsAsync())[g1.SamAccountName].AdMissingSince);
            Assert.Null((await GroupsAsync())[$"Group two {id}"].AdMissingSince);

            directory.GroupsByDomain[domain] = [g1, g2, g3, g4];
            var back = await RunAsync();
            Assert.Equal((4, 0, 0), (back.GroupsFound, back.GroupsCreated, back.GroupsMissing));
            Assert.Null((await GroupsAsync())[g1.SamAccountName].AdMissingSince);
        }
        finally
        {
            await connection.ExecuteAsync("""
                DELETE m FROM web.discovered_account_access_group_map m JOIN web.discovered_account d ON d.DiscoveredAccountKey = m.DiscoveredAccountKey
                WHERE d.DomainName = @domain;
                DELETE FROM web.discovered_account WHERE DomainName = @domain;
                DELETE m FROM web.discovered_account_access_group_map m JOIN web.dim_access_group g ON g.AccessGroupKey = m.AccessGroupKey WHERE g.GroupName LIKE @pattern;
                DELETE FROM web.dim_access_group WHERE GroupName LIKE @pattern;
                DELETE FROM web.ldap_config WHERE DomainName IN (@domain, @otherDomain);
                DELETE FROM web.ad_discovery_run WHERE AdDiscoveryRunKey IN @runKeys;
                """, new { domain, otherDomain, pattern = $"%{id}%", runKeys });
        }
    }
}
