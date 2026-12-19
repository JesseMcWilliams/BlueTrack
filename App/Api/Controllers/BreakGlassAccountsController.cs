using System.Security.Principal;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Audit;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Controllers;

/// <summary>
/// D-216: the break-glass accounts on the Identity Providers page (they're
/// about sign-in, so the same ManageIdentityProviders permission). A Windows
/// account entered as DOMAIN\name (or .\name for a local account on this
/// server) is stored as its SID, which is what BlueTrack sees at sign-in; a
/// SID or an OIDC/SAML user identifier is stored as entered.
/// </summary>
[ApiController]
[Route("api/admin/break-glass-accounts")]
[Authorize(Policy = Permissions.ManageIdentityProviders)]
public sealed class BreakGlassAccountsController(
    BreakGlassAccountRepository repository,
    CurrentUserResolver currentUserResolver,
    AuditLogger auditLogger) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetAll() => Ok(await repository.GetAllAsync());

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] SaveBreakGlassAccountRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var account = (request.Account ?? "").Trim();
        if (account.Length is 0 or > 300) return Invalid("Account is required, 300 characters at most.");
        if (request.Notes?.Length > 1000) return Invalid("Notes must be 1000 characters or fewer.");

        string identifier;
        try
        {
            identifier = ResolveIdentifier(account);
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or ArgumentException)
        {
            return Invalid($"'{account}' isn't a Windows account this server can find. Enter DOMAIN\\name, .\\name for a local account, a SID, or an OIDC/SAML user identifier.");
        }

        if ((await repository.GetAllAsync()).Any(a => string.Equals(a.ExternalIdentifier, identifier, StringComparison.OrdinalIgnoreCase)))
        {
            return Problem(title: "Already a break-glass account", detail: $"'{account}' is already on the list.", statusCode: StatusCodes.Status409Conflict);
        }

        var displayName = string.IsNullOrWhiteSpace(request.DisplayName) ? account : request.DisplayName.Trim();
        if (displayName.Length > 300) return Invalid("Display name must be 300 characters or fewer.");
        var key = await repository.CreateAsync(identifier, displayName, string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(), user.UserKey);
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "break_glass_account", key.ToString(),
            detail: $"Break-glass account '{displayName}' ({identifier}) added");
        return Created($"/api/admin/break-glass-accounts", new { breakGlassAccountKey = key, externalIdentifier = identifier });
    }

    public sealed record UpdateBreakGlassAccountRequest(string? DisplayName, string? Notes);

    /// <summary>
    /// D-422: change the display name and notes. The account itself (its stored identifier) is what is watched at
    /// sign-in, so it doesn't change here: for another account, add it and remove this one.
    /// </summary>
    [HttpPut("{breakGlassAccountKey:int}")]
    public async Task<IActionResult> Update(int breakGlassAccountKey, [FromBody] UpdateBreakGlassAccountRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var existing = await repository.GetAsync(breakGlassAccountKey);
        if (existing is null) return NotFound();
        var displayName = request.DisplayName?.Trim() ?? "";
        if (displayName.Length is 0 or > 300) return Invalid("Display name is required, 300 characters at most.");
        if (request.Notes?.Length > 1000) return Invalid("Notes must be 1000 characters or fewer.");
        var notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();

        var changes = new List<FieldChange>();
        if (displayName != existing.DisplayName) changes.Add(new FieldChange("DisplayName", existing.DisplayName, displayName));
        if (notes != existing.Notes) changes.Add(new FieldChange("Notes", existing.Notes, notes));
        if (changes.Count == 0) return NoContent();

        if (!await repository.UpdateAsync(breakGlassAccountKey, displayName, notes)) return NotFound();
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "break_glass_account", breakGlassAccountKey.ToString(),
            detail: $"Break-glass account '{displayName}' ({existing.ExternalIdentifier}) changed", fieldChanges: changes);
        return NoContent();
    }

    [HttpDelete("{breakGlassAccountKey:int}")]
    public async Task<IActionResult> Delete(int breakGlassAccountKey)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var removed = await repository.DeleteAsync(breakGlassAccountKey);
        if (removed is null) return NotFound();
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "break_glass_account", breakGlassAccountKey.ToString(),
            detail: $"Break-glass account '{removed}' removed");
        return NoContent();
    }

    /// <summary>DOMAIN\name or .\name becomes its SID; anything else (a SID, an OIDC/SAML identifier) is kept as entered.</summary>
    public static string ResolveIdentifier(string account)
    {
        if (!account.Contains('\\') || account.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)) return account;
        var name = account.StartsWith(@".\", StringComparison.Ordinal) ? $@"{Environment.MachineName}\{account[2..]}" : account;
        return ((SecurityIdentifier)new NTAccount(name).Translate(typeof(SecurityIdentifier))).Value;
    }

    private ObjectResult Invalid(string detail) =>
        Problem(title: "Invalid break-glass account", detail: detail, statusCode: StatusCodes.Status400BadRequest);
}
