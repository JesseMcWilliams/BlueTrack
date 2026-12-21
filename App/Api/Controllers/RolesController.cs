using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Audit;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Controllers;

[ApiController]
[Route("api/admin")]
[Authorize(Policy = Permissions.ManageRolesAndPermissions)]
public sealed class RolesController(
    RoleRepository repository,
    CurrentUserResolver currentUserResolver,
    SafeScopeResolver safeScopeResolver,
    AuditLogger auditLogger) : ControllerBase
{
    [HttpGet("permissions")]
    public async Task<IActionResult> GetPermissionCatalog() => Ok(await repository.GetPermissionCatalogAsync());

    [HttpGet("roles")]
    public async Task<IActionResult> GetRoles() => Ok(await repository.GetRolesAsync());

    [HttpPost("roles")]
    public async Task<IActionResult> CreateRole([FromBody] SaveRoleRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var roleKey = await repository.CreateRoleAsync(request);
        safeScopeResolver.ForgetAll();
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "app_role", roleKey.ToString(),
            detail: $"Role '{request.RoleName}' created with permissions: {string.Join(", ", request.PermissionNames)}; {DataText(request.SeesAllData ?? false)}");
        return CreatedAtAction(nameof(GetRoles), new { }, new { roleKey });
    }

    [HttpPut("roles/{roleKey:int}")]
    public async Task<IActionResult> UpdateRole(int roleKey, [FromBody] SaveRoleRequest request, [FromServices] UserRightsCache rightsCache)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var before = (await repository.GetRolesAsync()).FirstOrDefault(r => r.AppRoleKey == roleKey);
        await repository.UpdateRoleAsync(roleKey, request);
        await rightsCache.InvalidateAllAsync();   // D-197: applies to everyone's next request
        safeScopeResolver.ForgetAll();            // D-429: and so does Sees all data
        var seesAll = request.SeesAllData ?? before?.SeesAllData ?? false;
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "app_role", roleKey.ToString(),
            detail: $"Role '{request.RoleName}' updated, permissions now: {string.Join(", ", request.PermissionNames)}; {DataText(seesAll)}",
            fieldChanges: before is not null && before.SeesAllData != seesAll
                ? [new FieldChange("SeesAllData", before.SeesAllData.ToString(), seesAll.ToString())]
                : null);
        return NoContent();
    }

    [HttpDelete("roles/{roleKey:int}")]
    public async Task<IActionResult> DeleteRole(int roleKey, [FromServices] UserRightsCache rightsCache)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        await repository.DeleteRoleAsync(roleKey);
        await rightsCache.InvalidateAllAsync();   // D-197: applies to everyone's next request
        safeScopeResolver.ForgetAll();
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "app_role", roleKey.ToString(), detail: "Role deleted");
        return NoContent();
    }

    private static string DataText(bool seesAllData) => seesAllData ? "sees all data" : "sees only its users' Safes";
}
