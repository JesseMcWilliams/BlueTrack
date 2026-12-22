using System.Collections.Concurrent;
using System.Security.Claims;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;

namespace BlueTrack.Api.ScheduledReports;

/// <summary>
/// D-444: keeps web.user_rights_snapshot current: each signed-in user's roles,
/// permissions and whether they see all data, written at most every ten minutes
/// per user. A scheduled report runs with these; older than 30 days, it waits.
/// API keys and API clients aren't users, so they're never recorded.
/// </summary>
public sealed class RightsSnapshotRecorder(TimeProvider timeProvider, ILogger<RightsSnapshotRecorder> logger)
{
    public static readonly TimeSpan RecordEvery = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _recorded = new(StringComparer.Ordinal);

    public async Task RecordAsync(ClaimsPrincipal principal, SafeScopeResolver scopeResolver, CurrentUserResolver currentUserResolver, ReportSubscriptionRepository repository)
    {
        var roles = PermissionClaimsTransformation.RoleNamesOf(principal);
        if (roles.Count == 0) return;
        var externalIdentifier = ExternalIdentifierReader.Resolve(principal);
        if (string.IsNullOrEmpty(externalIdentifier)
            || externalIdentifier.StartsWith("apikey-", StringComparison.Ordinal)
            || externalIdentifier.StartsWith("apiclient-", StringComparison.Ordinal))
        {
            return;
        }

        var permissions = principal.FindAll(PermissionClaimsTransformation.PermissionClaimType).Select(c => c.Value).Distinct(StringComparer.Ordinal).ToList();
        // The key holds the rights too, so a change of role is written at once, not ten minutes later.
        var cacheKey = (principal.FindFirst(BlueTrackClaimTypes.ProviderType)?.Value ?? principal.Identity?.AuthenticationType ?? "")
            + "|" + externalIdentifier + "|" + string.Join(',', roles.Order(StringComparer.Ordinal)) + "|" + string.Join(',', permissions.Order(StringComparer.Ordinal));
        var now = timeProvider.GetUtcNow();
        if (_recorded.TryGetValue(cacheKey, out var at) && now - at < RecordEvery) return;
        _recorded[cacheKey] = now;

        try
        {
            var user = await currentUserResolver.ResolveAsync(principal);
            if (user is null) return;
            await repository.SaveRightsAsync(user.UserKey, roles, permissions, await scopeResolver.SeesAllDataAsync(roles));
        }
        catch (Exception ex)
        {
            // Never fails the user's own request: their requests ten minutes on try again.
            logger.LogWarning(ex, "Could not record a user's rights for scheduled reports.");
        }
    }

    /// <summary>Forgets what was written, so each user's next request writes again (tests).</summary>
    public void ForgetAll() => _recorded.Clear();
}
