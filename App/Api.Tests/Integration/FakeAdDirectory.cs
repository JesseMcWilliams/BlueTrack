using System.Runtime.CompilerServices;
using BlueTrack.Api.AdDiscovery;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Tests.Integration;

/// <summary>
/// D-214/D-233: an IAdDirectory with no domain behind it. Each domain has groups (group identifier to its user
/// members) and, optionally, more users that are in no inventoried group (owners that aren't discovered, D-385: and
/// users only an OU search finds). FindUsers searches every user of the domain, like an LDAP search would, and records
/// each call. D-385: FindUsersUnderAsync finds the domain's users by their DistinguishedName, in pages of
/// <see cref="PageSize"/>, and records each OU it was asked for; a container exists when a user is in or under it, or
/// it is named in <paramref name="otherContainers"/>. D-386: FindComputersUnderAsync finds <see cref="ComputersByDomain"/>
/// the same way, and records each OU in <see cref="ComputerOuSearches"/>; D-387: FindGroupsUnderAsync, <see cref="GroupsByDomain"/>.
/// </summary>
public sealed class FakeAdDirectory(
    Dictionary<string, Dictionary<string, DirectoryUser[]>> groupsByDomain,
    Dictionary<string, DirectoryUser[]>? otherUsersByDomain = null,
    string? failingDomain = null,
    IReadOnlyCollection<string>? otherContainers = null) : IAdDirectory
{
    public List<(string Domain, string Attribute, int ValueCount)> FindCalls { get; } = [];
    public List<(string Domain, string DistinguishedName, bool IncludeSubtree)> OuSearches { get; } = [];
    public int PageSize { get; init; } = 2;
    public Dictionary<string, DirectoryComputer[]> ComputersByDomain { get; init; } = [];
    public List<(string Domain, string DistinguishedName, bool IncludeSubtree)> ComputerOuSearches { get; } = [];
    public Dictionary<string, DirectoryGroup[]> GroupsByDomain { get; init; } = [];

    public Task<IAdDirectorySession?> OpenAsync(LdapConfig config)
    {
        if (config.DomainName == failingDomain) throw new InvalidOperationException("Domain controller unreachable (test).");
        if (!groupsByDomain.TryGetValue(config.DomainName, out var groups)) return Task.FromResult<IAdDirectorySession?>(null);
        var others = otherUsersByDomain?.GetValueOrDefault(config.DomainName) ?? [];
        return Task.FromResult<IAdDirectorySession?>(new Session(this, config.DomainName, groups, others));
    }

    public Task<string?> CheckContainerAsync(LdapConfig config, string distinguishedName)
    {
        if (!groupsByDomain.TryGetValue(config.DomainName, out var groups)) return Task.FromResult<string?>("The domain can't be read.");
        var exists = (otherContainers ?? []).Any(c => string.Equals(DistinguishedNames.Normalize(c), DistinguishedNames.Normalize(distinguishedName), StringComparison.OrdinalIgnoreCase))
            || AllUsers(groups, otherUsersByDomain?.GetValueOrDefault(config.DomainName) ?? []).Any(u => DistinguishedNames.IsUnder(u.DistinguishedName, distinguishedName))
            || ComputersByDomain.GetValueOrDefault(config.DomainName, []).Any(c => DistinguishedNames.IsUnder(c.DistinguishedName, distinguishedName));
        return Task.FromResult(exists ? null : "There is no such object on the server.");
    }

    private static IEnumerable<DirectoryUser> AllUsers(Dictionary<string, DirectoryUser[]> groups, DirectoryUser[] others) =>
        groups.Values.SelectMany(g => g).Concat(others)
            .GroupBy(u => u.SamAccountName, StringComparer.OrdinalIgnoreCase).Select(g => g.First());

    private sealed class Session(FakeAdDirectory owner, string domain, Dictionary<string, DirectoryUser[]> groups, DirectoryUser[] others) : IAdDirectorySession
    {
        // D-333: a user's NestedPath comes back only when asked for, as from the real directory.
        public IReadOnlyList<DirectoryUser>? GetUserMembers(string groupIdentifier, bool withNestedPath = false) =>
            groups.GetValueOrDefault(groupIdentifier)?.Select(u => new DirectoryUser(u.SamAccountName, u.DistinguishedName, u.ObjectSid, u.DisplayName, u.IsEnabled)
            { NestedPath = withNestedPath ? u.NestedPath : null }).ToList();

        public IReadOnlyList<DirectoryUser> FindUsers(string attributeName, IReadOnlyCollection<string> values)
        {
            owner.FindCalls.Add((domain, attributeName, values.Count));
            var wanted = new HashSet<string>(values, StringComparer.OrdinalIgnoreCase);
            return AllUsers(groups, others)
                .Where(u => attributeName switch
                {
                    "sAMAccountName" => wanted.Contains(u.SamAccountName),
                    "employeeID" => u.EmployeeId is not null && wanted.Contains(u.EmployeeId),
                    "employeeNumber" => u.EmployeeNumber is not null && wanted.Contains(u.EmployeeNumber),
                    _ => throw new ArgumentException(attributeName)
                })
                .ToList();
        }

        public async IAsyncEnumerable<IReadOnlyList<DirectoryUser>> FindUsersUnderAsync(string distinguishedName, bool includeSubtree,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            owner.OuSearches.Add((domain, distinguishedName, includeSubtree));
            var found = AllUsers(groups, others).Where(u => IsFound(u.DistinguishedName, distinguishedName, includeSubtree)).ToList();
            foreach (var page in found.Chunk(owner.PageSize))
            {
                await Task.Yield();
                yield return page;
            }
        }

        public async IAsyncEnumerable<IReadOnlyList<DirectoryComputer>> FindComputersUnderAsync(string distinguishedName, bool includeSubtree,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            owner.ComputerOuSearches.Add((domain, distinguishedName, includeSubtree));
            var found = owner.ComputersByDomain.GetValueOrDefault(domain, []).Where(c => IsFound(c.DistinguishedName, distinguishedName, includeSubtree)).ToList();
            foreach (var page in found.Chunk(owner.PageSize))
            {
                await Task.Yield();
                yield return page;
            }
        }

        public async IAsyncEnumerable<IReadOnlyList<DirectoryGroup>> FindGroupsUnderAsync(string distinguishedName, bool includeSubtree,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var found = owner.GroupsByDomain.GetValueOrDefault(domain, []).Where(g => IsFound(g.DistinguishedName, distinguishedName, includeSubtree)).ToList();
            foreach (var page in found.Chunk(owner.PageSize))
            {
                await Task.Yield();
                yield return page;
            }
        }

        private static bool IsFound(string? dn, string container, bool includeSubtree) =>
            dn is not null && (includeSubtree
                ? DistinguishedNames.IsUnder(dn, container) && !DistinguishedNames.Normalize(dn).Equals(DistinguishedNames.Normalize(container), StringComparison.OrdinalIgnoreCase)
                : string.Equals(Parent(dn), DistinguishedNames.Normalize(container), StringComparison.OrdinalIgnoreCase));

        private static string Parent(string dn)
        {
            var normalized = DistinguishedNames.Normalize(dn);
            var comma = normalized.IndexOf(',');
            return comma < 0 ? "" : normalized[(comma + 1)..];
        }

        public void Dispose() { }
    }
}
