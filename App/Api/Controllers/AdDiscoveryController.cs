using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.AdDiscovery;
using BlueTrack.Api.Audit;
using BlueTrack.Api.Auth;
using BlueTrack.Api.DataFeeds;

namespace BlueTrack.Api.Controllers;

/// <summary>
/// D-317: AD Account Discovery as a data source on Admin > Data Sources: its schedule, recent runs and Run now.
/// D-385: and each domain's discovery scopes (OUs searched or left out), each checked against the directory when saved.
/// </summary>
[ApiController]
[Route("api/admin/ad-discovery")]
[Authorize(Policy = Permissions.ManageDataSources)]
public sealed class AdDiscoveryController(
    AdDiscoveryRunRepository repository,
    AdDiscoveryRunner runner,
    CurrentUserResolver currentUserResolver,
    AuditLogger auditLogger,
    AdDiscoveryScopeRepository scopeRepository,
    Data.LdapConfigRepository ldapConfigRepository,
    IAdDirectory directory) : ControllerBase
{
    private const string ScopeAuditEvent = "AdDiscoveryScopeChanged";

    [HttpGet]
    public async Task<IActionResult> Get() => Ok(new
    {
        runTime = await repository.GetRunTimeAsync(),
        domains = await repository.GetDomainsAsync(),   // D-324
        scopes = await scopeRepository.GetAllAsync(),   // D-385
        isRunning = runner.IsRunning,
        recentRuns = await repository.GetRecentAsync(10)
    });

    public sealed class CheckScopeRequest
    {
        public int LdapConfigKey { get; init; }
        public string? DistinguishedName { get; init; }
    }

    /// <summary>D-385: the scope form's Check button: does the OU exist, and can the domain's bind read it?</summary>
    [HttpPost("scopes/check")]
    public async Task<IActionResult> CheckScope([FromBody] CheckScopeRequest request)
    {
        var (error, scope) = AdDiscoveryScopes.Validate(new SaveAdDiscoveryScopeRequest { LdapConfigKey = request.LdapConfigKey, DistinguishedName = request.DistinguishedName });
        if (error is not null) return Invalid(error);
        var config = await ldapConfigRepository.GetByKeyAsync(request.LdapConfigKey);
        if (config is null) return NotFound();
        var problem = await directory.CheckContainerAsync(config, scope!.DistinguishedName);
        return Ok(new { ok = problem is null, error = problem });
    }

    [HttpPost("scopes")]
    public async Task<IActionResult> CreateScope([FromBody] SaveAdDiscoveryScopeRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var (error, scope) = AdDiscoveryScopes.Validate(request);
        if (error is not null) return Invalid(error);

        var config = await ldapConfigRepository.GetByKeyAsync(request.LdapConfigKey);
        if (config is null) return Invalid("Choose a domain set up on Credentials & LDAP.");
        if (await scopeRepository.ExistsAsync(config.LdapConfigKey, scope!.DistinguishedName)) return Invalid("This domain already has a scope for that OU.");
        var problem = await directory.CheckContainerAsync(config, scope.DistinguishedName);
        if (problem is not null) return Invalid($"The OU couldn't be read in {config.DomainName}: {problem}");

        var key = await scopeRepository.CreateAsync(scope, user.UserKey);
        await auditLogger.LogAsync(ScopeAuditEvent, user.UserKey, "ad_discovery_scope", key.ToString(),
            detail: AuditLogger.ClipDetail($"Scope added in {config.DomainName}: {AdDiscoveryScopes.Describe(scope)}"));
        return Created("/api/admin/ad-discovery", new { adDiscoveryScopeKey = key });
    }

    /// <summary>The scope's domain stays as it is.</summary>
    [HttpPut("scopes/{scopeKey:int}")]
    public async Task<IActionResult> UpdateScope(int scopeKey, [FromBody] SaveAdDiscoveryScopeRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var old = await scopeRepository.GetAsync(scopeKey);
        if (old is null) return NotFound();
        var (error, scope) = AdDiscoveryScopes.Validate(new SaveAdDiscoveryScopeRequest
        {
            LdapConfigKey = old.LdapConfigKey,
            DistinguishedName = request.DistinguishedName,
            IsExclude = request.IsExclude,
            IncludeSubtree = request.IncludeSubtree,
            IsEnabled = request.IsEnabled,
            BaseRiskScore = request.BaseRiskScore,
            AssignClass = request.AssignClass,
            FindUsers = request.FindUsers,
            FindComputers = request.FindComputers,
            FindGroups = request.FindGroups
        });
        if (error is not null) return Invalid(error);
        if (await scopeRepository.ExistsAsync(old.LdapConfigKey, scope!.DistinguishedName, scopeKey)) return Invalid("This domain already has a scope for that OU.");

        // Checked again only when the OU changes, so a scope can be turned off while its domain is unreachable.
        if (!string.Equals(DistinguishedNames.Normalize(old.DistinguishedName), scope.DistinguishedName, StringComparison.OrdinalIgnoreCase))
        {
            var config = await ldapConfigRepository.GetByKeyAsync(old.LdapConfigKey);
            if (config is null) return NotFound();
            var problem = await directory.CheckContainerAsync(config, scope.DistinguishedName);
            if (problem is not null) return Invalid($"The OU couldn't be read in {config.DomainName}: {problem}");
        }

        if (!await scopeRepository.UpdateAsync(scopeKey, scope, user.UserKey)) return NotFound();
        await auditLogger.LogAsync(ScopeAuditEvent, user.UserKey, "ad_discovery_scope", scopeKey.ToString(),
            detail: AuditLogger.ClipDetail($"Scope changed in {old.DomainName}: {AdDiscoveryScopes.Describe(scope)}"),
            fieldChanges: [new FieldChange("Scope", AdDiscoveryScopes.Describe(old), AdDiscoveryScopes.Describe(scope))]);
        return NoContent();
    }

    [HttpDelete("scopes/{scopeKey:int}")]
    public async Task<IActionResult> DeleteScope(int scopeKey)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var old = await scopeRepository.GetAsync(scopeKey);
        if (old is null || !await scopeRepository.DeleteAsync(scopeKey)) return NotFound();
        await auditLogger.LogAsync(ScopeAuditEvent, user.UserKey, "ad_discovery_scope", scopeKey.ToString(),
            detail: AuditLogger.ClipDetail($"Scope deleted in {old.DomainName}: {AdDiscoveryScopes.Describe(old)}"));
        return NoContent();
    }

    private ObjectResult Invalid(string detail) =>
        Problem(title: "Invalid discovery scope", detail: detail, statusCode: StatusCodes.Status400BadRequest);

    public sealed class AdDiscoveryDomainRequest
    {
        public bool UseAsDataSource { get; init; }
    }

    /// <summary>D-324: whether discovery reads this LDAP domain. The domain itself is set up on Credentials & LDAP.</summary>
    [HttpPut("domains/{ldapConfigKey:int}")]
    public async Task<IActionResult> SetDomain(int ldapConfigKey, [FromBody] AdDiscoveryDomainRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var before = await ldapConfigRepository.GetByKeyAsync(ldapConfigKey);
        if (before is null) return NotFound();
        await ldapConfigRepository.SetUseAsDataSourceAsync(ldapConfigKey, request.UseAsDataSource, user.UserKey);
        if (before.UseAsDataSource != request.UseAsDataSource)
        {
            await auditLogger.LogAsync("FieldEdit", user.UserKey, "ldap_config", ldapConfigKey.ToString(),
                fieldChanges: [new FieldChange("UseAsDataSource", before.UseAsDataSource.ToString(), request.UseAsDataSource.ToString())]);
        }
        return NoContent();
    }

    public sealed class AdDiscoverySettingsRequest
    {
        public string? RunTime { get; init; }
    }

    [HttpPut("settings")]
    public async Task<IActionResult> SaveSettings([FromBody] AdDiscoverySettingsRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        if (!FeedSchedule.TryParseTime(request.RunTime, out var time))
        {
            return Problem(title: "Invalid run time", detail: "The run time must be HH:mm (24-hour, server time).", statusCode: StatusCodes.Status400BadRequest);
        }

        var before = await repository.GetRunTimeAsync();
        var runTime = time.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        await repository.SetRunTimeAsync(runTime);
        if (before != runTime)
        {
            await auditLogger.LogAsync("FieldEdit", user.UserKey, "app_config", entityKey: null, fieldChanges: [new FieldChange("AdDiscoveryRunTime", before, runTime)]);
        }
        return NoContent();
    }

    [HttpPost("run")]
    public async Task<IActionResult> RunNow()
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        return runner.TryStart(user.DisplayName ?? user.UserKey.ToString())
            ? Accepted()
            : Problem(title: "Already running", detail: "AD Account Discovery is already running.", statusCode: StatusCodes.Status409Conflict);
    }
}
