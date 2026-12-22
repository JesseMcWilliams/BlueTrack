namespace BlueTrack.Api.Owners;

/// <summary>D-436: what one matching or refresh pass did.</summary>
public sealed record OwnerMatchSummary(int AccountsLinked, int ApplicationContactsLinked, int PeopleRefreshed, int PeopleNowNotCurrent, string? Skipped)
{
    public bool ChangedAnything => AccountsLinked + ApplicationContactsLinked + PeopleNowNotCurrent > 0;
}

/// <summary>
/// D-436 (plan step 13a): owners from the directory.
/// <list type="bullet">
/// <item><b>Select:</b> the picker's choice is read again from the directory (never taken from the browser) and stored.</item>
/// <item><b>Match:</b> an owner typed as text (an edit, a bulk edit, an import, a data feed) is linked to a directory person
/// when it is exactly one person's UPN, email, sAMAccountName (or DOMAIN\sam) or display name. Anything that fits no
/// one, or more than one person, stays text ("Not in directory"). A pass that couldn't read every domain links
/// nothing, since the unread domain might hold a second match.</item>
/// <item><b>Refresh:</b> each linked person is read again: name, UPN and email brought up to date, a disabled account
/// marked Disabled, one gone from a domain that was read marked NotFound. People in a domain that couldn't be read are
/// left as they were. A person who isn't Active stays the owner, flagged, and gets no owner emails (the user, 2026-12-22).</item>
/// </list>
/// </summary>
public sealed class OwnerDirectoryService(
    DirectoryPersonRepository repository,
    IPeopleDirectory directory,
    ILogger<OwnerDirectoryService> logger)
{
    /// <summary>The most distinct texts one pass tries to match, so a huge list never becomes one huge pass.</summary>
    public const int MaxTextsPerPass = 5000;

    /// <summary>The picker's choice: the person read again from <paramref name="domainName"/> and stored; null if not found there.</summary>
    public async Task<DirectoryPerson?> SelectAsync(string domainName, string samAccountName, CancellationToken cancellationToken = default)
    {
        var found = await directory.FindExactAsync("sAMAccountName", [samAccountName], domainName, cancellationToken);
        var person = found.People.FirstOrDefault(p => string.Equals(p.DomainName, domainName, StringComparison.OrdinalIgnoreCase)
                                                   && string.Equals(p.SamAccountName, samAccountName, StringComparison.OrdinalIgnoreCase));
        if (person is null) return null;
        var key = await repository.UpsertAsync(person);
        return await repository.GetAsync(key);
    }

    /// <summary>Links the owner texts that match exactly one directory person.</summary>
    public async Task<OwnerMatchSummary> MatchAsync(CancellationToken cancellationToken = default)
    {
        var accountNames = await repository.GetUnlinkedAccountOwnerNamesAsync();
        var contacts = await repository.GetUnlinkedApplicationContactsAsync();
        // An Application contact is matched by its email when it has one, else by its name.
        var contactText = contacts.ToDictionary(c => c, c => (string.IsNullOrWhiteSpace(c.Email) ? c.Name : c.Email)!.Trim());
        var texts = accountNames.Concat(contactText.Values)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxTextsPerPass)
            .ToList();
        if (texts.Count == 0) return new OwnerMatchSummary(0, 0, 0, 0, null);

        var (matches, skipped) = await ResolveAsync(texts, cancellationToken);
        if (skipped is not null)
        {
            logger.LogWarning("Directory owner matching skipped: {Reason}", skipped);
            return new OwnerMatchSummary(0, 0, 0, 0, skipped);
        }

        var keys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);   // SID -> DirectoryPersonKey
        async Task<int> KeyOf(DirectoryPersonFound person)
        {
            if (!keys.TryGetValue(person.ObjectSid, out var key)) keys[person.ObjectSid] = key = await repository.UpsertAsync(person);
            return key;
        }

        var accountsLinked = 0;
        foreach (var name in accountNames)
        {
            if (matches.TryGetValue(name, out var person)) accountsLinked += await repository.LinkAccountOwnersAsync(name, await KeyOf(person));
        }
        var contactsLinked = 0;
        foreach (var (contact, text) in contactText)
        {
            if (matches.TryGetValue(text, out var person) && await repository.LinkApplicationContactAsync(contact.ApplicationKey, contact.Slot, await KeyOf(person)))
            {
                contactsLinked++;
            }
        }
        return new OwnerMatchSummary(accountsLinked, contactsLinked, 0, 0, null);
    }

    /// <summary>Reads every linked person again (see the class summary).</summary>
    public async Task<OwnerMatchSummary> RefreshAsync(CancellationToken cancellationToken = default)
    {
        var people = await repository.GetReferencedAsync();
        if (people.Count == 0) return new OwnerMatchSummary(0, 0, 0, 0, null);

        var refreshed = 0;
        var nowNotCurrent = 0;
        foreach (var domain in people.GroupBy(p => p.DomainName, StringComparer.OrdinalIgnoreCase))
        {
            var found = await directory.FindExactAsync("sAMAccountName", domain.Select(p => p.SamAccountName).ToList(), domain.Key, cancellationToken);
            // Only a domain that was read can say someone is gone.
            if (found.DomainCount == 0 || found.FailedDomains.Count > 0)
            {
                logger.LogWarning("Directory owners in {Domain} weren't re-read: the domain couldn't be read, or has Use for integration off.", domain.Key);
                continue;
            }
            var bySid = found.People.GroupBy(p => p.ObjectSid, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var person in domain)
            {
                // Matched on the SID: a new account given the same sAMAccountName is someone else.
                if (bySid.TryGetValue(person.ExternalId, out var current))
                {
                    await repository.UpsertAsync(current);
                    refreshed++;
                    if (person.DirectoryState == DirectoryPerson.Active && !current.IsEnabled) nowNotCurrent++;
                }
                else if (await repository.MarkNotFoundAsync(person.DirectoryPersonKey))
                {
                    if (person.DirectoryState == DirectoryPerson.Active) nowNotCurrent++;
                }
            }
        }
        return new OwnerMatchSummary(0, 0, refreshed, nowNotCurrent, null);
    }

    /// <summary>
    /// Each text's one matching person; texts that match none or several are left out. The reason, instead, when the
    /// directory couldn't be read in full (no domain set up for integration, or one failed).
    /// </summary>
    public async Task<(IReadOnlyDictionary<string, DirectoryPersonFound> Matches, string? Skipped)> ResolveAsync(
        IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        var withAt = texts.Where(t => t.Contains('@')).ToList();
        var plain = texts.Where(t => !t.Contains('@') && !t.Contains('\\')).ToList();
        var qualified = texts.Where(t => t.Contains('\\'))
            .Select(t => (Text: t, Domain: t[..t.IndexOf('\\')].Trim(), Sam: t[(t.IndexOf('\\') + 1)..].Trim()))
            .Where(q => q.Domain.Length > 0 && q.Sam.Length > 0)
            .ToList();

        var searches = new List<PeopleSearchResult>
        {
            await directory.FindExactAsync("userPrincipalName", withAt, null, cancellationToken),
            await directory.FindExactAsync("mail", withAt, null, cancellationToken),
            await directory.FindExactAsync("sAMAccountName", plain.Where(t => !t.Contains(' ')).Concat(qualified.Select(q => q.Sam)).ToList(), null, cancellationToken),
            await directory.FindExactAsync("displayName", plain, null, cancellationToken)
        };
        if (searches.Any(s => s.FailedDomains.Count > 0))
        {
            return (new Dictionary<string, DirectoryPersonFound>(), $"domain(s) {string.Join(", ", searches.SelectMany(s => s.FailedDomains).Distinct(StringComparer.OrdinalIgnoreCase))} couldn't be read");
        }
        var everyone = searches.SelectMany(s => s.People).ToList();
        if (everyone.Count == 0 && searches.All(s => s.DomainCount == 0) && texts.Count > 0)
        {
            return (new Dictionary<string, DirectoryPersonFound>(), "no domain has Use for integration on");
        }

        var matches = new Dictionary<string, DirectoryPersonFound>(StringComparer.OrdinalIgnoreCase);
        foreach (var text in texts)
        {
            IEnumerable<DirectoryPersonFound> candidates;
            var q = qualified.FirstOrDefault(x => x.Text == text);
            if (q.Text is not null)
            {
                candidates = everyone.Where(p => Same(p.SamAccountName, q.Sam) && LdapPeopleDirectory.DomainMatches(p.DomainName, q.Domain));
            }
            else
            {
                candidates = everyone.Where(p => Same(p.UserPrincipalName, text) || Same(p.Email, text)
                                              || (!text.Contains('@') && (Same(p.SamAccountName, text) || Same(p.DisplayName, text))));
            }
            var distinct = candidates.GroupBy(p => p.ObjectSid, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            if (distinct.Count == 1) matches[text] = distinct[0];
        }
        return (matches, null);
    }

    private static bool Same(string? a, string b) => a is not null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}
