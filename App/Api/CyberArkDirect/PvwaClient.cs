using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueTrack.Api.Formatting;

namespace BlueTrack.Api.CyberArkDirect;

/// <summary>
/// D-248: a read-only client for a Self-Hosted PVWA's REST API (14.2 and later). Only GET calls, plus logon and
/// logoff. Calls and field names were checked against the lab PVWA on 2026-10-19; see
/// Claude_Docs/Planning_CyberArk-Direct-Integration.md for what each call returned.
/// </summary>
public sealed class PvwaClient(HttpClient http, Uri apiRoot)
{
    private const int PageSize = 1000;
    private const int MemberCallParallelism = 4;
    private const int UserDetailParallelism = 8;

    /// <summary>The API root for a PVWA address: https://host or https://host/PasswordVault, with or without a trailing slash.</summary>
    public static Uri ApiRootFor(string pvwaBaseUrl)
    {
        var trimmed = pvwaBaseUrl.Trim().TrimEnd('/');
        if (trimmed.EndsWith("/PasswordVault", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed[..^"/PasswordVault".Length];
        return new Uri(trimmed + "/PasswordVault/API/");
    }

    /// <summary>Logs on (CyberArk or LDAP authentication) and returns the session token; the password is used only in the request body.</summary>
    public async Task<string> LogonAsync(string method, string userName, string password, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(apiRoot, $"auth/{method}/Logon/"))
        {
            Content = JsonContent.Create(new { username = userName, password, concurrentSession = true })
        };
        using var response = await SendAsync(request, "log on", ct);
        var body = (await response.Content.ReadAsStringAsync(ct)).Trim();
        // The token is a JSON string; some versions send it bare.
        var token = body.StartsWith('"') ? JsonSerializer.Deserialize<string>(body) : body;
        if (string.IsNullOrWhiteSpace(token)) throw new PvwaException("PVWA accepted the logon but returned no session token.");
        return token;
    }

    public async Task LogoffAsync(string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(apiRoot, "Auth/Logoff/"));
        request.Headers.TryAddWithoutValidation("Authorization", token);
        try { using var _ = await http.SendAsync(request, ct); }
        catch (HttpRequestException) { /* the session times out on its own (20 minutes) */ }
    }

