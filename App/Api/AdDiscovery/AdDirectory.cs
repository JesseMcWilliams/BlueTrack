using System.DirectoryServices;
using System.DirectoryServices.AccountManagement;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Text;
using BlueTrack.Api.Ldap;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.AdDiscovery;

/// <summary>
/// An AD user found as a member of an inventoried group, with what AD Account Discovery stores about it.
/// D-233: the init-only properties are filled only by IAdDirectorySession.FindUsers (account classification
/// reads them); group membership alone leaves them null.
/// </summary>
public sealed record DirectoryUser(string SamAccountName, string? DistinguishedName, string? ObjectSid, string? DisplayName, bool IsEnabled)
{
    public string? UserPrincipalName { get; init; }
    public string? EmployeeId { get; init; }
    public string? EmployeeNumber { get; init; }

    /// <summary>D-385: when the AD account was created (whenCreated, UTC); filled where the attributes are read.</summary>
    public DateTime? WhenCreated { get; init; }

    /// <summary>The allow-listed attributes (AccountClassificationAttributes.Allowed) that have a value, keyed by their LDAP name.</summary>
    public IReadOnlyDictionary<string, string>? Attributes { get; init; }

    /// <summary>
    /// D-333: the nested groups between the group read and this user, outermost first, joined with " > " (the shortest
    /// such path); null for a direct member, or when GetUserMembers wasn't asked for paths or couldn't work one out.
    /// </summary>
    public string? NestedPath { get; init; }
}

/// <summary>
/// D-386: an AD computer found under a discovery scope. <see cref="ObjectGuid"/> is the GUID in its "D" form, lowercase;
/// <see cref="SamAccountName"/> keeps its trailing '$' (<see cref="Hostname"/> drops it).
/// </summary>
public sealed record DirectoryComputer(string SamAccountName, string? DistinguishedName, string? ObjectGuid, string? ObjectSid,
    string? DnsHostName, string? OperatingSystem, bool IsEnabled)
{
    public string Hostname => SamAccountName.TrimEnd('$');
}

/// <summary>
/// D-387: an AD group found under a discovery scope. <see cref="IsSecurityGroup"/> is groupType's security bit
/// (0x80000000); a distribution group grants no access.
/// </summary>
public sealed record DirectoryGroup(string SamAccountName, string? DistinguishedName, string? ObjectSid, string? Description, bool IsSecurityGroup);

/// <summary>
/// D-214: the directory AdAccountDiscoveryService reads, one domain at a
/// time -- behind an interface so its multi-domain handling can be tested
/// with a fake (only one real domain exists to test against).
/// </summary>
public interface IAdDirectory
{
    /// <summary>A session against one configured domain; null when the config isn't usable (disabled, or no way to bind).</summary>
    Task<IAdDirectorySession?> OpenAsync(LdapConfig config);

    /// <summary>
    /// D-385: whether <paramref name="distinguishedName"/> exists in the domain and can be read with its bind: null when it
    /// can, otherwise the reason (the directory's own message where there is one). Never throws for a directory error.
    /// </summary>
    Task<string?> CheckContainerAsync(LdapConfig config, string distinguishedName);
}

public interface IAdDirectorySession : IDisposable
{
    /// <summary>
    /// The group's user members, nested groups included; null when this domain has no such group. With
    /// <paramref name="withNestedPath"/> (D-333), each user's NestedPath names the groups in between.
    /// </summary>
    IReadOnlyList<DirectoryUser>? GetUserMembers(string groupIdentifier, bool withNestedPath = false);

    /// <summary>
    /// D-233: the users whose <paramref name="attributeName"/> (sAMAccountName, employeeID or employeeNumber)
    /// equals one of <paramref name="values"/>, with UserPrincipalName, EmployeeId, EmployeeNumber and the
    /// allow-listed attributes filled. Batched by the implementation; the caller caps how many values it asks for.
    /// </summary>
    IReadOnlyList<DirectoryUser> FindUsers(string attributeName, IReadOnlyCollection<string> values);

    /// <summary>
    /// D-385: the users under <paramref name="distinguishedName"/> (its whole subtree, or only its direct children), read
    /// with a paged search and handed back a page at a time (at most <see cref="LdapAdDirectory.PageSize"/> each), so a
    /// large OU is never held whole. Each user has the same attributes FindUsers fills, plus WhenCreated.
    /// </summary>
    IAsyncEnumerable<IReadOnlyList<DirectoryUser>> FindUsersUnderAsync(string distinguishedName, bool includeSubtree, CancellationToken cancellationToken = default);

