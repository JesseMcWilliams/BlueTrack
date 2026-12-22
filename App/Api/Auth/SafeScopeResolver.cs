using System.Collections.Concurrent;
using System.Data;
using System.Security.Claims;
using System.Security.Principal;
using BlueTrack.Api.Data;
using Dapper;

namespace BlueTrack.Api.Auth;

/// <summary>What a user signed in as, for matching with Vault users and AD group members (D-429).</summary>
public sealed record ScopeIdentity(string? Sid, string? AccountName, IReadOnlyList<string> Names);

/// <summary>
/// D-429: decides whether a request sees all data (null) or only one user's Safes (their UserKey). A user sees all
/// data when any of their roles has web.app_role.SeesAllData. Otherwise their Safes are worked out by
/// web.usp_Refresh_UserSafeScope at most every <see cref="RefreshEvery"/> (and on Reload Rights). Kept cheap for
/// the customer (Planning_Feature-Gaps.md): the role switch is read once every 30 seconds for everyone, and an
/// unscoped request costs nothing more. A user with no roles, or an API caller whose role is scoped, sees no Safes
/// (UserKey 0): an API key has no Vault identity to match.
/// </summary>
public sealed class SafeScopeResolver(IDbConnectionFactory connectionFactory, TimeProvider timeProvider)
{
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RolesEvery = TimeSpan.FromSeconds(30);
    public const int NoSafes = 0;

    /// <summary>
    /// Settings, imports and maintenance: an endpoint that needs one of these always works on all data, so a job it
    /// runs (an import, a recalculation, a purge) never covers only some rows. Whoever holds them is trusted with
    /// all data. Every other permission reads or edits accounts and is scoped.
    /// </summary>
    public static readonly IReadOnlySet<string> AllDataPermissions = new HashSet<string>(StringComparer.Ordinal)
    {
        Permissions.ManageIdentityProviders, Permissions.ManageGroupRoleMapping, Permissions.CuratePlatformMapping,
        Permissions.ManageRolesAndPermissions, Permissions.CurateApplicationMapping, Permissions.ManageSecretsStore,
        Permissions.ManageFieldMetadata, Permissions.ManageApplicationConfiguration, Permissions.ViewDeploymentInfo,
        Permissions.ManageNotifications, Permissions.ManageCredentials, Permissions.TriggerBackup,
        Permissions.ManageRiskScoreBands, Permissions.ManageDiscoveredAccounts, Permissions.ManageDataSources,
        Permissions.DeleteAccounts, Permissions.ManageApiKeys, Permissions.ManageProgressRules,
        Permissions.ManageSafeAccessPolicies
    };

    private readonly ConcurrentDictionary<string, (int UserKey, DateTimeOffset At)> _users = new(StringComparer.Ordinal);
    private volatile RoleSwitches? _roles;

    private sealed record RoleSwitches(HashSet<string> SeeAll, DateTimeOffset At);

    /// <summary>Null when the request sees all data; else the UserKey whose Safes it sees.</summary>
    public async Task<int?> ResolveAsync(ClaimsPrincipal principal, CurrentUserResolver currentUserResolver)
    {
        var roleNames = PermissionClaimsTransformation.RoleNamesOf(principal);
        if (roleNames.Count == 0) return NoSafes;

        var seeAll = await RolesSeeingAllAsync();
        if (roleNames.Any(seeAll.Contains)) return null;

        var externalIdentifier = ExternalIdentifierReader.Resolve(principal);
        if (string.IsNullOrEmpty(externalIdentifier)
            || externalIdentifier.StartsWith("apikey-", StringComparison.Ordinal)
            || externalIdentifier.StartsWith("apiclient-", StringComparison.Ordinal))
        {
            return NoSafes;
        }

        var cacheKey = CacheKey(principal, externalIdentifier);
        var now = timeProvider.GetUtcNow();
        if (_users.TryGetValue(cacheKey, out var cached) && now - cached.At < RefreshEvery)
        {
            return cached.UserKey;
        }

        var user = await currentUserResolver.ResolveAsync(principal);
        if (user is null) return NoSafes;

        await RefreshAsync(user.UserKey, IdentityOf(principal));
        _users[cacheKey] = (user.UserKey, now);
        return user.UserKey;
    }

    /// <summary>Works the user's Safes out again on their next request (Reload Rights).</summary>
    /// <summary>D-444: whether any of these roles sees all data (a role's SeesAllData).</summary>
    public async Task<bool> SeesAllDataAsync(IReadOnlyCollection<string> roleNames) =>
        roleNames.Count > 0 && roleNames.Any((await RolesSeeingAllAsync()).Contains);

    public void Forget(ClaimsPrincipal principal)
    {
        var externalIdentifier = ExternalIdentifierReader.Resolve(principal);
        if (!string.IsNullOrEmpty(externalIdentifier)) _users.TryRemove(CacheKey(principal, externalIdentifier), out _);
    }