    /// <summary>
    /// Reads everything Self-Hosted Direct loads. Discovered (pending) accounts are deliberately not read. D-280:
    /// <paramref name="options"/> asks for the classic account details too (a nightly or Pull now pull; Test doesn't).
    /// </summary>
    /// <remarks>D-327: <paramref name="includeBuiltInSafes"/> also reads CyberArk's internal Safes, which REST's Safe list leaves out.</remarks>
    public async Task<PvwaSnapshot> PullAsync(string token, CancellationToken ct, PvwaPullOptions? options = null, bool includeBuiltInSafes = false)
    {
        var snapshot = new PvwaSnapshot();
        var progress = options?.Progress;   // D-337

        progress?.Begin(PullProgress.Steps.Platforms);
        var targets = await GetTargetPlatformsAsync(token, snapshot.Warnings, ct);
        foreach (var item in await GetArrayAsync(token, "Platforms", "Platforms", ct))
        {
            var general = item.TryGetProperty("general", out var g) ? g : item;
            var id = Str(general, "id");
            if (id is null) continue;
            var credentials = Obj(item, "credentialsManagement");
            var session = Obj(item, "sessionManagement");
            var workflows = Obj(item, "privilegedAccessWorkflows");
            var propertyLists = Obj(item, "properties");
            var properties = new List<(string, string, string?)>();
            foreach (var (kind, array) in new[] { ("Required", Arr(propertyLists, "required")), ("Optional", Arr(propertyLists, "optional")), ("LinkedAccount", Arr(item, "linkedAccounts")) })
            {
                foreach (var prop in array) { if (Str(prop, "name") is { } name) properties.Add((kind, name, Str(prop, "displayName"))); }
            }
            targets.TryGetValue(id, out var target);
            snapshot.Platforms.Add(new PvwaPlatform(id, Str(general, "name"), Str(general, "description"), Bool(general, "active"), Str(general, "platformType"))
            {
                SystemType = Str(general, "systemType"), PlatformBaseId = Str(general, "platformBaseID"),
                AllowedSafes = Str(credentials, "allowedSafes"),
                PerformPeriodicVerification = Bool(credentials, "performPeriodicVerification"), VerifyEveryXDays = (int?)Long(credentials, "requirePasswordVerificationEveryXDays"),
                AllowManualVerification = Bool(credentials, "allowManualVerification"),
                PerformPeriodicChange = Bool(credentials, "performPeriodicChange"), ChangeEveryXDays = (int?)Long(credentials, "requirePasswordChangeEveryXDays"),
                AllowManualChange = Bool(credentials, "allowManualChange"),
                AutomaticReconcileWhenUnsynched = Bool(credentials, "automaticReconcileWhenUnsynched"), AllowManualReconciliation = Bool(credentials, "allowManualReconciliation"),
                RequirePsm = Bool(session, "requirePrivilegedSessionMonitoringAndIsolation"), RecordSessions = Bool(session, "recordAndSaveSessionActivity"),
                PsmServerId = Str(session, "PSMServerID"),
                RequireDualControl = Bool(workflows, "requireDualControlPasswordAccessApproval"),
                EnforceExclusiveAccess = Bool(workflows, "enforceCheckinCheckoutExclusiveAccess"), EnforceOneTimePassword = Bool(workflows, "enforceOnetimePasswordAccess"),
                RequireReasonForAccess = target?.RequireReason, VerifyOnAdd = target?.VerifyOnAdd, ChangeOnAdd = target?.ChangeOnAdd,
                ChangePasswordInResetMode = target?.ResetMode,
                Properties = properties
            });
        }

        progress?.Begin(PullProgress.Steps.Safes);
        await ForEachPagedAsync(token, "Safes?extendedDetails=true", item =>
        {
            if (SafeFrom(item) is { } safe) snapshot.Safes.Add(safe);
            else snapshot.Warnings.Add("A Safe without a number or name was skipped.");
        }, ct, progress);
        if (includeBuiltInSafes) await ReadBuiltInSafesAsync(token, snapshot, ct, progress);

        progress?.Begin(PullProgress.Steps.Accounts);
        // D-372: each page is mapped while it is parsed, so no page is kept.
        await ForEachPagedAsync(token, "Accounts", item =>
        {
            var id = Str(item, "id");
            var parts = id?.Split('_');
            if (parts is not { Length: 2 } || !long.TryParse(parts[0], out var safeNumber) || !long.TryParse(parts[1], out var fileId))
            {
                snapshot.Warnings.Add($"An account with the id '{id}' was skipped: the id isn't SafeNumber_FileId.");
                return;
            }
            var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (item.TryGetProperty("platformAccountProperties", out var props) && props.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in props.EnumerateObject()) properties[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.ToString();
            }
            // Missing objects read as null (Obj returns an undefined element, which every helper treats as absent).
            var management = Obj(item, "secretManagement");
            var remote = Obj(item, "remoteMachinesAccess");
            snapshot.Accounts.Add(new PvwaAccount(
                safeNumber, fileId, Str(item, "safeName") ?? "", Str(item, "name") ?? id!, Str(item, "address"), Str(item, "userName"),
                Str(item, "platformId"), Epoch(item, "createdTime"),
                Epoch(management, "lastModifiedTime") ?? Epoch(management, "lastModifiedDateTime"),
                Epoch(management, "lastVerifiedDateTime") ?? Epoch(management, "lastVerifiedTime"),
                Bool(management, "automaticManagementEnabled"),
                Str(management, "manualManagementReason"),
                properties)
            {
                SecretType = Str(item, "secretType"),
                CategoryModificationTime = Epoch(item, "categoryModificationTime") ?? Epoch(item, "CategoryModificationTime"),
                CpmStatus = Str(management, "status") is { Length: > 0 } status ? status : null,
                LastReconciledTime = Epoch(management, "lastReconciledTime") ?? Epoch(management, "lastReconciledDateTime"),
                RemoteMachines = Str(remote, "remoteMachines") is { Length: > 0 } machines ? machines : null,
                AccessRestrictedToRemoteMachines = Bool(remote, "accessRestrictedToRemoteMachines")
            });
        }, ct, progress);

        // D-270: the CPM's verify, change and reconcile history, from each account's activity log. Only an account
        // with a CPM status has any (the status appears once the CPM first acts on it), so only those are asked:
        // one call each. A failed call loses only that account's history.
        await ReadCpmActivityAsync(token, snapshot, ct, progress);

        if (options?.CachedDetails is not null) await ReadAccountDetailsAsync(token, snapshot, options, ct);

        // Members: one call per Safe. Without View Safe Members in a Safe the call is refused; that Safe's members
        // are missing, so say so rather than stop the pull.
        var members = new ConcurrentBag<PvwaMember>();
        var memberWarnings = new ConcurrentBag<string>();
        progress?.Begin(PullProgress.Steps.SafeMembers, snapshot.Safes.Count);
        await Parallel.ForEachAsync(snapshot.Safes, new ParallelOptions { MaxDegreeOfParallelism = MemberCallParallelism, CancellationToken = ct }, async (safe, innerCt) =>
        {
            using var _ = new AdvanceOnExit(progress);
            try
            {
                // D-270: predefined members (Administrator, Auditors, ...) too; PVWA leaves them out unless asked.
                await ForEachPagedAsync(token, $"Safes/{safe.SafeUrlId}/Members?filter=includePredefinedUsers%20eq%20true", item =>
                {
                    var memberId = Long(item, "memberId");
                    var memberName = Str(item, "memberName");
                    if (memberId is null || memberName is null) return;
                    var permissions = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                    if (item.TryGetProperty("permissions", out var perms) && perms.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var p in perms.EnumerateObject())
                        {
                            if (p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False) permissions[p.Name] = p.Value.GetBoolean();
                        }
                    }
                    members.Add(new PvwaMember(safe.SafeNumber, safe.SafeName, memberId.Value, memberName,
                        string.Equals(Str(item, "memberType"), "Group", StringComparison.OrdinalIgnoreCase), Epoch(item, "membershipExpirationDate"), permissions)
                    {
                        SafeUrlId = safe.SafeUrlId, MemberType = Str(item, "memberType"), IsExpiredMembershipEnable = Bool(item, "isExpiredMembershipEnable"),
                        IsPredefinedUser = Bool(item, "isPredefinedUser"), IsReadOnly = Bool(item, "isReadOnly")
                    });
                }, innerCt);
            }
            catch (PvwaException ex) when (ex.Message.Contains("(403)"))
            {
                memberWarnings.Add($"Safe '{safe.SafeName}': members not read ({ex.Message}).");
            }
        });
        snapshot.Members.AddRange(members.OrderBy(m => m.SafeNumber).ThenBy(m => m.MemberId));
        snapshot.Warnings.AddRange(memberWarnings.OrderBy(w => w, StringComparer.Ordinal));

        // Users: the list has no email, so each person's details are read too (a failure there loses only that email).
        // Built-in and component users (Master, CPM, PVWA, providers) have no email, so they aren't asked about.
        progress?.Begin(PullProgress.Steps.Users);
        var (usersJson, usersNote) = await GetUsersAsync(token, ct);
        if (usersNote is not null) snapshot.Warnings.Add(usersNote);
        progress?.SetTotal(usersJson.Count);
        var users = new ConcurrentBag<PvwaUser>();
        var userWarnings = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(usersJson, new ParallelOptions { MaxDegreeOfParallelism = UserDetailParallelism, CancellationToken = ct }, async (item, innerCt) =>
        {
            using var _ = new AdvanceOnExit(progress);
            var id = Long(item, "id");
            var name = Str(item, "username");
            if (id is null || name is null) return;
            var personal = Obj(item, "personalDetails");
            JsonElement detail = default;
            if (Bool(item, "componentUser") != true && !string.Equals(Str(item, "userType"), "Built-InAdmins", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    detail = await GetJsonAsync(token, $"Users/{id}/", innerCt);
                }
                catch (PvwaException ex)
                {
                    userWarnings.Add($"User '{name}': details not read, so no email ({ex.Message}).");
                }
            }
            var detailPersonal = Obj(detail, "personalDetails");
            var internet = Obj(detail, "internet");
            var authorizations = new List<(string, string)>();
            foreach (var (kind, source, property) in new[]
                     {
                         ("VaultAuthorization", item, "vaultAuthorization"), ("VaultAuthorization", detail, "vaultAuthorization"),
                         ("UnauthorizedInterface", detail, "unAuthorizedInterfaces"), ("AuthenticationMethod", detail, "authenticationMethod"),
                         ("AllowedAuthenticationMethod", item, "allowedAuthenticationMethods"), ("AllowedAuthenticationMethod", detail, "allowedAuthenticationMethods")
                     })
            {
                foreach (var value in Strings(source, property)) { if (!authorizations.Contains((kind, value))) authorizations.Add((kind, value)); }
            }
            users.Add(new PvwaUser(id.Value, name, Str(item, "source"), Str(item, "userType"), Str(item, "location"),
                Bool(item, "enableUser") ?? true, Str(personal, "firstName"), Str(personal, "lastName"), Str(internet, "businessEmail"))
            {
                ComponentUser = Bool(item, "componentUser"), Suspended = Bool(item, "suspended") ?? Bool(detail, "suspended"),
                MiddleName = Str(personal, "middleName") ?? Str(detailPersonal, "middleName"),
                DetailsRead = detail.ValueKind == JsonValueKind.Object,
                Organization = Str(detailPersonal, "organization"), Department = Str(detailPersonal, "department"),
                Title = Str(detailPersonal, "title"), Profession = Str(detailPersonal, "profession"),
                HomeEmail = Str(internet, "homeEmail"), OtherEmail = Str(internet, "otherEmail"), HomePage = Str(internet, "homePage"),
                UserDn = Str(detail, "userDN") ?? Str(item, "userDN"), DistinguishedName = Str(detail, "distinguishedName"),
                Description = Str(detail, "description"),
                ExpiryDate = Epoch(detail, "expiryDate"), LastSuccessfulLoginDate = Epoch(detail, "lastSuccessfulLoginDate"),
                PasswordNeverExpires = Bool(detail, "passwordNeverExpires"),
                ChangePassOnNextLogon = Bool(detail, "changePassOnNextLogon") ?? Bool(detail, "changePasswordOnTheNextLogon"),
                Authorizations = authorizations
            });
        });
        snapshot.Users.AddRange(users.OrderBy(u => u.Id));
        snapshot.Warnings.AddRange(userWarnings.OrderBy(w => w, StringComparer.Ordinal));

