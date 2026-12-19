using BlueTrack.Api.Data;
using BlueTrack.Api.Ldap;
using BlueTrack.Api.Models;
using BlueTrack.Api.RiskScoring;
using Microsoft.Extensions.Logging;

namespace BlueTrack.Api.AdDiscovery;

/// <summary>
/// AD Account Discovery feature (2026-09-16): finds real AD accounts not yet
/// onboarded into CyberArk (no dbo.fact_account row) by matching their AD
/// group membership against web.dim_access_group's already-inventoried
/// groups, scoring each via Database/32's AccessGroupSet risk-scoring
/// variant, and upserting into web.discovered_account.
///
/// Scoped narrowly by design (confirmed directly): only members of AD groups
/// already in dim_access_group are ever considered -- not every account in a
/// domain -- and "risk from server access" means exactly what dim_access_group
/// already models (an AD group mapped to Target servers with a base risk
/// score), not a fresh per-server local-group enumeration.
///
/// Every enabled web.ldap_config row (Phase A) is processed independently;
/// one domain being unreachable never stops the others -- caught and logged
/// per domain, same isolation principle as
/// NotificationCheckBackgroundService's own per-check try/catch.
///
/// D-214: the directory is read through IAdDirectory (LdapAdDirectory in
/// production), so the multi-domain handling is tested with a fake.
///
/// D-233: when account classification is on, each domain also gets one
/// batched read of the matched users' attributes (UPN, employee ID/number,
/// the allow-listed rule attributes: ceil(users / 50) LDAP searches) and the
/// owner lookups (names left after stripping a Secondary/Admin name rule's
/// prefix/suffix, and the shared employee IDs, each capped at
/// MaxOwnerLookupValuesPerDomain values, 50 per search); after every domain,
/// AccountClassificationService reclassifies from what was stored.
///
/// D-385: each domain's enabled Include scopes (web.ad_discovery_scope) are then searched for users, deepest OU
/// first, a page at a time; users under an Exclude scope are skipped. A user found by OU and by group is one account
/// (FoundBy Both); one found only by OU is stored as its page is read (FoundBy OU), so a large OU is never held whole.
/// The scope's base score is one more value in the account's risk set; its class is applied by the reclassify.
///
/// D-386: an Include scope that finds computers is then searched for them the same way (enabled computers only, deepest
/// OU first, Exclude scopes applied); each becomes or updates a Target (TargetMatchingService.MatchOrCreateFromDirectoryAsync).
/// A computer no longer found leaves its Target as it is.
///
/// D-387: before a domain's group members are read, its Include scopes that find groups are searched for security
/// groups (Exclude scopes applied), each becoming or updating an Access Group (AccessGroupRepository
/// .MatchOrCreateFromDirectoryAsync), so a new group's members are found in the same run. A group a scope found before
/// and no longer finds is flagged (AdMissingSince), never deleted.
/// </summary>
public sealed class AdAccountDiscoveryService(
    LdapConfigRepository ldapConfigRepository,
    IAdDirectory directory,
    AccessGroupRepository accessGroupRepository,
    DiscoveredAccountRepository discoveredAccountRepository,
    AccountClassificationRepository classificationRepository,
    AccountClassificationService classificationService,
    AdDiscoveryScopeRepository scopeRepository,
    TargetRepository targetRepository,
    TargetMatchingService targetMatchingService,
    ILogger<AdAccountDiscoveryService> logger)
{
    /// <summary>D-386: the discovery source of a Target AD discovery creates.</summary>
    public const string TargetDiscoverySource = "AD discovery";

    /// <summary>D-233: at most this many names, and this many employee IDs, are looked up for owners per domain per run.</summary>
    public const int MaxOwnerLookupValuesPerDomain = 1000;

    /// <remarks>D-317: says what the run did, for its row in web.ad_discovery_run.</remarks>
    public async Task<AdDiscoveryRunSummary> RunAsync(CancellationToken cancellationToken = default)
    {
        // D-324: only the domains used as a data source.
        var configs = await ldapConfigRepository.GetDataSourcesAsync();
        if (configs.Count == 0)
        {
            return AdDiscoveryRunSummary.Skip("No enabled LDAP domain is used as a data source (Admin > Data Sources).");
        }

        var accessGroups = await accessGroupRepository.GetAllIdentifiersAsync();
        if (accessGroups.Count == 0 && !(await scopeRepository.GetAllAsync()).Any(s => s.IsEnabled && !s.IsExclude))
        {
            return AdDiscoveryRunSummary.Skip("No Access Groups are inventoried and no discovery OU is set (Admin > Data Sources), so there is nothing to look for.");
        }

        var settings = await classificationRepository.GetSettingsAsync();
        IReadOnlyList<AccountClassificationRule> ownerNameRules = settings.IsEnabled
            ? AccountClassifier.EvaluationOrder(await classificationRepository.GetRulesAsync())
                .Where(r => r.RuleType == "Name" && AccountClassifier.IsOwnerNameRule(r))
                .ToList()
            : [];

        var targetTypes = (await targetRepository.GetTargetTypesAsync()).ToDictionary(t => t.TypeCode, t => t.TargetTypeKey, StringComparer.OrdinalIgnoreCase);

        var domainsRead = 0;
        var accountsFound = 0;
        var targetsFound = 0;
        var targetsCreated = 0;
        var groupsFound = 0;
        var groupsCreated = 0;
        var groupsMissing = 0;
        var problems = new List<string>();
        foreach (var config in configs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var found = await ProcessDomainAsync(config, accessGroups, settings, ownerNameRules, targetTypes, cancellationToken);
                if (found is null)
                {
                    problems.Add($"{config.DomainName}: couldn't connect.");
                    continue;
                }
                domainsRead++;
                accountsFound += found.Accounts;
                targetsFound += found.Computers;
                targetsCreated += found.TargetsCreated;
                groupsFound += found.Groups;
                groupsCreated += found.GroupsCreated;
                groupsMissing += found.GroupsMissing;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "AD Account Discovery failed for domain '{DomainName}' -- continuing with any other configured domains.", config.DomainName);
                problems.Add($"{config.DomainName}: {ex.Message}");
            }
        }

        try
        {
            await classificationService.ReclassifyAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Account classification after AD Account Discovery failed -- the accounts were stored; Reclassify now can retry it.");
            problems.Add("Classifying the accounts failed; they were stored, and Reclassify now on Discovered Accounts can retry it.");
        }

        return new AdDiscoveryRunSummary(configs.Count, domainsRead, accountsFound, problems, null)
        {
            TargetsFound = targetsFound,
            TargetsCreated = targetsCreated,
            GroupsFound = groupsFound,
            GroupsCreated = groupsCreated,
            GroupsMissing = groupsMissing
        };
    }

    /// <summary>D-317: what was found in one domain: accounts (by group, D-385: or by OU), and D-386: computers and the new Targets among them.</summary>
    private sealed record DomainResult(int Accounts, int Computers, int TargetsCreated, int Groups, int GroupsCreated, int GroupsMissing);

    /// <returns>What was found in the domain, or null when it couldn't be opened.</returns>
    private async Task<DomainResult?> ProcessDomainAsync(
        LdapConfig config,
        IReadOnlyList<(int AccessGroupKey, string GroupName, string GroupIdentifier)> accessGroups,
        AccountClassificationSettings settings,
        IReadOnlyList<AccountClassificationRule> ownerNameRules,
        IReadOnlyDictionary<string, int> targetTypes,
        CancellationToken cancellationToken)
    {
        using var session = await directory.OpenAsync(config);
        if (session is null)
        {
            return null;
        }

        var scopes = await scopeRepository.GetEnabledForDomainAsync(config.LdapConfigKey);
        var excludes = scopes.Where(s => s.IsExclude).ToList();
        // Deepest OU first, so what nested scopes find takes the most specific one's score and class.
        var includes = scopes.Where(s => !s.IsExclude).OrderByDescending(s => DistinguishedNames.Normalize(s.DistinguishedName).Count(c => c == ',')).ToList();

        // D-387: groups first, so the members of a group found now are read below.
        var (groupsFound, groupsCreated, groupsMissing) = await FindGroupsAsync(session, config.DomainName, includes.Where(s => s.FindGroups).ToList(), excludes, cancellationToken);
        if (groupsCreated > 0)
        {
            accessGroups = await accessGroupRepository.GetAllIdentifiersAsync();
        }

        // Aggregate across every matched Access Group before scoring -- one
        // AD user can belong to several inventoried groups, and the risk
        // score has to reflect all of them together (the AccessGroupSet
        // scoring function), not one group at a time.
        var matchedUsers = new Dictionary<string, (DirectoryUser User, HashSet<int> AccessGroupKeys)>(StringComparer.OrdinalIgnoreCase);

        foreach (var (accessGroupKey, _, groupIdentifier) in accessGroups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var user in session.GetUserMembers(groupIdentifier) ?? [])
            {
                if (matchedUsers.TryGetValue(user.SamAccountName, out var existing))
                {
                    existing.AccessGroupKeys.Add(accessGroupKey);
                }
                else
                {
                    matchedUsers[user.SamAccountName] = (user, [accessGroupKey]);
                }
            }
        }

        // D-385: the users under each Include scope. Group members found here are only noted (stored below, as Both,
        // with the attributes read here); the others are stored page by page. Only names and IDs are kept for the
        // owner lookups.
        var owners = new OwnerLookupInputs(settings, ownerNameRules);
        var alsoFoundByOu = new Dictionary<string, (DirectoryUser User, AdDiscoveryScope Scope)>(StringComparer.OrdinalIgnoreCase);
        var foundOnlyByOu = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var scope in includes.Where(s => s.FindUsers))
        {
            await foreach (var page in session.FindUsersUnderAsync(scope.DistinguishedName, scope.IncludeSubtree, cancellationToken))
            {
                foreach (var user in page)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (excludes.Any(e => DistinguishedNames.IsUnder(user.DistinguishedName, e.DistinguishedName))) continue;
                    if (matchedUsers.ContainsKey(user.SamAccountName))
                    {
                        alsoFoundByOu.TryAdd(user.SamAccountName, (user, scope));
                        continue;
                    }
                    if (!foundOnlyByOu.Add(user.SamAccountName)) continue;
                    owners.Add(user, scope.AssignClass);
                    await ScoreAndStoreAsync(config.DomainName, user, [], attributesRead: true, "OU", scope);
                }
            }
        }

        // D-233: one batched read of the classification attributes of the group members the OU searches didn't read.
        var attributesRead = settings.IsEnabled && matchedUsers.Count > 0;
        if (attributesRead)
        {
            var toRead = matchedUsers.Keys.Where(sam => !alsoFoundByOu.ContainsKey(sam)).ToList();
            var detailed = (toRead.Count == 0 ? [] : session.FindUsers("sAMAccountName", toRead))
                .GroupBy(u => u.SamAccountName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var sam in toRead)
            {
                var (user, groups) = matchedUsers[sam];
                var detail = detailed.GetValueOrDefault(sam);
                matchedUsers[sam] = (user with
                {
                    UserPrincipalName = detail?.UserPrincipalName,
                    EmployeeId = detail?.EmployeeId,
                    EmployeeNumber = detail?.EmployeeNumber,
                    WhenCreated = detail?.WhenCreated,
                    Attributes = detail?.Attributes ?? new Dictionary<string, string>()
                }, groups);
            }
        }
        foreach (var (sam, (ouUser, _)) in alsoFoundByOu)
        {
            var (user, groups) = matchedUsers[sam];
            matchedUsers[sam] = (ouUser with { NestedPath = user.NestedPath }, groups);
        }

        var found = matchedUsers.Count + foundOnlyByOu.Count;
        if (settings.IsEnabled && found > 0)
        {
            foreach (var sam in matchedUsers.Keys)
            {
                owners.Add(matchedUsers[sam].User, alsoFoundByOu.TryGetValue(sam, out var both) ? both.Scope.AssignClass : null);
            }
            var discoveredNames = new HashSet<string>(matchedUsers.Keys.Concat(foundOnlyByOu), StringComparer.OrdinalIgnoreCase);
            var ownerLookups = ReadOwnerLookups(config.DomainName, session, settings, owners, discoveredNames);
            await classificationRepository.ReplaceOwnerLookupsAsync(config.DomainName, ownerLookups);
        }

        foreach (var (sam, (user, matchedAccessGroupKeys)) in matchedUsers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var scope = alsoFoundByOu.TryGetValue(sam, out var both) ? both.Scope : null;
            await ScoreAndStoreAsync(config.DomainName, user, matchedAccessGroupKeys.ToList(), attributesRead || scope is not null,
                scope is null ? "Group" : "Both", scope);
        }

        var (computers, created) = await FindComputersAsync(session, includes.Where(s => s.FindComputers).ToList(), excludes, targetTypes, cancellationToken);
        return new DomainResult(found, computers, created, groupsFound, groupsCreated, groupsMissing);
    }

    /// <summary>
    /// D-387: the security groups under the domain's Include scopes that find groups (deepest first), less those under an
    /// Exclude scope; each becomes or updates an Access Group. Then the groups those scopes found before and not now are
    /// flagged. Returns how many groups were found, how many of them made a new Access Group, and how many are missing.
    /// </summary>
    private async Task<(int Found, int Created, int Missing)> FindGroupsAsync(IAdDirectorySession session, string domainName,
        IReadOnlyList<AdDiscoveryScope> scopes, IReadOnlyList<AdDiscoveryScope> excludes, CancellationToken cancellationToken)
    {
        if (scopes.Count == 0) return (0, 0, 0);
        var startedAt = DateTime.UtcNow;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var created = 0;
        foreach (var scope in scopes)
        {
            await foreach (var page in session.FindGroupsUnderAsync(scope.DistinguishedName, scope.IncludeSubtree, cancellationToken))
            {
                foreach (var group in page)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!group.IsSecurityGroup) continue;
                    if (excludes.Any(e => DistinguishedNames.IsUnder(group.DistinguishedName, e.DistinguishedName))) continue;
                    if (!seen.Add(group.SamAccountName)) continue;
                    if (await accessGroupRepository.MatchOrCreateFromDirectoryAsync(group, domainName, scope, DateTime.UtcNow)) created++;
                }
            }
        }
        var missing = await accessGroupRepository.FlagMissingFromDirectoryAsync(scopes.Select(s => s.AdDiscoveryScopeKey).ToList(), startedAt);
        return (seen.Count, created, missing);
    }

    /// <summary>
    /// D-386: the enabled computers under the domain's Include scopes that find computers (deepest first, so a computer
    /// under nested scopes takes the most specific one's base score), less those under an Exclude scope; each becomes
    /// or updates a Target. Returns how many computers were found, and how many of them made a new Target.
    /// </summary>
    private async Task<(int Found, int Created)> FindComputersAsync(IAdDirectorySession session, IReadOnlyList<AdDiscoveryScope> scopes,
        IReadOnlyList<AdDiscoveryScope> excludes, IReadOnlyDictionary<string, int> targetTypes, CancellationToken cancellationToken)
    {
        if (scopes.Count == 0) return (0, 0);
        var otherType = targetTypes["Other"];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var created = 0;
        foreach (var scope in scopes)
        {
            await foreach (var page in session.FindComputersUnderAsync(scope.DistinguishedName, scope.IncludeSubtree, cancellationToken))
            {
                foreach (var computer in page)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!computer.IsEnabled) continue;
                    if (excludes.Any(e => DistinguishedNames.IsUnder(computer.DistinguishedName, e.DistinguishedName))) continue;
                    if (!seen.Add(computer.SamAccountName)) continue;

                    var result = await targetMatchingService.MatchOrCreateFromDirectoryAsync(
                        targetTypes[TargetTypeOf(computer.OperatingSystem)], otherType,
                        string.IsNullOrWhiteSpace(computer.DnsHostName) ? computer.Hostname : computer.DnsHostName.Trim(),
                        scope.BaseRiskScore, string.IsNullOrWhiteSpace(computer.OperatingSystem) ? null : computer.OperatingSystem.Trim(),
                        TargetDiscoverySource, TargetIdentifiers(computer));
                    if (result.Outcome == TargetMatchOutcome.Created) created++;
                }
            }
        }
        return (seen.Count, created);
    }

    /// <summary>D-386: Server when the operating system says so, Desktop for any other, Other when AD doesn't say.</summary>
    /// <summary>
    /// D-406 (the user, 2026-12-18): an account found under a discovery scope scores the higher of its Access Groups' score
    /// and the scope's base score. Being in both never raises it above either (D-385 had scored the base as one more value in the set).
    /// </summary>
    public static int CombineScopeScore(int groupScore, int? scopeBaseRiskScore) =>
        scopeBaseRiskScore is { } baseScore ? Math.Max(groupScore, baseScore) : groupScore;

    public static string TargetTypeOf(string? operatingSystem) =>
        string.IsNullOrWhiteSpace(operatingSystem) ? "Other"
        : operatingSystem.Contains("Server", StringComparison.OrdinalIgnoreCase) ? "Server"
        : "Desktop";

    /// <summary>D-386: ADGuid, ADSid, FQDN (dNSHostName) and Hostname, those AD has.</summary>
    public static IReadOnlyList<TargetMatchIdentifier> TargetIdentifiers(DirectoryComputer computer)
    {
        var identifiers = new List<TargetMatchIdentifier>();
        if (!string.IsNullOrWhiteSpace(computer.ObjectGuid)) identifiers.Add(new("ADGuid", computer.ObjectGuid));
        if (!string.IsNullOrWhiteSpace(computer.ObjectSid)) identifiers.Add(new("ADSid", computer.ObjectSid));
        if (!string.IsNullOrWhiteSpace(computer.DnsHostName)) identifiers.Add(new("FQDN", computer.DnsHostName.Trim()));
        if (!string.IsNullOrWhiteSpace(computer.Hostname)) identifiers.Add(new("Hostname", computer.Hostname));
        return identifiers;
    }

    /// <summary>
    /// D-233/D-385: what the owner lookups need from the discovered accounts, collected as they are read: the names a
    /// Secondary/Admin name rule leaves after stripping (not for an account its scope makes Service), and the employee IDs.
    /// </summary>
    private sealed class OwnerLookupInputs(AccountClassificationSettings settings, IReadOnlyList<AccountClassificationRule> ownerNameRules)
    {
        public HashSet<string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> EmployeeIds { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Add(DirectoryUser user, string? scopeClass)
        {
            if (!settings.IsEnabled) return;
            if (scopeClass != AccountClasses.Service)
            {
                foreach (var rule in ownerNameRules)
                {
                    var name = AccountClassifier.OwnerFromName(rule, user.SamAccountName);
                    if (name is not null) Names.Add(name);
                }
            }
            if (settings.OwnerByEmployeeId)
            {
                var id = settings.EmployeeIdAttribute == "employeeNumber" ? user.EmployeeNumber : user.EmployeeId;
                if (!string.IsNullOrWhiteSpace(id)) EmployeeIds.Add(id.Trim());
            }
        }
    }

    /// <summary>
    /// D-233: the accounts outside the discovered set that could be an owner -- the names a Secondary/Admin
    /// name rule leaves after stripping, and (owner by employee ID on) every account sharing a discovered
    /// account's employee ID. Each list of values is capped at MaxOwnerLookupValuesPerDomain.
    /// </summary>
    private List<DirectoryUser> ReadOwnerLookups(
        string domainName,
        IAdDirectorySession session,
        AccountClassificationSettings settings,
        OwnerLookupInputs inputs,
        HashSet<string> discoveredNames)
    {
        var found = new List<DirectoryUser>();

        var names = inputs.Names
            .Where(n => !discoveredNames.Contains(n))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (names.Count > 0)
        {
            found.AddRange(session.FindUsers("sAMAccountName", Cap(names, "owner names", domainName)));
        }

        if (settings.OwnerByEmployeeId && inputs.EmployeeIds.Count > 0)
        {
            var byNumber = settings.EmployeeIdAttribute == "employeeNumber";
            var ids = inputs.EmployeeIds.Order(StringComparer.OrdinalIgnoreCase).ToList();
            found.AddRange(session.FindUsers(byNumber ? "employeeNumber" : "employeeID", Cap(ids, "employee IDs", domainName)));
        }

        return found.Where(u => !discoveredNames.Contains(u.SamAccountName)).ToList();
    }

    private List<string> Cap(List<string> values, string what, string domainName)
    {
        if (values.Count <= MaxOwnerLookupValuesPerDomain) return values;
        logger.LogWarning("Account classification: {Count} {What} to look up in '{DomainName}'; only the first {Max} were read this run.",
            values.Count, what, domainName, MaxOwnerLookupValuesPerDomain);
        return values.Take(MaxOwnerLookupValuesPerDomain).ToList();
    }

    private async Task ScoreAndStoreAsync(string domainName, DirectoryUser user, IReadOnlyList<int> matchedAccessGroupKeys, bool attributesRead,
        string foundBy, AdDiscoveryScope? scope)
    {
        var possibleExistingAccountKey = await discoveredAccountRepository.FindPossibleExistingAccountKeyAsync(domainName, user.SamAccountName);

        var candidate = new DiscoveredAccountCandidate
        {
            DomainName = domainName,
            SamAccountName = user.SamAccountName,
            DistinguishedName = user.DistinguishedName,
            ObjectSid = user.ObjectSid,
            DisplayName = user.DisplayName,
            IsEnabled = user.IsEnabled,
            AttributesRead = attributesRead,
            UserPrincipalName = user.UserPrincipalName,
            EmployeeId = user.EmployeeId,
            EmployeeNumber = user.EmployeeNumber,
            DirectoryAttributes = AccountClassificationRepository.SerializeAttributes(user.Attributes),
            MatchedAccessGroupKeys = matchedAccessGroupKeys,
            PossibleExistingAccountKey = possibleExistingAccountKey,
            FoundBy = foundBy,
            ScopeKey = scope?.AdDiscoveryScopeKey,
            WhenCreated = user.WhenCreated
        };

        // D-406: the higher of the Access Groups' score and the scope's base score.
        var groupScore = matchedAccessGroupKeys.Count > 0 ? await discoveredAccountRepository.CalculateRiskScoreAsync(matchedAccessGroupKeys) : 0;
        var score = CombineScopeScore(groupScore, scope?.BaseRiskScore);
        var discoveredAccountKey = await discoveredAccountRepository.UpsertCandidateAsync(candidate, score);
        await discoveredAccountRepository.ReplaceAccessGroupMappingsAsync(discoveredAccountKey, matchedAccessGroupKeys);
    }
}

/// <summary>
/// D-317: what one AD Account Discovery run did. <see cref="SkippedReason"/> is set when there was nothing to do (no
/// enabled domain, no inventoried Access Group); <see cref="Problems"/> names each domain that failed.
/// </summary>
public sealed record AdDiscoveryRunSummary(int DomainCount, int DomainsRead, int AccountsFound, IReadOnlyList<string> Problems, string? SkippedReason)
{
    /// <summary>D-386: computers found under scopes, over all domains read, and the new Targets among them.</summary>
    public int TargetsFound { get; init; }
    public int TargetsCreated { get; init; }

    /// <summary>D-387: security groups found under scopes, the new Access Groups among them, and the groups a scope no longer finds.</summary>
    public int GroupsFound { get; init; }
    public int GroupsCreated { get; init; }
    public int GroupsMissing { get; init; }

    public static AdDiscoveryRunSummary Skip(string reason) => new(0, 0, 0, [], reason);

    public string Status => SkippedReason is not null ? "Skipped"
        : Problems.Count == 0 ? "Succeeded"
        : DomainsRead > 0 ? "Partial"
        : "Failed";
}
