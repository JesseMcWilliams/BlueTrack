using System.DirectoryServices;
using System.DirectoryServices.AccountManagement;
using System.Security.Principal;
using System.Text;
using BlueTrack.Api.AdDiscovery;
using BlueTrack.Api.Data;
using BlueTrack.Api.Ldap;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Owners;

/// <summary>D-436: a person as the directory has them now (not yet stored).</summary>
public sealed record DirectoryPersonFound(string DomainName, string SamAccountName, string ObjectSid,
    string? UserPrincipalName, string? Email, string? DisplayName, bool IsEnabled);

/// <summary>
/// D-436: what a directory search found, and the domains that couldn't be read. A caller that draws a
/// conclusion from a person's absence (not found, or a unique match) must check <see cref="FailedDomains"/>.
/// </summary>
public sealed record PeopleSearchResult(IReadOnlyList<DirectoryPersonFound> People, IReadOnlyList<string> FailedDomains, int DomainCount)
{
    public static readonly PeopleSearchResult Empty = new([], [], 0);
}

/// <summary>
/// D-436: looks people up in the directory for owners: the AD domains with Use for integration on
/// (LdapConfigRepository.GetEnabledAsync), one after another. Behind an interface so tests use a fake.
/// </summary>
public interface IPeopleDirectory
{
    /// <summary>The picker: people whose display name, sAMAccountName, UPN or email starts with <paramref name="text"/>; at most <paramref name="max"/>.</summary>
    Task<PeopleSearchResult> SearchAsync(string text, int max, CancellationToken cancellationToken = default);

    /// <summary>
    /// The people whose <paramref name="attribute"/> (one of <see cref="LdapPeopleDirectory.ExactAttributes"/>) equals
    /// one of <paramref name="values"/>; only in <paramref name="domainName"/> when given.
    /// </summary>
    Task<PeopleSearchResult> FindExactAsync(string attribute, IReadOnlyCollection<string> values, string? domainName = null, CancellationToken cancellationToken = default);
}