    /// <summary>D-386: the computers under <paramref name="distinguishedName"/>, read and handed back like FindUsersUnderAsync.</summary>
    IAsyncEnumerable<IReadOnlyList<DirectoryComputer>> FindComputersUnderAsync(string distinguishedName, bool includeSubtree, CancellationToken cancellationToken = default);

    /// <summary>D-387: the groups under <paramref name="distinguishedName"/>, read and handed back like FindUsersUnderAsync.</summary>
    IAsyncEnumerable<IReadOnlyList<DirectoryGroup>> FindGroupsUnderAsync(string distinguishedName, bool includeSubtree, CancellationToken cancellationToken = default);
}

/// <summary>The real directory: System.DirectoryServices.AccountManagement through LdapContextFactory.</summary>
public sealed class LdapAdDirectory(LdapContextFactory contextFactory) : IAdDirectory
{
    /// <summary>Values per LDAP query in FindUsers: one (|(attr=v1)(attr=v2)...) filter each.</summary>
    public const int FindBatchSize = 50;

    /// <summary>D-385: the LDAP page size of the searches, and the most users FindUsersUnderAsync hands back at once.</summary>
    public const int PageSize = 500;

    private const string UserFilter = "(&(objectCategory=person)(objectClass=user))";

    /// <summary>D-386.</summary>
    private const string ComputerFilter = "(objectCategory=computer)";
    private static readonly string[] ComputerProperties =
        ["sAMAccountName", "distinguishedName", "objectGUID", "objectSid", "dNSHostName", "operatingSystem", "userAccountControl"];

    /// <summary>D-387.</summary>
    private const string GroupFilter = "(objectCategory=group)";
    private static readonly string[] GroupProperties = ["sAMAccountName", "distinguishedName", "objectSid", "groupType", "description"];

    public async Task<IAdDirectorySession?> OpenAsync(LdapConfig config)
    {
        var context = await contextFactory.TryCreateContextAsync(config);
        return context is null ? null : new Session(contextFactory, config, context);
    }

    public async Task<string?> CheckContainerAsync(LdapConfig config, string distinguishedName)
    {
        try
        {
            using var context = await contextFactory.TryCreateContextAsync(config, distinguishedName);
            if (context is null) return "The domain is disabled on Credentials & LDAP, or has no bind account, so it can't be read.";
            using var queryFilter = new UserPrincipal(context);
            using var principalSearcher = new PrincipalSearcher(queryFilter);
            if (principalSearcher.GetUnderlyingSearcher() is not DirectorySearcher searcher) return "The directory search couldn't be set up.";
            searcher.SearchScope = SearchScope.Base;
            searcher.Filter = "(objectClass=*)";
            searcher.PropertiesToLoad.Clear();
            searcher.PropertiesToLoad.Add("distinguishedName");
            return searcher.FindOne() is null ? "No such OU was found." : null;
        }
        catch (Exception ex) when (ex is PrincipalException or DirectoryServicesCOMException or System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            return ex.Message;
        }
    }

    private sealed class Session(LdapContextFactory contextFactory, LdapConfig config, PrincipalContext context) : IAdDirectorySession
    {
        public IReadOnlyList<DirectoryUser>? GetUserMembers(string groupIdentifier, bool withNestedPath = false)
        {
            // Expected to miss for most groups in a multi-domain setup (a group
            // only exists in the domain it was created in), and for any
            // GroupIdentifier that isn't a real SID/name in this domain
            // (dim_access_group.GroupIdentifier is free text).
            using var group = LdapGroupMemberResolver.FindGroup(context, groupIdentifier);
            if (group is null) return null;

            var users = new List<DirectoryUser>();
            foreach (var member in group.GetMembers(recursive: true))
            {
                using (member)
                {
                    if (member is UserPrincipal user && !string.IsNullOrWhiteSpace(user.SamAccountName))
                    {
                        users.Add(new DirectoryUser(user.SamAccountName, user.DistinguishedName, user.Sid?.Value, user.DisplayName, user.Enabled ?? true));
                    }
                }
            }
            if (!withNestedPath) return users;

            // D-333: the flattened list above stays the source of who is a member (it also covers primary-group
            // members); a second, level-by-level walk only names the groups in between. Best effort: if the walk
            // fails, the users are returned without paths.
            var paths = NestedPathsBySid(group);
            return paths is null
                ? users
                : users.Select(u => u.ObjectSid is not null && paths.TryGetValue(u.ObjectSid, out var path) && path.Count > 0
                    ? u with { NestedPath = string.Join(NestedGroupPaths.Separator, path) }
                    : u).ToList();
        }