        progress?.Begin(PullProgress.Steps.Groups);
        foreach (var item in await GetPagedAsync(token, "UserGroups?includeMembers=true", ct, progress))
        {
            var id = Long(item, "id");
            var name = Str(item, "groupName");
            if (id is null || name is null) continue;
            var memberIds = new List<long>();
            var memberNames = new Dictionary<long, string>();
            foreach (var member in Arr(item, "members"))
            {
                if (Long(member, "id") is not { } mid) continue;
                memberIds.Add(mid);
                if ((Str(member, "username") ?? Str(member, "UserName")) is { } memberName) memberNames[mid] = memberName;
            }
            snapshot.Groups.Add(new PvwaGroup(id.Value, name, Str(item, "groupType"), Str(item, "location"), Str(item, "description"), memberIds)
            {
                Directory = Str(item, "directory"), Dn = Str(item, "dn"), MemberNames = memberNames
            });
        }

        if (options is not null) await ReadApplicationsAsync(token, snapshot, ct, progress);
        if (options?.ReadPendingAccounts == true) await ReadPendingAccountsAsync(token, snapshot, ct, progress);
        return snapshot;
    }

    /// <summary>D-391: what PVWA needs for Get discovered accounts, for a refusal's message.</summary>
    internal const string PendingAccountsRightsNote = "the PVWA user needs to be in Vault Admins or PVWAAccountsFeedAdmins";

    /// <summary>
    /// D-391: CyberArk's Pending Accounts list (GET DiscoveredAccounts, paged by offset and limit like the account list).
    /// Never fails the pull: a refused or failed read is a warning and leaves <see cref="PvwaSnapshot.PendingAccounts"/> null,
    /// so the list BlueTrack has is kept. An entry with no user name or address is skipped.
    /// </summary>
    private async Task ReadPendingAccountsAsync(string token, PvwaSnapshot snapshot, CancellationToken ct, PullProgress? progress)
    {
        progress?.Begin(PullProgress.Steps.PendingAccounts);
        var accounts = new List<PvwaPendingAccount>();
        var skipped = 0;
        try
        {
            await ForEachPagedAsync(token, "DiscoveredAccounts", item =>
            {
                if (PendingAccountFrom(item) is { } account) accounts.Add(account);
                else skipped++;
            }, ct, progress);
        }
        catch (PvwaException ex)
        {
            var why = ex.StatusCode is 401 or 403 ? $"{ex.Message} For this list {PendingAccountsRightsNote}." : ex.Message;
            snapshot.Warnings.Add($"Pending accounts weren't read, so the list from the last read is kept: {why}");
            return;
        }
        if (skipped > 0) snapshot.Warnings.Add($"{ServerTextCulture.Count(skipped)} pending account(s) without a user name or address were skipped.");
        snapshot.PendingAccounts = accounts;
    }

    internal static PvwaPendingAccount? PendingAccountFrom(JsonElement item)
    {
        var id = Str(item, "id");
        var userName = Blank(Str(item, "userName"));
        var address = Blank(Str(item, "address"));
        if (id is null || userName is null || address is null) return null;
        var typeProps = Obj(item, "platformTypeAccountProperties");
        var extra = Obj(item, "additionalProperties");
        return new PvwaPendingAccount(id, userName, address)
        {
            FileName = Blank(Str(item, "name")), Domain = Blank(Str(item, "domain")), PlatformType = Blank(Str(item, "platformType")),
            AccountType = Blank(StrAnyCase(extra, "AccountType")),
            IsPrivileged = Bool(item, "privileged"), PrivilegedCriteria = Blank(Str(item, "privilegedCriteria")),
            IsEnabled = Bool(item, "accountEnabled"), OsGroups = Blank(Str(item, "osGroups")),
            OsVersion = Blank(Str(item, "osVersion")), OsFamily = Blank(Str(item, "osFamily")),
            UserDisplayName = Blank(Str(item, "userDisplayName")), Description = Blank(Str(item, "description")),
            OrganizationalUnit = Blank(Str(item, "organizationalUnit")), Sid = Blank(StrAnyCase(typeProps, "SID")),
            // The docs name it discoveryDateTime, and their example discoveryDate; the lab PVWA sent discoveryDateTime.
            DiscoveredAt = Epoch(item, "discoveryDateTime") ?? Epoch(item, "discoveryDate"),
            LastLogonAt = Epoch(item, "lastLogonDateTime"), PasswordLastSetAt = Epoch(item, "lastPasswordSetDateTime"),
            PasswordExpiresAt = Epoch(item, "passwordExpirationDateTime"), PasswordNeverExpires = Bool(item, "passwordNeverExpires"),
            DependencyCount = (int?)Long(item, "numberOfDependencies")
        };
    }

    /// <summary>D-391: for Test: how many pending accounts PVWA reports (its count, else what one page returned).</summary>
    public async Task<int> CountPendingAccountsAsync(string token, CancellationToken ct)
    {
        var root = await GetJsonAsync(token, "DiscoveredAccounts?limit=1&offset=0", ct);
        return CountOf(root) ?? ArrayOf(root, "value").Count;
    }

    /// <summary>D-337: counts one item of a parallel step when its call ends, however it ends.</summary>
    private readonly struct AdvanceOnExit(PullProgress? progress) : IDisposable
    {
        public void Dispose() => progress?.Advance();
    }

    /// <summary>D-282: the authentication types whose value is kept (case-insensitive); a hash and any other type keep only the type.</summary>
    internal static readonly IReadOnlySet<string> ApplicationAuthValueKept =
        new HashSet<string>(["machineAddress", "osUser", "path", "certificateSerialNumber"], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// D-282: CyberArk Applications and their authentication methods, from the classic Applications calls (one for the
    /// list, one per application). Both need Audit Users; a refused list is one warning and no applications (the Load
    /// then keeps the ones it has), a refused application keeps that one's methods as they were. PVWA refuses + &amp; %
    /// in a URL value, so such an application's methods aren't asked for.
    /// </summary>
    private async Task ReadApplicationsAsync(string token, PvwaSnapshot snapshot, CancellationToken ct, PullProgress? progress)
    {
        progress?.Begin(PullProgress.Steps.Applications);
        List<JsonElement> list;
        try
        {
            list = ArrayOf(await GetJsonAsync(token, "../WebServices/PIMServices.svc/Applications/", ct), "application");
        }
        catch (PvwaException ex)
        {
            snapshot.Warnings.Add($"CyberArk Applications not read ({ex.Message}); the PVWA user needs the Audit Users authorization.");
            return;
        }

        var apps = list.Where(a => !string.IsNullOrWhiteSpace(Str(a, "AppID"))).ToList();
        progress?.SetTotal(apps.Count);
        var read = new ConcurrentDictionary<string, IReadOnlyList<PvwaApplicationAuthentication>>(StringComparer.Ordinal);
        var problems = new ConcurrentBag<string>();
        var failed = new ConcurrentBag<string>();
        async Task ReadOneAsync(string appId, CancellationToken innerCt)
        {
            read[appId] = await ReadJsonAsync(token, $"../WebServices/PIMServices.svc/Applications/{Uri.EscapeDataString(appId)}/Authentications/", root => ArrayOf(root, "authentication").Select(a =>
            {
                var type = Str(a, "AuthType") ?? "";
                return new PvwaApplicationAuthentication(Str(a, "authID") ?? Long(a, "authID")?.ToString(CultureInfo.InvariantCulture), type,
                    ApplicationAuthValueKept.Contains(type) ? Str(a, "AuthValue") : null, Str(a, "Comment"))
                {
                    IsFolder = Bool(a, "IsFolder"), AllowInternalScripts = Bool(a, "AllowInternalScripts"),
                    Subject = Str(a, "Subject"), Issuer = Str(a, "Issuer"), SubjectAlternativeName = Str(a, "SubjectAlternativeName")
                };
            }).ToList(), innerCt);
        }
        await Parallel.ForEachAsync(apps, new ParallelOptions { MaxDegreeOfParallelism = UserDetailParallelism, CancellationToken = ct }, async (app, innerCt) =>
        {
            using var _ = new AdvanceOnExit(progress);
            var appId = Str(app, "AppID")!;
            if (HasClassicReservedChars(appId)) { problems.Add($"{appId} (its name has + & or %)"); return; }
            try { await ReadOneAsync(appId, innerCt); }
            catch (PvwaException) { failed.Add(appId); }
        });
        // D-380: a failed call (a customer's PVWA answered one with a 302) is tried once more, one at a time.
        foreach (var appId in failed.Order(StringComparer.Ordinal))
        {
            try { await ReadOneAsync(appId, ct); }
            catch (PvwaException ex) { problems.Add($"{appId} ({ex.Message})"); }
        }

        foreach (var app in apps)
        {
            var appId = Str(app, "AppID")!;
            var authenticationsRead = read.TryGetValue(appId, out var authentications);
            snapshot.Applications.Add(new PvwaApplication(appId, Str(app, "Description"), Str(app, "Location"), Bool(app, "Disabled"),
                Str(app, "ExpirationDate") ?? Long(app, "ExpirationDate")?.ToString(CultureInfo.InvariantCulture))
            {
                AccessPermittedFrom = (int?)Long(app, "AccessPermittedFrom"), AccessPermittedTo = (int?)Long(app, "AccessPermittedTo"),
                AllowExtendedAuthenticationRestrictions = Bool(app, "AllowExtendedAuthenticationRestrictions"),
                BusinessOwnerFirstName = Blank(Str(app, "BusinessOwnerFName")), BusinessOwnerLastName = Blank(Str(app, "BusinessOwnerLName")),
                BusinessOwnerEmail = Blank(Str(app, "BusinessOwnerEmail")), BusinessOwnerPhone = Blank(Str(app, "BusinessOwnerPhone")),
                AuthenticationsRead = authenticationsRead, Authentications = authentications ?? []
            });
        }
        snapshot.ApplicationsRead = true;
        if (!problems.IsEmpty)
        {
            var sorted = problems.OrderBy(p => p, StringComparer.Ordinal).ToList();
            snapshot.Warnings.Add($"{ServerTextCulture.Count(sorted.Count)} CyberArk Application(s): authentication methods not read; earlier ones kept. "
                + string.Join("; ", sorted.Take(5)) + (sorted.Count > 5 ? "; ..." : ""));
        }
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static PvwaSafe? SafeFrom(JsonElement item)
    {
        var number = Long(item, "safeNumber");
        var name = Str(item, "safeName");
        var urlId = Str(item, "safeUrlId") ?? name;
        if (number is null || name is null || urlId is null) return null;
        var creator = Obj(item, "creator");
        return new PvwaSafe(number.Value, urlId, name, Str(item, "location"), Str(creator, "name"),
            Epoch(item, "creationTime"), (int?)Long(item, "numberOfDaysRetention"), (int?)Long(item, "numberOfVersionsRetention"))
        {
            Description = Str(item, "description"), CreatorId = Str(creator, "id") ?? Long(creator, "id")?.ToString(CultureInfo.InvariantCulture),
            OlacEnabled = Bool(item, "olacEnabled"), ManagingCpm = Str(item, "managingCPM"), AutoPurgeEnabled = Bool(item, "autoPurgeEnabled"),
            LastModificationTime = EpochAnyUnit(item, "lastModificationTime"), IsExpiredMember = Bool(item, "isExpiredMember")
        };
    }

    /// <summary>
    /// D-327: CyberArk's internal (built-in) Safes. REST's Safe list leaves them out ("The Safes returned in the results do
    /// not include Internal Safes"); the classic Safe list includes them but has no Safe number, so each one REST didn't
    /// return is read with Get Safe details, as the others are. Their members follow with the rest. A Safe that can't be
    /// read is a warning, not a failure: the option is there to review whether this data is useful.
    /// </summary>
    private async Task ReadBuiltInSafesAsync(string token, PvwaSnapshot snapshot, CancellationToken ct, PullProgress? progress)
    {
        progress?.Begin(PullProgress.Steps.BuiltInSafes);
        List<string> names;
        try
        {
            names = ArrayOf(await GetJsonAsync(token, "../WebServices/PIMServices.svc/Safes", ct), "GetSafesResult")
                .Select(s => Str(s, "SafeName")).OfType<string>().ToList();
        }
        catch (PvwaException ex)
        {
            snapshot.Warnings.Add($"CyberArk's built-in Safes weren't read: {ex.Message}");
            return;
        }
        var known = snapshot.Safes.Select(s => s.SafeName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var failed = new List<string>();
        var toRead = names.Where(n => !known.Contains(n)).ToList();
        progress?.SetTotal(toRead.Count);
        foreach (var name in toRead)
        {
            using var _ = new AdvanceOnExit(progress);
            try
            {
                if (SafeFrom(await GetJsonAsync(token, $"Safes/{Uri.EscapeDataString(name)}/", ct)) is { } safe) snapshot.Safes.Add(safe);
                else failed.Add(name);
            }
            catch (PvwaException)
            {
                failed.Add(name);
            }
        }
        if (failed.Count > 0)
            snapshot.Warnings.Add($"{ServerTextCulture.Count(failed.Count)} built-in Safe(s) not read: {string.Join(", ", failed.Take(10))}{(failed.Count > 10 ? ", ..." : "")}.");
    }

    /// <summary>
    /// D-313: the quick Test. Reads the first Safe and the first account (limit=1), which proves the credential can list
    /// both, and the totals PVWA reports with them (<c>count</c>, beside <c>value</c> in Get Safes and Get accounts);
    /// null when it reports none.
    /// </summary>
    public async Task<PvwaProbe> ProbeAsync(string token, CancellationToken ct, bool includeBuiltInSafes = false)
    {
        var safes = await GetJsonAsync(token, "Safes?limit=1&offset=0", ct);
        var accounts = await GetJsonAsync(token, "Accounts?limit=1&offset=0", ct);
        var safeCount = CountOf(safes);
        // D-327: with the built-in Safes, a pull reads every Safe of the classic list, which includes them.
        if (includeBuiltInSafes) safeCount = ArrayOf(await GetJsonAsync(token, "../WebServices/PIMServices.svc/Safes", ct), "GetSafesResult").Count;
        return new PvwaProbe(ArrayOf(safes, "value").Count, safeCount, ArrayOf(accounts, "value").Count, CountOf(accounts));
    }

    private static int? CountOf(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("count", out var count) && count.TryGetInt32(out var n) ? n : null;

    /// <summary>
    /// Safe, account and member lists return <c>{value: [...]}</c>; offset and limit page through them. D-337: with
    /// <paramref name="progress"/>, each page counts toward the step, out of the total PVWA reports (<c>count</c>) if any.
    /// </summary>
    private async Task<List<JsonElement>> GetPagedAsync(string token, string path, CancellationToken ct, PullProgress? progress = null)
    {
        var all = new List<JsonElement>();
        await ForEachPagedAsync(token, path, item => all.Add(item.Clone()), ct, progress);
        return all;
    }

    /// <summary>
    /// D-372: as <see cref="GetPagedAsync"/>, but hands each item to <paramref name="each"/> while its page is parsed,
    /// so no page is kept once it has been read. <paramref name="each"/> must copy what it needs out of the element.
    /// </summary>
    private async Task ForEachPagedAsync(string token, string path, Action<JsonElement> each, CancellationToken ct, PullProgress? progress = null)
    {
        var sep = path.Contains('?') ? '&' : '?';
        for (var offset = 0; ; offset += PageSize)
        {
            var first = offset == 0;
            var count = await ReadJsonAsync(token, $"{path}{sep}limit={PageSize}&offset={offset}", root =>
            {
                var page = ArrayOf(root, "value");
                if (first && CountOf(root) is { } total) progress?.SetTotal(total);
                progress?.Advance(page.Count);
                foreach (var item in page) each(item);
                return page.Count;
            }, ct);
            if (count < PageSize) return;
            if (offset > 10_000_000) throw new PvwaException($"PVWA '{path}' kept returning full pages; stopped after 10 million rows.");
        }
    }

    /// <summary>Platforms and users come wrapped as <c>{Platforms: [...], Total}</c> / <c>{Users: [...], Total}</c> and are not paged here.</summary>
    private async Task<List<JsonElement>> GetArrayAsync(string token, string path, string property, CancellationToken ct) =>
        ArrayOf(await GetJsonAsync(token, path, ct), property);

    /// <summary>
    /// The plain user list, not <c>ExtendedDetails=true</c>: on the lab PVWA the extended list left out the built-in Master
    /// user (id 0) while its Total still counted it (44 reported, 43 returned), and the extra it adds (group
    /// memberships, the LDAP DN) isn't used. If the Total still exceeds what came back, say so as a warning: users
    /// are only added or updated, so a short list loses nothing already loaded.
    /// </summary>
    private async Task<(List<JsonElement> Users, string? Note)> GetUsersAsync(string token, CancellationToken ct)
    {
        var root = await GetJsonAsync(token, "Users", ct);
        var users = ArrayOf(root, "Users");
        string? note = null;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Total", out var total) && total.TryGetInt32(out var count) && count > users.Count)
        {
            note = $"PVWA reported {ServerTextCulture.Count(count)} users but returned {ServerTextCulture.Count(users.Count)}; {ServerTextCulture.Count(count - users.Count)} user(s) it counts weren't in the list (users above the service user's level in the Vault hierarchy aren't returned).";
        }
        return (users, note);
    }

    private sealed record TargetSettings(bool? RequireReason, bool? VerifyOnAdd, bool? ChangeOnAdd, bool? ResetMode);

    /// <summary>
    /// D-270: Platforms/Targets has a few settings the Platforms list lacks (reason for access, verify and change on
    /// add, reset mode), in PascalCase. Only target platforms are listed; a refused call loses only these settings.
    /// </summary>
    private async Task<Dictionary<string, TargetSettings>> GetTargetPlatformsAsync(string token, List<string> warnings, CancellationToken ct)
    {
        var map = new Dictionary<string, TargetSettings>(StringComparer.OrdinalIgnoreCase);
        List<JsonElement> items;
        try
        {
            items = await GetArrayAsync(token, "Platforms/Targets", "Platforms", ct);
        }
        catch (PvwaException ex)
        {
            warnings.Add($"Target platform settings not read ({ex.Message}).");
            return map;
        }
        foreach (var item in items)
        {
            if (Str(item, "PlatformID") is not { } id) continue;
            var policy = Obj(item, "CredentialsManagementPolicy");
            map[id] = new TargetSettings(
                Bool(Obj(Obj(item, "PrivilegedAccessWorkflows"), "RequireUsersToSpecifyReasonForAccess"), "IsActive"),
                Bool(Obj(policy, "Verification"), "AutoOnAdd"), Bool(Obj(policy, "Change"), "AutoOnAdd"),
                Bool(Obj(policy, "SecretUpdateConfiguration"), "ChangePasswordInResetMode"));
        }
        return map;
    }

    /// <summary>
    /// CPM activity codes (PAM 14.2 EVD action codes): verify, change and reconcile, their failures, and the SSH key
    /// verify and reconcile codes.
    /// </summary>
    internal static readonly IReadOnlySet<int> CpmActivityCodes = new HashSet<int> { 22, 38, 24, 57, 31, 60, 414, 415, 419 };

    /// <summary>
    /// The account activity call is the classic (1st gen) one, documented from 12.2 to 15.2; the 2nd gen
    /// API/Accounts/{id}/Activities answered on the lab's 14.6 but has no documentation, so it isn't used.
    /// Its times are text ("10/20/2026 00:24:45"); on the lab they matched the UTC epoch times of the same events.
    /// </summary>
    private async Task ReadCpmActivityAsync(string token, PvwaSnapshot snapshot, CancellationToken ct, PullProgress? progress)
    {
        var indexes = Enumerable.Range(0, snapshot.Accounts.Count).Where(i => snapshot.Accounts[i].CpmStatus is not null).ToList();
        progress?.Begin(PullProgress.Steps.CpmActivity, indexes.Count);
        var found = new ConcurrentDictionary<int, IReadOnlyList<PvwaCpmActivity>>();
        var warnings = new ConcurrentBag<string>();
        var failed = new ConcurrentBag<int>();
        var unreadableTimes = 0;
        async Task ReadOneAsync(int i, CancellationToken innerCt)
        {
            var account = snapshot.Accounts[i];
            // D-372: an account's whole activity history comes back; only the CPM codes are kept, read while parsed.
            var activities = await ReadJsonAsync(token, $"../WebServices/PIMServices.svc/Accounts/{account.Id}/Activities/", root =>
            {
                var list = new List<PvwaCpmActivity>();
                foreach (var a in ArrayOf(root, "GetAccountActivitiesSlashResult"))
                {
                    if (Long(a, "ActivityCode") is not { } code || !CpmActivityCodes.Contains((int)code)) continue;
                    var time = ClassicTime(Str(a, "Time"));
                    if (time is null && Str(a, "Time") is not null) Interlocked.Increment(ref unreadableTimes);
                    list.Add(new PvwaCpmActivity((int)code, Str(a, "Activity"), time, Str(a, "UserName"), Str(a, "Reason"), Str(a, "MoreInfo")));
                }
                return list;
            }, innerCt);
            // The latest of each code: what the stage rules need, and what "last verified" means.
            found[i] = activities.GroupBy(a => a.Code).Select(g => g.OrderByDescending(a => a.Time ?? DateTime.MinValue).First()).OrderBy(a => a.Code).ToList();
        }
        await Parallel.ForEachAsync(indexes, new ParallelOptions { MaxDegreeOfParallelism = UserDetailParallelism, CancellationToken = ct }, async (i, innerCt) =>
        {
            using var _ = new AdvanceOnExit(progress);
            try { await ReadOneAsync(i, innerCt); }
            catch (PvwaException) { failed.Add(i); }
        });
        // D-380: as for the classic details below, a call that failed (a customer's PVWA answered some of these with a
        // 302) is tried once more, one at a time, before it counts as failed. A failed call parsed nothing, so no
        // unreadable time is counted twice.
        foreach (var i in failed.Order())
        {
            try { await ReadOneAsync(i, ct); }
            catch (PvwaException ex) { warnings.Add($"Account '{snapshot.Accounts[i].Id}': CPM activity not read ({ex.Message})."); }
        }
        foreach (var (i, activity) in found) snapshot.Accounts[i] = snapshot.Accounts[i] with { CpmActivity = activity };
        snapshot.Warnings.AddRange(warnings.OrderBy(w => w, StringComparer.Ordinal));
        if (unreadableTimes > 0) snapshot.Warnings.Add($"{ServerTextCulture.Count(unreadableTimes)} CPM activit{(unreadableTimes == 1 ? "y has" : "ies have")} a time that couldn't be read; kept without it.");
    }

    /// <summary>
    /// D-280: DeviceType, CreationMethod and the linked accounts, which REST doesn't return ("Internal properties are
    /// not returned"), from the classic account search: one call per account, so only for an account not read before
    /// or whose CategoryModificationTime changed (on the lab that time moved with property edits that left the
    /// password's lastModifiedTime alone). An account that isn't found or whose call fails keeps what an earlier pull
    /// read, and is tried again next time; failures are counted in one warning, not one each.
    /// </summary>
    private async Task ReadAccountDetailsAsync(string token, PvwaSnapshot snapshot, PvwaPullOptions options, CancellationToken ct)
    {
        var cached = options.CachedDetails!;
        var indexes = Enumerable.Range(0, snapshot.Accounts.Count).Where(i =>
        {
            var a = snapshot.Accounts[i];
            return a.CategoryModificationTime is null || !cached.TryGetValue(a.Id, out var c) || c.CategoryModificationTime != a.CategoryModificationTime;
        }).ToList();
        // D-299: and some of those read long enough ago, the oldest first.
        if (options.RefreshReadBefore is { } before && options.RefreshMaxAccounts > 0)
        {
            var changed = indexes.ToHashSet();
            indexes.AddRange(Enumerable.Range(0, snapshot.Accounts.Count)
                .Where(i => !changed.Contains(i) && cached.TryGetValue(snapshot.Accounts[i].Id, out var c) && c.ReadAt < before)
                .OrderBy(i => cached[snapshot.Accounts[i].Id].ReadAt)
                .Take(options.RefreshMaxAccounts));
        }
        var found = new ConcurrentDictionary<int, PvwaAccountDetail>();
        var problems = new ConcurrentBag<string>();
        var failed = new ConcurrentBag<int>();
        var notFound = new ConcurrentBag<int>();
        // D-337: a failed call that is tried again below was already counted.
        options.Progress?.Begin(PullProgress.Steps.AccountDetails, indexes.Count);
        await Parallel.ForEachAsync(indexes, new ParallelOptions { MaxDegreeOfParallelism = UserDetailParallelism, CancellationToken = ct }, async (i, innerCt) =>
        {
            using var _ = new AdvanceOnExit(options.Progress);
            var account = snapshot.Accounts[i];
            try
            {
                var detail = await ReadAccountDetailAsync(token, account, innerCt);
                if (detail is null) { notFound.Add(i); return; }
                found[i] = detail;
                options.FreshDetails.Add(detail);
            }
            catch (PvwaException)
            {
                failed.Add(i);
            }
        });
        // The lab's PVWA answered about 1 in 70 of these calls with a 302 under load, and the same call alone a moment
        // later with a 200, so a failed call is tried once more, one at a time, before it counts as failed.
        foreach (var i in failed.Order())
        {
            var account = snapshot.Accounts[i];
            try
            {
                var detail = await ReadAccountDetailAsync(token, account, ct);
                if (detail is null) { notFound.Add(i); continue; }
                found[i] = detail;
                options.FreshDetails.Add(detail);
            }
            catch (PvwaException ex)
            {
                problems.Add($"{account.Id} ({ex.Message})");
            }
        }
        for (var i = 0; i < snapshot.Accounts.Count; i++)
        {
            var a = snapshot.Accounts[i];
            if (found.TryGetValue(i, out var fresh)) snapshot.Accounts[i] = a with { Detail = fresh, DetailReadThisPull = true };
            else if (cached.TryGetValue(a.Id, out var old)) snapshot.Accounts[i] = a with { Detail = old };
        }

        // D-350: the classic search returns only the first account it matches (the PVWA docs: "only the first account
        // will be returned, although the Count output parameter will display the number of accounts that were found"),
        // and it matches every account whose properties name this one. So a shared logon or reconcile account (on the
        // lab, 60_6, linked by 60_7 and 60_8) is never returned. Its folder is known all the same: each account that
        // links it holds the link's Safe, folder and object name. Device type and creation method have no such source.
        var linkFolders = LinkFolders(snapshot.Accounts.Select(a => a.Detail));
        foreach (var i in notFound.Distinct().Order())
        {
            var a = snapshot.Accounts[i];
            if (!linkFolders.TryGetValue((a.SafeName, a.Name), out var folder))
            {
                problems.Add($"{a.Id} (not found by user name and address)");
                continue;
            }
            if (a.Detail is { } kept)
            {
                if (kept.Folder is null) snapshot.Accounts[i] = a with { Detail = kept with { Folder = folder } };
                continue;
            }
            var fromLink = new PvwaAccountDetail(a.Id, a.CategoryModificationTime, null, null, null, null, null, null, null, null) { Folder = folder };
            snapshot.Accounts[i] = a with { Detail = fromLink, DetailReadThisPull = true };
            options.FreshDetails.Add(fromLink);
        }
        if (!problems.IsEmpty)
        {
            var list = problems.OrderBy(p => p, StringComparer.Ordinal).ToList();
            snapshot.Warnings.Add($"{ServerTextCulture.Count(list.Count)} account(s): device type, creation method and linked accounts not read; earlier values kept, tried again next pull. "
                + string.Join("; ", list.Take(5)) + (list.Count > 5 ? "; ..." : ""));
        }
    }

    /// <summary>D-350: each linked (logon or reconcile) account's folder, by its Safe and object name, from the details read.</summary>
    public static Dictionary<(string Safe, string Name), string> LinkFolders(IEnumerable<PvwaAccountDetail?> details)
    {
        var folders = new Dictionary<(string, string), string>(SafeAndNameComparer.Instance);
        foreach (var d in details)
        {
            if (d is null) continue;
            if (d.LogonSafe is { } ls && d.LogonName is { } ln && d.LogonFolder is { } lf) folders.TryAdd((ls, ln), lf);
            if (d.ReconcileSafe is { } rs && d.ReconcileName is { } rn && d.ReconcileFolder is { } rf) folders.TryAdd((rs, rn), rf);
        }
        return folders;
    }

    private sealed class SafeAndNameComparer : IEqualityComparer<(string Safe, string Name)>
    {
        public static readonly SafeAndNameComparer Instance = new();
        public bool Equals((string Safe, string Name) x, (string Safe, string Name) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.Safe, y.Safe) && StringComparer.OrdinalIgnoreCase.Equals(x.Name, y.Name);
        public int GetHashCode((string Safe, string Name) v) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(v.Safe), StringComparer.OrdinalIgnoreCase.GetHashCode(v.Name));
    }

    /// <summary>
    /// The classic search takes keywords and a Safe and returns only the first account it matches (with Count saying how
    /// many matched; D-350); it is used only when its AccountID is the REST id. On the lab the user name and address found it every time and the account's name never did, so
    /// those are tried, then each alone. PVWA refuses + &amp; % in these values even encoded, so such a value isn't sent.
    /// </summary>
    private async Task<PvwaAccountDetail?> ReadAccountDetailAsync(string token, PvwaAccount account, CancellationToken ct)
    {
        if (HasClassicReservedChars(account.SafeName)) return null;
        var attempts = new[] { $"{account.UserName} {account.Address}".Trim(), account.UserName?.Trim(), account.Address?.Trim() }
            .Where(k => !string.IsNullOrEmpty(k) && !HasClassicReservedChars(k)).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var keywords in attempts)
        {
            var detail = await ReadJsonAsync(token,
                $"../WebServices/PIMServices.svc/Accounts?Keywords={Uri.EscapeDataString(keywords!)}&Safe={Uri.EscapeDataString(account.SafeName)}",
                root => DetailFrom(root, account), ct);
            if (detail is not null) return detail;
        }
        return null;
    }

    private static PvwaAccountDetail? DetailFrom(JsonElement root, PvwaAccount account)
    {
        foreach (var item in ArrayOf(root, "accounts"))
        {
            if (!string.Equals(Str(item, "AccountID"), account.Id, StringComparison.Ordinal)) continue;
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // The documentation's example spells it "Internal Properties"; the lab sends InternalProperties.
            foreach (var list in new[] { "Properties", "InternalProperties", "Internal Properties" })
            {
                foreach (var pair in Arr(item, list))
                {
                    if (Str(pair, "Key") is { } key && Str(pair, "Value") is { Length: > 0 } value) values.TryAdd(key, value);
                }
            }
            string? V(string key) => values.GetValueOrDefault(key);
            return new PvwaAccountDetail(account.Id, account.CategoryModificationTime, V("DeviceType"), V("CreationMethod"),
                V("ExtraPass1Safe"), V("ExtraPass1Folder"), V("ExtraPass1Name"), V("ExtraPass3Safe"), V("ExtraPass3Folder"), V("ExtraPass3Name"))
                { Folder = V("Folder") };
        }
        return null;
    }

    private static bool HasClassicReservedChars(string value) => value.IndexOfAny(['+', '&', '%']) >= 0;

    private static readonly string[] ClassicTimeFormats = ["MM/dd/yyyy HH:mm:ss", "M/d/yyyy H:mm:ss", "M/d/yyyy h:mm:ss tt"];

    private static DateTime? ClassicTime(string? text) =>
        text is not null && DateTime.TryParseExact(text.Trim(), ClassicTimeFormats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time) ? time : null;

    private static List<JsonElement> ArrayOf(JsonElement root, string property)
    {
        if (root.ValueKind == JsonValueKind.Array) return [.. root.EnumerateArray()];
        if (root.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in new[] { property, "value", "Value" })
            {
                if (root.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array) return [.. array.EnumerateArray()];
            }
        }
        return [];
    }

    private Task<JsonElement> GetJsonAsync(string token, string relative, CancellationToken ct) =>
        ReadJsonAsync(token, relative, root => root.Clone(), ct);

    /// <summary>
    /// D-372: reads one response and maps it while it is parsed. The body is streamed (SendAsync asks for headers only,
    /// so HttpClient doesn't buffer it first), parsed into pooled memory, and <paramref name="map"/> copies what it
    /// needs before the document is disposed, so nothing else is allocated per call: a pull makes one call per
    /// account for its activity history and one for its classic details.
    /// </summary>
    private async Task<T> ReadJsonAsync<T>(string token, string relative, Func<JsonElement, T> map, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(apiRoot, relative));
        request.Headers.TryAddWithoutValidation("Authorization", token);
        using var response = await SendAsync(request, $"read '{relative.Split('?')[0]}'", ct);
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(body, cancellationToken: ct);
            return map(doc.RootElement);
        }
        catch (JsonException ex)
        {
            throw new PvwaException($"PVWA returned something that isn't JSON for '{relative.Split('?')[0]}'.", ex);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, string what, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            // D-372: headers only, so the body is streamed to the parser rather than buffered whole first.
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new PvwaException($"Couldn't reach PVWA to {what}: {ex.Message}", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new PvwaException($"PVWA didn't answer in time to {what}.", ex);
        }

        if (response.IsSuccessStatusCode) return response;
        var status = (int)response.StatusCode;
        string detail = "";
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(text);
            detail = Str(doc.RootElement, "ErrorMessage") ?? Str(doc.RootElement, "errorMessage") ?? Str(doc.RootElement, "Details") ?? "";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { /* not JSON: leave the detail out */ }
        response.Dispose();
        var reason = response.StatusCode == HttpStatusCode.Unauthorized ? "the credential was refused" : detail;
        // D-380: a redirect names where PVWA sent the call (scheme, host and path; never the query), so a warning shows
        // whether a load balancer moved it to another PVWA or to a logon page.
        var redirect = status is >= 300 and < 400 ? RedirectTarget(request.RequestUri, response.Headers.Location) : null;
        var said = redirect is null ? reason : reason.Length > 0 ? $"redirected to {redirect}; {reason}" : $"redirected to {redirect}";
        throw new PvwaException($"PVWA refused to {what} ({status}){(said.Length > 0 ? ": " + said : "")}.", statusCode: status);
    }

    /// <summary>D-380: a redirect's Location, made absolute against the call, with any query and fragment left out.</summary>
    public static string? RedirectTarget(Uri? requestUri, Uri? location)
    {
        if (location is null) return null;
        var target = location.IsAbsoluteUri ? location : requestUri is { IsAbsoluteUri: true } ? new Uri(requestUri, location) : null;
        if (target is null) return location.OriginalString.Split('?', '#')[0];
        return target.GetLeftPart(UriPartial.Path);
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>A string property whose name may come in any case (the docs say sid, the lab PVWA sent SID); a number reads as its text.</summary>
    private static string? StrAnyCase(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        foreach (var p in e.EnumerateObject())
        {
            if (!string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            return p.Value.ValueKind switch { JsonValueKind.String => p.Value.GetString(), JsonValueKind.Number => p.Value.GetRawText(), _ => null };
        }
        return null;
    }

    private static long? Long(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        return v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out var parsed) ? parsed : null;
    }

    private static bool? Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    /// <summary>Epoch seconds as UTC; null for a missing value, zero or less, or a date PVWA uses as "never" (year 1).</summary>
    private static DateTime? Epoch(JsonElement e, string name)
    {
        var seconds = Long(e, name);
        if (seconds is null or <= 0 || seconds > 253402300799) return null;
        return DateTimeOffset.FromUnixTimeSeconds(seconds.Value).UtcDateTime;
    }

    /// <summary>An epoch time in seconds, milliseconds or microseconds (a Safe's lastModificationTime is microseconds), told apart by size.</summary>
    private static DateTime? EpochAnyUnit(JsonElement e, string name)
    {
        var value = Long(e, name);
        if (value is null or <= 0) return null;
        var seconds = value.Value switch { > 100_000_000_000_000 => value.Value / 1_000_000, > 100_000_000_000 => value.Value / 1_000, _ => value.Value };
        return seconds > 253402300799 ? null : DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
    }

    /// <summary>A nested object, or an undefined element (which every helper here reads as absent).</summary>
    private static JsonElement Obj(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;

    private static IEnumerable<JsonElement> Arr(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

    /// <summary>The non-blank strings of an array property.</summary>
    private static IEnumerable<string> Strings(JsonElement e, string name) =>
        Arr(e, name).Where(v => v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())).Select(v => v.GetString()!.Trim());
}

/// <summary>D-313: what the quick Test read: how many Safes and accounts came back (0 or 1) and the totals PVWA reported.</summary>
public sealed record PvwaProbe(int SafesReturned, int? SafeCount, int AccountsReturned, int? AccountCount);
