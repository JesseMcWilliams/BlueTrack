using System.Security.Claims;
using BlueTrack.Api.Auth;

namespace BlueTrack.Api.ScheduledReports;

/// <summary>
/// D-444: marks a request BlueTrack makes to itself, in process, to build a
/// scheduled report as its subscriber. Only server code can put a feature on a
/// request, so a request from outside can never carry one.
/// </summary>
public sealed class ScheduledRunFeature
{
    public int UserKey { get; init; }
    public required string ExternalIdentifier { get; init; }
    public string? DisplayName { get; init; }
    public required IReadOnlyList<string> Permissions { get; init; }
    public required IReadOnlyList<string> Roles { get; init; }
    public bool SeesAllData { get; init; }
    /// <summary>The subscription's name, for the ReportExport audit entry; null for the save-time check.</summary>
    public string? SubscriptionName { get; init; }
}

/// <summary>D-444: the app's request pipeline, captured as it is built (Program.cs), for in-process report requests.</summary>
public sealed class ReportRequestPipeline
{
    public RequestDelegate? Pipeline { get; set; }
}

/// <summary>
/// D-444: on an in-process scheduled-report request, signs in as the subscriber
/// with their roles and permissions as of their latest use of BlueTrack. After the
/// API-token middleware and before authorization, so the report's own permission
/// decides as it would for them. Every other request passes through untouched.
/// </summary>
public sealed class ScheduledRunMiddleware(RequestDelegate next)
{
    public const string IdentityType = "BlueTrack.ScheduledReport";
    public const string UserKeyClaimType = "bluetrack:scheduled_user_key";

    public Task InvokeAsync(HttpContext context)
    {
        if (context.Features.Get<ScheduledRunFeature>() is { } run) context.User = PrincipalFor(run);
        return next(context);
    }

    public static ClaimsPrincipal PrincipalFor(ScheduledRunFeature run)
    {
        var user = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, run.ExternalIdentifier),
                new Claim(ClaimTypes.Name, run.DisplayName ?? run.ExternalIdentifier),
                new Claim(UserKeyClaimType, run.UserKey.ToString(System.Globalization.CultureInfo.InvariantCulture))
            ],
            IdentityType);
        // The claims transformation leaves a principal that already has this identity alone.
        var rights = new ClaimsIdentity(PermissionClaimsTransformation.PermissionIdentityType);
        foreach (var permission in run.Permissions) rights.AddClaim(new Claim(PermissionClaimsTransformation.PermissionClaimType, permission));
        foreach (var role in run.Roles) rights.AddClaim(new Claim(PermissionClaimsTransformation.RoleClaimType, role));
        return new ClaimsPrincipal([user, rights]);
    }

    /// <summary>The subscriber's key on a scheduled run's principal, else null.</summary>
    public static int? ScheduledUserKey(ClaimsPrincipal principal) =>
        principal.Identities.FirstOrDefault(i => i.AuthenticationType == IdentityType)?.FindFirst(UserKeyClaimType)?.Value is { } value
        && int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var key)
            ? key
            : null;
}