    /// <summary>A role's switch changed, or a test changed the data: everyone's scope is worked out again.</summary>
    public void ForgetAll()
    {
        _roles = null;
        _users.Clear();
    }

    /// <summary>How many Safes a scoped user sees (My Profile).</summary>
    public async Task<int> SafeCountAsync(int userKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM web.user_safe_scope WHERE UserKey = @userKey", new { userKey });
    }

    private async Task RefreshAsync(int userKey, ScopeIdentity identity)
    {
        using var connection = connectionFactory.Create();
        await connection.ExecuteAsync("web.usp_Refresh_UserSafeScope",
            new { UserKey = userKey, identity.Sid, identity.AccountName, Names = string.Join('|', identity.Names) },
            commandType: CommandType.StoredProcedure, commandTimeout: 120);
    }

    private async Task<HashSet<string>> RolesSeeingAllAsync()
    {
        var roles = _roles;
        if (roles is not null && timeProvider.GetUtcNow() - roles.At < RolesEvery) return roles.SeeAll;

        using var connection = connectionFactory.Create();
        var names = await connection.QueryAsync<string>("SELECT RoleName FROM web.app_role WHERE SeesAllData = 1");
        var fresh = new RoleSwitches(new HashSet<string>(names, StringComparer.OrdinalIgnoreCase), timeProvider.GetUtcNow());
        _roles = fresh;
        return fresh.SeeAll;
    }

    private static string CacheKey(ClaimsPrincipal principal, string externalIdentifier) =>
        (principal.FindFirst(BlueTrackClaimTypes.ProviderType)?.Value ?? principal.Identity?.AuthenticationType ?? "") + "|" + externalIdentifier;

    /// <summary>
    /// The SID (Windows sign-in, or an onprem_sid / primary SID claim from an identity provider), DOMAIN\user, and
    /// the plain names to match with a Vault user's Username or Email: the account name, UPN, email and preferred
    /// username.
    /// </summary>
    public static ScopeIdentity IdentityOf(ClaimsPrincipal principal)
    {
        var sid = principal.Identity is WindowsIdentity { User: not null } windows
            ? windows.User.Value
            : principal.FindFirst(ClaimTypes.PrimarySid)?.Value ?? principal.FindFirst("onprem_sid")?.Value;

        var name = principal.Identity?.Name;
        var slash = name?.IndexOf('\\') ?? -1;
        var accountName = slash > 0 ? name : null;

        var names = new[]
            {
                name,
                slash > 0 ? name![(slash + 1)..] : null,
                principal.FindFirst("preferred_username")?.Value,
                principal.FindFirst(ClaimTypes.Upn)?.Value,
                principal.FindFirst("upn")?.Value,
                principal.FindFirst(ClaimTypes.Email)?.Value,
                principal.FindFirst("email")?.Value
            }
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n!.Trim().Replace("|", "", StringComparison.Ordinal))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ScopeIdentity(sid, accountName, names);
    }
}

/// <summary>
/// D-429: after sign-in and before the controllers, sets <see cref="DataScope"/> for a scoped user's request. It
/// works the scope out before setting it, so its own queries are never scoped. An endpoint that needs one of
/// <see cref="SafeScopeResolver.AllDataPermissions"/> is never scoped (it ran after authorization, so the user has it).
/// </summary>
public sealed class SafeScopeMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(
        HttpContext context, SafeScopeResolver resolver, CurrentUserResolver currentUserResolver,
        BlueTrack.Api.ScheduledReports.RightsSnapshotRecorder rightsRecorder, ReportSubscriptionRepository subscriptions)
    {
        DataScope.Clear();
        var needsAllData = context.GetEndpoint()?.Metadata.GetOrderedMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>()
            .Any(a => a.Policy is not null && SafeScopeResolver.AllDataPermissions.Contains(a.Policy)) == true;

        // D-444: a scheduled report runs with its subscriber's Safes as of their latest use of BlueTrack
        // (web.user_safe_scope as it stands), never refreshed from the stand-in identity.
        if (context.Features.Get<BlueTrack.Api.ScheduledReports.ScheduledRunFeature>() is { } run)
        {
            if (!needsAllData && !run.SeesAllData) DataScope.Set(run.UserKey);
            await next(context);
            return;
        }

        // D-444: what a scheduled report may use: this user's rights now (every ten minutes at most).
        if (context.User.Identity is { IsAuthenticated: true })
        {
            await rightsRecorder.RecordAsync(context.User, resolver, currentUserResolver, subscriptions);
        }

        if (!needsAllData
            && context.User.Identity is { IsAuthenticated: true }
            && await resolver.ResolveAsync(context.User, currentUserResolver) is int userKey)
        {
            DataScope.Set(userKey);
        }
        await next(context);
    }
}
