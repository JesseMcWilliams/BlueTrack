using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Audit;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Controllers;

/// <summary>
/// Demonstrates the Login Flow (Design_Authentication-Architecture.md):
/// step 6 resolves the normalized identity against web.app_user (upserting
/// on every login, via CurrentUserResolver), step 7 resolves the user's
/// roles/permissions via UserRightsResolver. Only Windows Integrated is
/// wired currently (see AuthenticationExtensions) -- this controller
/// doesn't yet do the full claims-normalization pipeline's step 5 for
/// OIDC/SAML, since those providers aren't wired yet either.
/// </summary>
[ApiController]
[Route("api/me")]
[Authorize]
public sealed class MeController(
    CurrentUserResolver currentUserResolver,
    UserRightsResolver rightsResolver,
    UserPreferenceRepository userPreferenceRepository,
    NegotiateProviderResolver providerResolver,
    IdentityProviderRepository identityProviderRepository,
    SafeScopeResolver safeScopeResolver,
    AuditLogger auditLogger) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetCurrentUser()
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null)
        {
            // identity_provider_config has no WindowsIntegrated row yet -- this
            // is expected until the Identity Providers admin screen (or a seed
            // script) actually registers one. Not an app bug.
            return Problem(
                title: "No WindowsIntegrated provider configured",
                detail: "Register a WindowsIntegrated row in web.identity_provider_config before this endpoint can resolve app_user.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var rights = await rightsResolver.ResolveAsync(User);
        var preferences = await userPreferenceRepository.GetAllForUserAsync(user.UserKey);

        // D-292: remember the method this browser signed in with, for the sign-in page.
        if (await identityProviderRepository.GetRememberLastSignInMethodAsync()
            && await providerResolver.ResolveAsync(User) is { } provider
            && IdentityProviderRepository.SignInProviderTypes.Contains(provider.ProviderType))
        {
            AuthController.RememberLastSignIn(HttpContext, provider.ProviderType);
        }

        // D-429: whether this user sees all data, or how many Safes they see.
        var scopeUserKey = DataScope.ScopeUserKey;
        int? scopedSafeCount = scopeUserKey is int scoped ? await safeScopeResolver.SafeCountAsync(scoped) : null;

        return Ok(new
        {
            user.UserKey,
            user.ExternalIdentifier,
            user.DisplayName,
            user.FirstLogin,
            user.LastLogin,
            rights.RoleNames,
            rights.PermissionNames,
            SeesAllData = scopeUserKey is null,
            ScopedSafeCount = scopedSafeCount,
            Preferences = preferences
        });
    }

    private const string ListColumnsPrefix = "Columns.";

    /// <summary>
    /// Generalized self-service preference storage (D-93) -- Theme is the
    /// first consumer, but this endpoint isn't Theme-specific; any future
    /// per-user setting reuses the same shape.
    /// </summary>
    [HttpPut("preferences/{key}")]
    public async Task<IActionResult> SetPreference(string key, [FromBody] SetUserPreferenceRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        // D-441: web.user_preference holds keys of 50 and values of 2,000 characters (script 105).
        if (key.Length > 50 || request.Value is null || request.Value.Length > 2000)
            return Problem(title: "Invalid preference", detail: "A preference's name is up to 50 characters and its value up to 2,000.", statusCode: StatusCodes.Status400BadRequest);

        await userPreferenceRepository.SetAsync(user.UserKey, key, request.Value);
        // D-441: a list's columns (Columns.<list>) only change what the user's own screen shows, and change often, so
        // they aren't audited.
        if (!key.StartsWith(ListColumnsPrefix, StringComparison.Ordinal))
            await auditLogger.LogAsync("FieldEdit", user.UserKey, "user_preference", key,
                detail: $"Preference '{key}' set to '{request.Value}'");

        return NoContent();
    }

    /// <summary>Removes a preference, so the setting follows its default again ("Use browser default" for the language).</summary>
    [HttpDelete("preferences/{key}")]
    public async Task<IActionResult> ClearPreference(string key)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        if (await userPreferenceRepository.DeleteAsync(user.UserKey, key) && !key.StartsWith(ListColumnsPrefix, StringComparison.Ordinal))
        {
            await auditLogger.LogAsync("FieldEdit", user.UserKey, "user_preference", key, detail: $"Preference '{key}' cleared");
        }
        return NoContent();
    }

    /// <summary>
    /// Self-service "Reload My Rights" (D-14). Now genuinely meaningful
    /// (D-82): permissions are cached per identity (UserRightsCache), so
    /// this bypasses that cache and re-resolves live from current group
    /// membership, then refreshes the cache -- exactly the behavior D-13
    /// describes ("re-fetches current group membership... in real time").
    /// </summary>
    [HttpPost("reload-rights")]
    public async Task<IActionResult> ReloadRights()
    {
        var reload = await rightsResolver.RefreshAsync(User);
        safeScopeResolver.Forget(User);   // D-429: the Safes are worked out again on the next request

        var user = await currentUserResolver.ResolveAsync(User);
        if (user is not null)
        {
            await auditLogger.LogAsync("ReloadRights", user.UserKey, "app_user", user.UserKey.ToString(), detail: "Self-service Reload My Rights");
        }

        // D-303: groupSource says whether the groups were read from AD just now, or come from the sign-in.
        return Ok(new { reload.Rights.RoleNames, reload.Rights.PermissionNames, reload.GroupSource });
    }
}
