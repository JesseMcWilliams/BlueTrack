using System.Text.RegularExpressions;
using Dapper;
using BlueTrack.Api.Data;

namespace BlueTrack.Api.AdDiscovery;

/// <summary>
/// D-385 (83_BlueTrack_AdDiscoveryScopes.sql): an OU AD Account Discovery searches for users (Include), or leaves out
/// of those searches (Exclude), in one LDAP domain. BaseRiskScore and AssignClass apply to the users an Include scope
/// finds; an Exclude scope only narrows the Include searches (group members are never dropped by it).
/// D-386 (84): an Include scope finds users, computers (which become Targets, with BaseRiskScore as a new Target's
/// risk score), or both; an Exclude scope leaves out both.
/// D-387 (85): or groups, which become Access Groups (BaseRiskScore as a new one's base risk score).
/// </summary>
public sealed class AdDiscoveryScope
{
    public int AdDiscoveryScopeKey { get; init; }
    public int LdapConfigKey { get; init; }
    public string? DomainName { get; init; }
    public required string DistinguishedName { get; init; }
    public bool IsExclude { get; init; }
    public bool IncludeSubtree { get; init; } = true;
    public bool IsEnabled { get; init; } = true;
    public int BaseRiskScore { get; init; }
    public string? AssignClass { get; init; }
    public bool FindUsers { get; init; } = true;
    public bool FindComputers { get; init; }
    public bool FindGroups { get; init; }
}

public sealed class SaveAdDiscoveryScopeRequest
{
    public int LdapConfigKey { get; init; }
    public string? DistinguishedName { get; init; }
    public bool IsExclude { get; init; }
    public bool IncludeSubtree { get; init; } = true;
    public bool IsEnabled { get; init; } = true;
    public int BaseRiskScore { get; init; }
    public string? AssignClass { get; init; }
    public bool FindUsers { get; init; } = true;
    public bool FindComputers { get; init; }
    public bool FindGroups { get; init; }
}

public static class AdDiscoveryScopes
{
    public const int MaxDistinguishedNameLength = 1000;

    /// <summary>A scope as entered, checked and cleaned (the directory check is separate): the error for a 400, or the scope.</summary>
    public static (string? Error, AdDiscoveryScope? Scope) Validate(SaveAdDiscoveryScopeRequest request)
    {
        var dn = string.IsNullOrWhiteSpace(request.DistinguishedName) ? null : DistinguishedNames.Normalize(request.DistinguishedName);
        if (dn is null) return ("Enter the OU's distinguished name, e.g. OU=ServiceAccounts,DC=corp,DC=example.", null);
        if (dn.Length > MaxDistinguishedNameLength) return ($"The distinguished name must be {MaxDistinguishedNameLength} characters or fewer.", null);
        if (!DistinguishedNames.LooksLikeDn(dn)) return ("That doesn't look like a distinguished name: it should be name=value pairs separated by commas, e.g. OU=ServiceAccounts,DC=corp,DC=example.", null);
        if (request.BaseRiskScore is < 0 or > 1000) return ("The base risk score must be from 0 to 1000.", null);
        if (!request.IsExclude && !request.FindUsers && !request.FindComputers && !request.FindGroups) return ("Choose what the OU is searched for: users, computers, groups, or more than one.", null);

        string? assignClass = null;
        if (!string.IsNullOrWhiteSpace(request.AssignClass))
        {
            assignClass = AccountClasses.Canonical(AccountClasses.RuleClasses, request.AssignClass);
            if (assignClass is null) return ($"The class to assign must be one of: {string.Join(", ", AccountClasses.RuleClasses)}, or none.", null);
        }

        return (null, new AdDiscoveryScope
        {
            LdapConfigKey = request.LdapConfigKey,
            DistinguishedName = dn,
            IsExclude = request.IsExclude,
            IncludeSubtree = request.IncludeSubtree,
            IsEnabled = request.IsEnabled,
            // An Exclude scope finds nothing, so a score or class on it would mean nothing.
            BaseRiskScore = request.IsExclude ? 0 : request.BaseRiskScore,
            AssignClass = request.IsExclude ? null : assignClass,
            // An Exclude scope leaves out everything it holds.
            FindUsers = request.IsExclude || request.FindUsers,
            FindComputers = request.IsExclude || request.FindComputers,
            FindGroups = request.IsExclude || request.FindGroups
        });
    }

