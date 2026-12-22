using BlueTrack.Api.Owners;

namespace BlueTrack.Api.Tests.Integration;

/// <summary>
/// D-436: an IPeopleDirectory with no domain behind it. <see cref="People"/> can be changed between calls (a person
/// disabled or removed); <see cref="FailingDomain"/> makes that domain fail every search; <see cref="Domains"/> are the
/// domains "set up for integration".
/// </summary>
public sealed class FakePeopleDirectory(IEnumerable<DirectoryPersonFound> people, params string[] domains) : IPeopleDirectory
{
    public List<DirectoryPersonFound> People { get; } = people.ToList();
    public string[] Domains { get; } = domains;
    public string? FailingDomain { get; set; }

    public Task<PeopleSearchResult> SearchAsync(string text, int max, CancellationToken cancellationToken = default) =>
        Task.FromResult(Result(null, p => StartsWith(p.DisplayName, text) || StartsWith(p.SamAccountName, text)
                                       || StartsWith(p.UserPrincipalName, text) || StartsWith(p.Email, text), max));

    public Task<PeopleSearchResult> FindExactAsync(string attribute, IReadOnlyCollection<string> values, string? domainName = null, CancellationToken cancellationToken = default)
    {
        if (values.Count == 0) return Task.FromResult(PeopleSearchResult.Empty);
        var set = new HashSet<string>(values, StringComparer.OrdinalIgnoreCase);
        Func<DirectoryPersonFound, string?> value = attribute switch
        {
            "userPrincipalName" => p => p.UserPrincipalName,
            "mail" => p => p.Email,
            "sAMAccountName" => p => p.SamAccountName,
            "displayName" => p => p.DisplayName,
            _ => throw new ArgumentException(attribute)
        };
        return Task.FromResult(Result(domainName, p => value(p) is { } v && set.Contains(v), 0));
    }

    private PeopleSearchResult Result(string? domainName, Func<DirectoryPersonFound, bool> match, int max)
    {
        var domains = Domains.Where(d => domainName is null || LdapPeopleDirectory.DomainMatches(d, domainName)).ToList();
        var failed = domains.Where(d => string.Equals(d, FailingDomain, StringComparison.OrdinalIgnoreCase)).ToList();
        var found = People.Where(p => domains.Contains(p.DomainName, StringComparer.OrdinalIgnoreCase) && !failed.Contains(p.DomainName, StringComparer.OrdinalIgnoreCase) && match(p));
        return new PeopleSearchResult((max > 0 ? found.Take(max) : found).ToList(), failed, domains.Count);
    }

    private static bool StartsWith(string? value, string prefix) => value?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true;
}