public sealed class LdapPeopleDirectory(
    LdapConfigRepository ldapConfigs,
    LdapContextFactory contextFactory,
    ILogger<LdapPeopleDirectory> logger) : IPeopleDirectory
{
    /// <summary>The attributes FindExactAsync may compare.</summary>
    public static readonly IReadOnlySet<string> ExactAttributes =
        new HashSet<string>(["userPrincipalName", "mail", "sAMAccountName", "displayName"], StringComparer.Ordinal);

    private static readonly string[] Properties = ["sAMAccountName", "objectSid", "userPrincipalName", "mail", "displayName", "userAccountControl"];

    public async Task<PeopleSearchResult> SearchAsync(string text, int max, CancellationToken cancellationToken = default)
    {
        var prefix = AccountClassificationAttributes.EscapeFilterValue(text.Trim()) + "*";
        var filter = $"(&(objectCategory=person)(objectClass=user)(|(displayName={prefix})(sAMAccountName={prefix})(userPrincipalName={prefix})(mail={prefix})))";
        var result = await ForEachDomainAsync(null, (config, searcher) => Run(searcher, config.DomainName, [filter], max), cancellationToken);
        var people = result.People
            .OrderBy(p => p.DisplayName ?? p.SamAccountName, StringComparer.CurrentCultureIgnoreCase)
            .Take(max)
            .ToList();
        return result with { People = people };
    }

    public async Task<PeopleSearchResult> FindExactAsync(string attribute, IReadOnlyCollection<string> values, string? domainName = null,
        CancellationToken cancellationToken = default)
    {
        if (!ExactAttributes.Contains(attribute)) throw new ArgumentException($"'{attribute}' can't be searched on.", nameof(attribute));
        var distinct = values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (distinct.Count == 0) return PeopleSearchResult.Empty;

        // One (|(attr=v1)(attr=v2)...) filter per batch, as IAdDirectorySession.FindUsers does.
        var filters = distinct.Chunk(LdapAdDirectory.FindBatchSize).Select(batch =>
        {
            var filter = new StringBuilder("(&(objectCategory=person)(objectClass=user)(|");
            foreach (var value in batch) filter.Append('(').Append(attribute).Append('=').Append(AccountClassificationAttributes.EscapeFilterValue(value)).Append(')');
            return filter.Append("))").ToString();
        }).ToList();
        return await ForEachDomainAsync(domainName, (config, searcher) => Run(searcher, config.DomainName, filters, 0), cancellationToken);
    }

    /// <summary>Whether a "DOMAIN\sam" prefix names this domain: its DNS name, or that name's first label (the usual NetBIOS name).</summary>
    public static bool DomainMatches(string configuredDomain, string prefix) =>
        string.Equals(configuredDomain, prefix, StringComparison.OrdinalIgnoreCase)
        || configuredDomain.StartsWith(prefix + ".", StringComparison.OrdinalIgnoreCase);

    private async Task<PeopleSearchResult> ForEachDomainAsync(string? domainName,
        Func<LdapConfig, DirectorySearcher, IReadOnlyList<DirectoryPersonFound>> search, CancellationToken cancellationToken)
    {
        var configs = (await ldapConfigs.GetEnabledAsync())
            .Where(c => domainName is null || DomainMatches(c.DomainName, domainName))
            .ToList();
        var people = new List<DirectoryPersonFound>();
        var failed = new List<string>();
        foreach (var config in configs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var context = await contextFactory.TryCreateContextAsync(config);
                if (context is null)
                {
                    failed.Add(config.DomainName);
                    continue;
                }
                // The PrincipalSearcher's DirectorySearcher is bound as the context is (server, base, credential, SSL).
                using var queryFilter = new UserPrincipal(context);
                using var principalSearcher = new PrincipalSearcher(queryFilter);
                if (principalSearcher.GetUnderlyingSearcher() is not DirectorySearcher searcher)
                {
                    failed.Add(config.DomainName);
                    continue;
                }
                people.AddRange(search(config, searcher));
            }
            catch (Exception ex) when (ex is PrincipalException or DirectoryServicesCOMException or System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                logger.LogWarning(ex, "Couldn't search domain {Domain} for people.", config.DomainName);
                failed.Add(config.DomainName);
            }
        }
        return new PeopleSearchResult(people, failed, configs.Count);
    }

    private static List<DirectoryPersonFound> Run(DirectorySearcher searcher, string domainName, IReadOnlyList<string> filters, int sizeLimit)
    {
        searcher.PropertiesToLoad.Clear();
        foreach (var property in Properties) searcher.PropertiesToLoad.Add(property);
        searcher.PageSize = sizeLimit > 0 ? 0 : LdapAdDirectory.PageSize;
        searcher.SizeLimit = sizeLimit;

        var people = new List<DirectoryPersonFound>();
        foreach (var filter in filters)
        {
            searcher.Filter = filter;
            using var found = searcher.FindAll();
            foreach (SearchResult result in found)
            {
                if (ToPerson(result, domainName) is { } person) people.Add(person);
            }
        }
        return people;
    }

    private static DirectoryPersonFound? ToPerson(SearchResult result, string domainName)
    {
        string? First(string name) =>
            result.Properties.Contains(name) && result.Properties[name].Count > 0 ? Convert.ToString(result.Properties[name][0]) : null;

        var sam = First("sAMAccountName");
        if (string.IsNullOrWhiteSpace(sam)) return null;
        if (!result.Properties.Contains("objectSid") || result.Properties["objectSid"][0] is not byte[] sidBytes) return null;
        var sid = new SecurityIdentifier(sidBytes, 0).Value;
        // userAccountControl bit 0x2 is ACCOUNTDISABLE.
        var enabled = !int.TryParse(First("userAccountControl"), out var uac) || (uac & 0x2) == 0;
        return new DirectoryPersonFound(domainName, sam, sid, First("userPrincipalName"), First("mail"), First("displayName"), enabled);
    }
}