    /// <summary>D-386/D-387: what an Include scope finds, in English, e.g. <c>users and computers</c>.</summary>
    public static string Finds(AdDiscoveryScope scope)
    {
        var kinds = new List<string>();
        if (scope.FindUsers) kinds.Add("users");
        if (scope.FindComputers) kinds.Add("computers");
        if (scope.FindGroups) kinds.Add("groups");
        return kinds.Count <= 1 ? kinds.FirstOrDefault() ?? "nothing" : $"{string.Join(", ", kinds.Take(kinds.Count - 1))} and {kinds[^1]}";
    }

    /// <summary>English summary for audit details, e.g. <c>Include OU=Svc,DC=corp (users, subtree, base risk 600, class Service)</c>.</summary>
    public static string Describe(AdDiscoveryScope scope)
    {
        var parts = new List<string>();
        if (!scope.IsExclude)
        {
            parts.Add(Finds(scope));
        }
        parts.Add(scope.IncludeSubtree ? "subtree" : "this OU only");
        if (!scope.IsExclude)
        {
            parts.Add($"base risk {scope.BaseRiskScore}");
            if (scope.AssignClass is not null) parts.Add($"class {scope.AssignClass}");
        }
        if (!scope.IsEnabled) parts.Add("disabled");
        return $"{(scope.IsExclude ? "Exclude" : "Include")} {scope.DistinguishedName} ({string.Join(", ", parts)})";
    }
}

/// <summary>D-385: comparing distinguished names the way AD does for this purpose: case ignored, spaces around commas ignored.</summary>
public static class DistinguishedNames
{
    private static readonly Regex CommaSpaces = new(@"\s*,\s*", RegexOptions.CultureInvariant);
    private static readonly Regex Rdn = new(@"^[A-Za-z][A-Za-z0-9-]*=.+$", RegexOptions.CultureInvariant);

    public static string Normalize(string dn) => CommaSpaces.Replace(dn.Trim(), ",");

    /// <summary>Every comma-separated part is name=value. Escaped commas (\,) are kept inside their part.</summary>
    public static bool LooksLikeDn(string dn) =>
        Regex.Split(dn, @"(?<!\\),").All(part => Rdn.IsMatch(part.Trim()));