        private static Dictionary<string, IReadOnlyList<string>>? NestedPathsBySid(GroupPrincipal root)
        {
            var opened = new List<Principal>();
            try
            {
                (List<string> Users, List<(string Key, string Name, GroupPrincipal Group)> Groups) Direct(GroupPrincipal g)
                {
                    var users = new List<string>();
                    var groups = new List<(string, string, GroupPrincipal)>();
                    foreach (var member in g.GetMembers(recursive: false))
                    {
                        if (member is GroupPrincipal nested && nested.Sid is not null)
                        {
                            opened.Add(nested);
                            groups.Add((nested.Sid.Value, nested.Name ?? nested.SamAccountName ?? nested.Sid.Value, nested));
                            continue;
                        }
                        using (member)
                        {
                            if (member is UserPrincipal u && u.Sid is not null) users.Add(u.Sid.Value);
                        }
                    }
                    return (users, groups);
                }
                return NestedGroupPaths.Shortest(root, root.Sid?.Value ?? root.DistinguishedName ?? "", Direct);
            }
            catch (Exception ex) when (ex is PrincipalException or DirectoryServicesCOMException or System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                return null;
            }
            finally
            {
                foreach (var p in opened) p.Dispose();
            }
        }

        public IReadOnlyList<DirectoryUser> FindUsers(string attributeName, IReadOnlyCollection<string> values)
        {
            if (!AccountClassificationAttributes.LookupAttributes.Contains(attributeName))
            {
                throw new ArgumentException($"'{attributeName}' can't be searched on.", nameof(attributeName));
            }

            var results = new List<DirectoryUser>();
            var distinct = values.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (distinct.Count == 0) return results;

            // The PrincipalSearcher's underlying DirectorySearcher is bound the
            // same way as the context (server, search base, credentials, SSL),
            // so these searches need no second connection setup.
            using var queryFilter = new UserPrincipal(context);
            using var principalSearcher = new PrincipalSearcher(queryFilter);
            if (principalSearcher.GetUnderlyingSearcher() is not DirectorySearcher searcher) return results;

            searcher.PropertiesToLoad.Clear();
            foreach (var property in AccountClassificationAttributes.PropertiesToLoad) searcher.PropertiesToLoad.Add(property);
            searcher.PageSize = PageSize;
            searcher.SizeLimit = 0;

            foreach (var batch in distinct.Chunk(FindBatchSize))
            {
                var filter = new StringBuilder("(&(objectCategory=person)(objectClass=user)(|");
                foreach (var value in batch) filter.Append('(').Append(attributeName).Append('=').Append(AccountClassificationAttributes.EscapeFilterValue(value)).Append(')');
                filter.Append("))");
                searcher.Filter = filter.ToString();

                using var found = searcher.FindAll();
                foreach (SearchResult result in found)
                {
                    var user = ToDirectoryUser(result);
                    if (user is not null) results.Add(user);
                }
            }
            return results;
        }

        public IAsyncEnumerable<IReadOnlyList<DirectoryUser>> FindUsersUnderAsync(string distinguishedName, bool includeSubtree,
            CancellationToken cancellationToken = default) =>
            SearchUnderAsync(distinguishedName, includeSubtree, UserFilter, AccountClassificationAttributes.PropertiesToLoad, ToDirectoryUser, cancellationToken);

        public IAsyncEnumerable<IReadOnlyList<DirectoryComputer>> FindComputersUnderAsync(string distinguishedName, bool includeSubtree,
            CancellationToken cancellationToken = default) =>
            SearchUnderAsync(distinguishedName, includeSubtree, ComputerFilter, ComputerProperties, ToDirectoryComputer, cancellationToken);

        public IAsyncEnumerable<IReadOnlyList<DirectoryGroup>> FindGroupsUnderAsync(string distinguishedName, bool includeSubtree,
            CancellationToken cancellationToken = default) =>
            SearchUnderAsync(distinguishedName, includeSubtree, GroupFilter, GroupProperties, ToDirectoryGroup, cancellationToken);

