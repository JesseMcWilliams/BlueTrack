using System.Net.Mail;
using BlueTrack.Api.ApiAccess;
using BlueTrack.Api.Audit;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;

namespace BlueTrack.Api.Controllers;

/// <summary>
/// D-243: Admin > API Keys. Creates, lists, edits, rotates, disables and deletes the keys scripts and other
/// systems exchange for tokens (ApiTokenController). The key itself is shown once, in the response to the
/// create (or the rotate), and never again: only its hash is stored.
/// </summary>
[ApiController]
[Route("api/admin/api-keys")]
[Authorize(Policy = Permissions.ManageApiKeys)]
public sealed class ApiKeysController(
    ApiKeyRepository keys,
    RoleRepository roles,
    CurrentUserResolver currentUserResolver,
    AuditLogger auditLogger,
    IMemoryCache cache,
    TimeProvider timeProvider) : ControllerBase
{
    public const int MaxRateLimit = 100000;

    /// <summary>
    /// OwnerEmail: who is told when the key is about to expire. RateLimitPerMinute: this key's own limit (blank = the
    /// global one). D-428: Permissions: what the key may do, a subset of its role's; null gives it the role's view
    /// permissions only (ApiAccessRules.IsDefaultForNewKey).
    /// </summary>
    public sealed record CreateApiKeyRequest(string? DisplayName, int AppRoleKey, int? LifetimeDays, string? OwnerEmail = null, int? RateLimitPerMinute = null,
        IReadOnlyList<string>? Permissions = null);

    /// <summary>
    /// ExpiresOn: the last day the key works (yyyy-MM-dd, up to a year from today); blank leaves the expiry as it is.
    /// D-428: Permissions: the key has only these from now on; null leaves them as they are.
    /// </summary>
    public sealed record UpdateApiKeyRequest(string? DisplayName, int AppRoleKey, string? ExpiresOn, string? OwnerEmail, int? RateLimitPerMinute,
        IReadOnlyList<string>? Permissions = null);

    [HttpGet]
    public async Task<IActionResult> GetAll() => Ok(await keys.ListAsync());

    /// <summary>One key, with the permissions it has now (D-428).</summary>
    [HttpGet("{apiKeyKey:int}")]
    public async Task<IActionResult> Get(int apiKeyKey)
    {
        if (await keys.GetAsync(apiKeyKey) is not { } key) return NotFound();
        var rights = await keys.GetRightsAsync(apiKeyKey);
        return Ok(key with { Permissions = rights?.PermissionNames ?? [] });
    }

    /// <summary>
    /// The roles a key may hold (every role but Admin), each with the permissions a key with that role can be given
    /// (D-428: its permissions minus the never-granted ones), the permissions' descriptions and which are ticked for a
    /// new key, the default lifetime and the longest allowed.
    /// </summary>
    [HttpGet("options")]
    public async Task<IActionResult> GetOptions()
    {
        var catalog = await roles.GetPermissionCatalogAsync();
        return Ok(new
        {
            Roles = (await roles.GetRolesAsync()).Where(r => r.RoleName != ApiAccessRules.AdminRoleName).Select(r => new
            {
                r.AppRoleKey,
                r.RoleName,
                PermissionNames = r.PermissionNames.Where(n => !ApiAccessRules.NeverGranted.Contains(n)).Order(StringComparer.Ordinal).ToList()
            }),
            Permissions = catalog.Where(c => !ApiAccessRules.NeverGranted.Contains(c.PermissionName)).Select(c => new
            {
                c.PermissionName,
                c.Description,
                DefaultForNewKey = ApiAccessRules.IsDefaultForNewKey(c.PermissionName)
            }),
            DefaultLifetimeDays = await keys.GetDefaultLifetimeDaysAsync(),
            MaxLifetimeDays = ApiAccessRules.MaxLifetimeDays,
            MaxRateLimitPerMinute = MaxRateLimit,
        });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateApiKeyRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var name = request.DisplayName?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 100) return BadRequest(new { error = "Name is required (100 characters at most)." });
        if (await CheckRoleAsync(request.AppRoleKey) is { } roleError) return roleError;
        if (!TryOwnerEmail(request.OwnerEmail, out var ownerEmail)) return BadRequest(new { error = "The owner email isn't a valid email address." });
        if (request.RateLimitPerMinute is < 1 or > MaxRateLimit) return BadRequest(new { error = $"The rate limit must be 1 to {MaxRateLimit} requests a minute, or blank for the default." });

        var days = request.LifetimeDays ?? await keys.GetDefaultLifetimeDaysAsync();
        if (days < 1 || days > ApiAccessRules.MaxLifetimeDays) return BadRequest(new { error = $"Lifetime must be 1 to {ApiAccessRules.MaxLifetimeDays} days." });
        var grantable = await GrantableAsync(request.AppRoleKey);
        var permissions = request.Permissions ?? grantable.Where(ApiAccessRules.IsDefaultForNewKey).ToList();
        if (CheckPermissions(permissions, grantable) is { } permissionError) return permissionError;
        if (await keys.NameExistsAsync(name)) return Conflict(new { error = $"There is already an API key named '{name}'." });

        var roleName = (await keys.GetRoleNameAsync(request.AppRoleKey))!;
        var chosen = Normalized(permissions);
        var (key, prefix, hash) = ApiKeyGenerator.Create();
        var expiresAt = timeProvider.GetUtcNow().UtcDateTime.AddDays(days);
        var apiKeyKey = await keys.CreateAsync(name, prefix, hash, request.AppRoleKey, expiresAt, user.UserKey, ownerEmail, request.RateLimitPerMinute, chosen);
        await auditLogger.LogAsync("ApiKeyCreated", user.UserKey, "api_key", apiKeyKey.ToString(),
            detail: $"API key '{name}' ({prefix}) created with role {roleName}, expires {expiresAt:yyyy-MM-dd}, permissions: {string.Join(", ", chosen)}");
        return StatusCode(StatusCodes.Status201Created, new { apiKeyKey, apiKey = key, keyPrefix = prefix, expiresAt });
    }

    /// <summary>Changes a key in place: name, role, expiry (renew or shorten), owner email and rate limit. The key itself and its tokens are unchanged.</summary>
    [HttpPut("{apiKeyKey:int}")]
    public async Task<IActionResult> Update(int apiKeyKey, [FromBody] UpdateApiKeyRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var existing = await keys.GetAsync(apiKeyKey);
        if (existing is null) return NotFound();

        var name = request.DisplayName?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 100) return BadRequest(new { error = "Name is required (100 characters at most)." });
        if (await CheckRoleAsync(request.AppRoleKey) is { } roleError) return roleError;
        if (!TryOwnerEmail(request.OwnerEmail, out var ownerEmail)) return BadRequest(new { error = "The owner email isn't a valid email address." });
        if (request.RateLimitPerMinute is < 1 or > MaxRateLimit) return BadRequest(new { error = $"The rate limit must be 1 to {MaxRateLimit} requests a minute, or blank for the default." });
        IReadOnlyList<string>? chosen = null;
        if (request.Permissions is not null)
        {
            if (CheckPermissions(request.Permissions, await GrantableAsync(request.AppRoleKey)) is { } permissionError) return permissionError;
            chosen = Normalized(request.Permissions);
        }
        if (name != existing.DisplayName && await keys.NameExistsAsync(name)) return Conflict(new { error = $"There is already an API key named '{name}'." });
        var permissionsBefore = (await keys.GetRightsAsync(apiKeyKey))?.PermissionNames ?? [];

        DateTime? expiresAt = null;
        if (!string.IsNullOrWhiteSpace(request.ExpiresOn))
        {
            if (!DateTime.TryParseExact(request.ExpiresOn.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day))
            {
                return BadRequest(new { error = "Expires on must be a date as yyyy-MM-dd." });
            }
            // The key works through the end of that day (UTC).
            expiresAt = DateTime.SpecifyKind(day.Date.AddDays(1).AddSeconds(-1), DateTimeKind.Utc);
            var now = timeProvider.GetUtcNow().UtcDateTime;
            if (expiresAt <= now) return BadRequest(new { error = "Expires on must be today or later. To stop a key now, disable or delete it." });
            if (expiresAt > now.AddDays(ApiAccessRules.MaxLifetimeDays + 1)) return BadRequest(new { error = $"A key can't last more than {ApiAccessRules.MaxLifetimeDays} days from today." });
            if (expiresAt.Value.Date == existing.ExpiresAt.Date) expiresAt = null;   // same day: leave the time as it is
        }

        var roleName = (await keys.GetRoleNameAsync(request.AppRoleKey))!;
        await keys.UpdateAsync(apiKeyKey, name, request.AppRoleKey, expiresAt, ownerEmail, request.RateLimitPerMinute, chosen);
        cache.Remove($"apikey-state:{apiKeyKey}");
        var permissionsAfter = (await keys.GetRightsAsync(apiKeyKey))?.PermissionNames ?? [];

        var changes = new List<FieldChange>();
        void Track(string field, string? before, string? after)
        {
            if ((before ?? "") != (after ?? "")) changes.Add(new FieldChange(field, before, after));
        }
        Track("DisplayName", existing.DisplayName, name);
        Track("Role", existing.RoleName, roleName);
        Track("ExpiresAt", existing.ExpiresAt.ToString("yyyy-MM-dd"), (expiresAt ?? existing.ExpiresAt).ToString("yyyy-MM-dd"));
        Track("OwnerEmail", existing.OwnerEmail, ownerEmail);
        Track("RateLimitPerMinute", existing.RateLimitPerMinute?.ToString(), request.RateLimitPerMinute?.ToString());
        Track("Permissions", string.Join(", ", permissionsBefore), string.Join(", ", permissionsAfter));   // D-428: what it can do, before and after
        if (changes.Count > 0)
        {
            await auditLogger.LogAsync("ApiKeyChanged", user.UserKey, "api_key", apiKeyKey.ToString(),
                detail: $"API key '{existing.DisplayName}' ({existing.KeyPrefix}) changed", fieldChanges: changes);
        }
        return NoContent();
    }

    /// <summary>
    /// A new key with the same role (and owner and rate limit) as this one, for switching a caller over: the old key
    /// stays enabled until the admin disables or deletes it. Shown once, like any new key.
    /// </summary>
    [HttpPost("{apiKeyKey:int}/rotate")]
    public async Task<IActionResult> Rotate(int apiKeyKey)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var existing = await keys.GetAsync(apiKeyKey);
        if (existing is null) return NotFound();

        var today = timeProvider.GetUtcNow().UtcDateTime;
        var baseName = $"{existing.DisplayName} (rotated {today:yyyy-MM-dd})";
        if (baseName.Length > 100) baseName = $"{existing.DisplayName[..(100 - " (rotated yyyy-MM-dd)".Length)]} (rotated {today:yyyy-MM-dd})";
        var name = baseName;
        for (var n = 2; await keys.NameExistsAsync(name); n++)
        {
            name = $"{baseName} {n}";
            if (n > 50) return Conflict(new { error = "Too many keys were rotated from this one today; delete some first." });
        }

        // D-428: the new key has the same permissions: the same chosen ones, or the role's for a key made before them.
        var chosen = existing.LimitPermissions ? await keys.GetChosenPermissionsAsync(apiKeyKey) : null;
        var (key, prefix, hash) = ApiKeyGenerator.Create();
        var expiresAt = today.AddDays(await keys.GetDefaultLifetimeDaysAsync());
        var newKey = await keys.CreateAsync(name, prefix, hash, existing.AppRoleKey, expiresAt, user.UserKey, existing.OwnerEmail, existing.RateLimitPerMinute, chosen);
        await auditLogger.LogAsync("ApiKeyCreated", user.UserKey, "api_key", newKey.ToString(),
            detail: $"API key '{name}' ({prefix}) created with role {existing.RoleName}, expires {expiresAt:yyyy-MM-dd}, rotated from '{existing.DisplayName}' ({existing.KeyPrefix})");
        return StatusCode(StatusCodes.Status201Created, new { apiKeyKey = newKey, apiKey = key, keyPrefix = prefix, expiresAt, displayName = name, rotatedFrom = existing.DisplayName });
    }

    [HttpPost("{apiKeyKey:int}/enable")]
    public Task<IActionResult> Enable(int apiKeyKey) => SetEnabledAsync(apiKeyKey, true);

    [HttpPost("{apiKeyKey:int}/disable")]
    public Task<IActionResult> Disable(int apiKeyKey) => SetEnabledAsync(apiKeyKey, false);

    [HttpDelete("{apiKeyKey:int}")]
    public async Task<IActionResult> Delete(int apiKeyKey)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var existing = await keys.GetAsync(apiKeyKey);
        if (existing is null || !await keys.DeleteAsync(apiKeyKey)) return NotFound();
        cache.Remove($"apikey-state:{apiKeyKey}");
        await auditLogger.LogAsync("ApiKeyChanged", user.UserKey, "api_key", apiKeyKey.ToString(),
            detail: $"API key '{existing.DisplayName}' ({existing.KeyPrefix}) deleted");
        return NoContent();
    }

    private async Task<IActionResult> SetEnabledAsync(int apiKeyKey, bool isEnabled)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var existing = await keys.GetAsync(apiKeyKey);
        if (existing is null || !await keys.SetEnabledAsync(apiKeyKey, isEnabled)) return NotFound();
        cache.Remove($"apikey-state:{apiKeyKey}");
        await auditLogger.LogAsync("ApiKeyChanged", user.UserKey, "api_key", apiKeyKey.ToString(),
            detail: $"API key '{existing.DisplayName}' ({existing.KeyPrefix}) {(isEnabled ? "enabled" : "disabled")}");
        return NoContent();
    }

    /// <summary>D-428: the permissions a key with this role can be given: the role's, minus the never-granted ones.</summary>
    private async Task<IReadOnlySet<string>> GrantableAsync(int appRoleKey)
    {
        var role = (await roles.GetRolesAsync()).FirstOrDefault(r => r.AppRoleKey == appRoleKey);
        return (role?.PermissionNames ?? []).Where(n => !ApiAccessRules.NeverGranted.Contains(n)).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>D-428: at least one permission, each one the role can give a key. Null when fine.</summary>
    private BadRequestObjectResult? CheckPermissions(IReadOnlyList<string> permissions, IReadOnlySet<string> grantable)
    {
        if (permissions.Count == 0 || permissions.All(string.IsNullOrWhiteSpace))
            return BadRequest(new { error = "Choose at least one permission for the key." });
        var refused = permissions.Select(p => p?.Trim() ?? "").Where(p => p.Length > 0 && !grantable.Contains(p)).Distinct(StringComparer.Ordinal).ToList();
        return refused.Count == 0
            ? null
            : BadRequest(new { error = $"A key with this role can't be given: {string.Join(", ", refused)}. Choose from the role's permissions; the ones that manage API keys, sign-in, roles, secrets, credentials, settings and backups are never given to a key." });
    }

    private static IReadOnlyList<string> Normalized(IEnumerable<string> permissions) =>
        permissions.Select(p => p.Trim()).Where(p => p.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// <summary>A role a key may hold: it must exist and not be Admin. Null when fine.</summary>
    private async Task<IActionResult?> CheckRoleAsync(int appRoleKey)
    {
        var roleName = await keys.GetRoleNameAsync(appRoleKey);
        if (roleName is null) return BadRequest(new { error = "That role does not exist." });
        if (roleName == ApiAccessRules.AdminRoleName) return BadRequest(new { error = "An API key can't hold the Admin role. Choose a narrower role." });
        return null;
    }

    /// <summary>Blank is fine (no owner); otherwise one plain email address.</summary>
    private static bool TryOwnerEmail(string? value, out string? normalized)
    {
        normalized = null;
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return true;
        if (trimmed.Length > 320 || !MailAddress.TryCreate(trimmed, out var address) || address.Address != trimmed) return false;
        normalized = trimmed;
        return true;
    }
}