    /// <summary>True when <paramref name="dn"/> is <paramref name="container"/> or anywhere below it.</summary>
    public static bool IsUnder(string? dn, string container)
    {
        if (string.IsNullOrWhiteSpace(dn)) return false;
        var d = Normalize(dn);
        var c = Normalize(container);
        return d.Equals(c, StringComparison.OrdinalIgnoreCase) || d.EndsWith("," + c, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>D-385: web.ad_discovery_scope.</summary>
public sealed class AdDiscoveryScopeRepository(IDbConnectionFactory connectionFactory)
{
    private const string SelectSql = """
        SELECT s.AdDiscoveryScopeKey, s.LdapConfigKey, l.DomainName, s.DistinguishedName, s.IsExclude, s.IncludeSubtree,
               s.IsEnabled, s.BaseRiskScore, s.AssignClass, s.FindUsers, s.FindComputers, s.FindGroups
        FROM web.ad_discovery_scope s
        JOIN web.ldap_config l ON l.LdapConfigKey = s.LdapConfigKey
        """;

    public async Task<IReadOnlyList<AdDiscoveryScope>> GetAllAsync()
    {
        using var connection = connectionFactory.Create();
        return (await connection.QueryAsync<AdDiscoveryScope>($"{SelectSql} ORDER BY l.DomainName, s.IsExclude, s.DistinguishedName")).AsList();
    }

    public async Task<IReadOnlyList<AdDiscoveryScope>> GetEnabledForDomainAsync(int ldapConfigKey)
    {
        using var connection = connectionFactory.Create();
        return (await connection.QueryAsync<AdDiscoveryScope>(
            $"{SelectSql} WHERE s.LdapConfigKey = @ldapConfigKey AND s.IsEnabled = 1", new { ldapConfigKey })).AsList();
    }

    public async Task<AdDiscoveryScope?> GetAsync(int scopeKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<AdDiscoveryScope>($"{SelectSql} WHERE s.AdDiscoveryScopeKey = @scopeKey", new { scopeKey });
    }

    /// <summary>True when the domain already has a scope for this OU (other than <paramref name="exceptScopeKey"/>).</summary>
    public async Task<bool> ExistsAsync(int ldapConfigKey, string distinguishedName, int? exceptScopeKey = null)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<bool>("""
            SELECT CASE WHEN EXISTS (
                SELECT 1 FROM web.ad_discovery_scope
                WHERE LdapConfigKey = @ldapConfigKey AND DistinguishedName = @distinguishedName
                  AND (@exceptScopeKey IS NULL OR AdDiscoveryScopeKey <> @exceptScopeKey)) THEN 1 ELSE 0 END
            """, new { ldapConfigKey, distinguishedName, exceptScopeKey });
    }

    public async Task<int> CreateAsync(AdDiscoveryScope scope, int? userKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<int>("""
            INSERT INTO web.ad_discovery_scope (LdapConfigKey, DistinguishedName, IsExclude, IncludeSubtree, IsEnabled, BaseRiskScore, AssignClass,
                                                FindUsers, FindComputers, FindGroups, CreatedBy)
            OUTPUT inserted.AdDiscoveryScopeKey
            VALUES (@LdapConfigKey, @DistinguishedName, @IsExclude, @IncludeSubtree, @IsEnabled, @BaseRiskScore, @AssignClass,
                    @FindUsers, @FindComputers, @FindGroups, @userKey)
            """, new { scope.LdapConfigKey, scope.DistinguishedName, scope.IsExclude, scope.IncludeSubtree, scope.IsEnabled, scope.BaseRiskScore, scope.AssignClass,
                   scope.FindUsers, scope.FindComputers, scope.FindGroups, userKey });
    }

    /// <summary>The domain of a scope doesn't change; delete it and add another instead.</summary>
    public async Task<bool> UpdateAsync(int scopeKey, AdDiscoveryScope scope, int userKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.ExecuteAsync("""
            UPDATE web.ad_discovery_scope
            SET DistinguishedName = @DistinguishedName, IsExclude = @IsExclude, IncludeSubtree = @IncludeSubtree, IsEnabled = @IsEnabled,
                BaseRiskScore = @BaseRiskScore, AssignClass = @AssignClass, FindUsers = @FindUsers, FindComputers = @FindComputers, FindGroups = @FindGroups,
                ModifiedBy = @userKey, ModifiedDate = SYSUTCDATETIME()
            WHERE AdDiscoveryScopeKey = @scopeKey
            """, new { scopeKey, scope.DistinguishedName, scope.IsExclude, scope.IncludeSubtree, scope.IsEnabled, scope.BaseRiskScore, scope.AssignClass,
                   scope.FindUsers, scope.FindComputers, scope.FindGroups, userKey }) > 0;
    }

    /// <summary>Accounts it found keep their rows (ScopeKey becomes NULL; the next run sets FoundBy again).</summary>
    public async Task<bool> DeleteAsync(int scopeKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.ExecuteAsync("DELETE FROM web.ad_discovery_scope WHERE AdDiscoveryScopeKey = @scopeKey", new { scopeKey }) > 0;
    }
}