        /// <summary>D-385/D-386: one paged search under an OU, handed back a page at a time.</summary>
        private async IAsyncEnumerable<IReadOnlyList<T>> SearchUnderAsync<T>(string distinguishedName, bool includeSubtree, string filter,
            IEnumerable<string> properties, Func<SearchResult, T?> convert, [EnumeratorCancellation] CancellationToken cancellationToken) where T : class
        {
            // A second context rooted at the OU, bound the same way as the session's (server, credentials, SSL).
            using var scoped = await contextFactory.TryCreateContextAsync(config, distinguishedName)
                ?? throw new InvalidOperationException($"The domain {config.DomainName} can't be read.");
            // The principal type only sets up the underlying searcher; its filter is replaced below.
            using var queryFilter = new UserPrincipal(scoped);
            using var principalSearcher = new PrincipalSearcher(queryFilter);
            if (principalSearcher.GetUnderlyingSearcher() is not DirectorySearcher searcher)
            {
                throw new InvalidOperationException("The directory search couldn't be set up.");
            }

            searcher.PropertiesToLoad.Clear();
            foreach (var property in properties) searcher.PropertiesToLoad.Add(property);
            searcher.PageSize = PageSize;
            searcher.SizeLimit = 0;
            searcher.SearchScope = includeSubtree ? SearchScope.Subtree : SearchScope.OneLevel;
            searcher.Filter = filter;

            // FindAll with a PageSize fetches one page from the server at a time as it is enumerated.
            using var found = searcher.FindAll();
            var page = new List<T>(PageSize);
            foreach (SearchResult result in found)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = convert(result);
                if (item is not null) page.Add(item);
                if (page.Count == PageSize)
                {
                    yield return page;
                    page = new List<T>(PageSize);
                }
            }
            if (page.Count > 0) yield return page;
        }

        private static DirectoryGroup? ToDirectoryGroup(SearchResult result)
        {
            string? First(string name) =>
                result.Properties.Contains(name) && result.Properties[name].Count > 0 ? Convert.ToString(result.Properties[name][0], CultureInfo.InvariantCulture) : null;

            var sam = First("sAMAccountName");
            if (string.IsNullOrWhiteSpace(sam)) return null;
            string? sid = null;
            if (result.Properties.Contains("objectSid") && result.Properties["objectSid"][0] is byte[] sidBytes)
            {
                sid = new SecurityIdentifier(sidBytes, 0).Value;
            }
            // groupType is a signed 32-bit value: the security bit 0x80000000 makes a security group negative.
            var security = int.TryParse(First("groupType"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var groupType) && (groupType & unchecked((int)0x80000000)) != 0;
            return new DirectoryGroup(sam, First("distinguishedName"), sid, First("description"), security);
        }

        private static DirectoryComputer? ToDirectoryComputer(SearchResult result)
        {
            string? First(string name) =>
                result.Properties.Contains(name) && result.Properties[name].Count > 0 ? Convert.ToString(result.Properties[name][0]) : null;

            var sam = First("sAMAccountName");
            if (string.IsNullOrWhiteSpace(sam)) return null;

            string? sid = null;
            if (result.Properties.Contains("objectSid") && result.Properties["objectSid"][0] is byte[] sidBytes)
            {
                sid = new SecurityIdentifier(sidBytes, 0).Value;
            }
            string? guid = null;
            if (result.Properties.Contains("objectGUID") && result.Properties["objectGUID"][0] is byte[] guidBytes && guidBytes.Length == 16)
            {
                guid = new Guid(guidBytes).ToString("D");
            }
            var enabled = !int.TryParse(First("userAccountControl"), out var uac) || (uac & 0x2) == 0;
            return new DirectoryComputer(sam, First("distinguishedName"), guid, sid, First("dNSHostName"), First("operatingSystem"), enabled);
        }

        private static DirectoryUser? ToDirectoryUser(SearchResult result)
        {
            string? First(string name) =>
                result.Properties.Contains(name) && result.Properties[name].Count > 0 ? Convert.ToString(result.Properties[name][0]) : null;

            var sam = First("sAMAccountName");
            if (string.IsNullOrWhiteSpace(sam)) return null;

            string? sid = null;
            if (result.Properties.Contains("objectSid") && result.Properties["objectSid"][0] is byte[] sidBytes)
            {
                sid = new SecurityIdentifier(sidBytes, 0).Value;
            }

            // userAccountControl bit 0x2 is ACCOUNTDISABLE.
            var enabled = !int.TryParse(First("userAccountControl"), out var uac) || (uac & 0x2) == 0;

            var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in AccountClassificationAttributes.Allowed)
            {
                var value = First(name);
                if (!string.IsNullOrEmpty(value)) attributes[name] = value;
            }

            // whenCreated comes back as a DateTime (generalized time, UTC).
            DateTime? whenCreated = result.Properties.Contains("whenCreated") && result.Properties["whenCreated"].Count > 0
                ? result.Properties["whenCreated"][0] switch
                {
                    DateTime d => DateTime.SpecifyKind(d, DateTimeKind.Utc),
                    string text when DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed) => parsed,
                    _ => null
                }
                : null;

            return new DirectoryUser(sam, First("distinguishedName"), sid, First("displayName"), enabled)
            {
                UserPrincipalName = First("userPrincipalName"),
                EmployeeId = First("employeeID"),
                EmployeeNumber = First("employeeNumber"),
                WhenCreated = whenCreated,
                Attributes = attributes
            };
        }

        public void Dispose() => context.Dispose();
    }
}
