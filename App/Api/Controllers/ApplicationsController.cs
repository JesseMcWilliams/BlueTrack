using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Audit;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Controllers;

/// <summary>
/// GET is used by the Risk Exception create form's application-scoping
/// dropdown (any authenticated user); the write actions back the
/// Application ↔ Safe Mapping admin page and require CurateApplicationMapping.
/// </summary>
[ApiController]
[Route("api/applications")]
[Authorize]
public sealed class ApplicationsController(
    ApplicationRepository repository,
    CurrentUserResolver currentUserResolver,
    AuditLogger auditLogger,
    Owners.DirectoryPersonRepository directoryPeople,
    Owners.OwnerMatchSignal ownerMatchSignal) : ControllerBase
{
    [Authorize(Policy = Permissions.ViewDashboard)]   // D-197: reading tracked data needs ViewDashboard, not just a sign-in
    [HttpGet]
    public async Task<IActionResult> GetList() => Ok(await repository.GetAllAsync());

    /// <summary>Every application, or (D-213) one page of them with the X-Total-Count / X-Filtered-Count headers when page is given.</summary>
    [HttpGet("detailed")]
    [Authorize(Policy = Permissions.CurateApplicationMapping)]
    public async Task<IActionResult> GetAllDetailed([FromQuery] int? page = null, [FromQuery] int? pageSize = null)
    {
        if (page is not null)
        {
            var count = (await repository.GetCountAsync()).ToString();
            Response.Headers["X-Total-Count"] = count;
            Response.Headers["X-Filtered-Count"] = count;
        }
        return Ok(await repository.GetAllDetailedAsync(page, pageSize));
    }

    /// <summary>D-420: every application, as CSV or Excel in the Applications import's columns, with what uses each.</summary>
    [HttpGet("export")]
    [Authorize(Policy = Permissions.CurateApplicationMapping)]
    public async Task<IActionResult> Export([FromServices] Reports.ReportExportService exportService, [FromQuery] string? format) =>
        await exportService.ExportAsync(this, Reports.ReportExports.Applications, format, new Dictionary<string, string?>(),
            await repository.GetAllDetailedAsync(), Reports.ReportExports.ApplicationsColumns);

    [HttpPost]
    [Authorize(Policy = Permissions.CurateApplicationMapping)]
    public async Task<IActionResult> Create([FromBody] SaveApplicationRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var (resolved, error) = await ResolveDirectoryContactsAsync(request);
        if (resolved is null) return BadRequest(new { error });
        request = resolved;

        var key = await repository.CreateAsync(request);
        ownerMatchSignal.RequestMatch();   // D-436: text contacts are matched in the background
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "dim_application", key.ToString(),
            detail: $"Application '{request.ApplicationName}' created");
        return CreatedAtAction(nameof(GetAllDetailed), new { }, new { applicationKey = key });
    }

    [HttpPut("{applicationKey:int}")]
    [Authorize(Policy = Permissions.CurateApplicationMapping)]
    public async Task<IActionResult> Update(int applicationKey, [FromBody] SaveApplicationRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var (resolved, error) = await ResolveDirectoryContactsAsync(request);
        if (resolved is null) return BadRequest(new { error });
        request = resolved;

        await repository.UpdateAsync(applicationKey, request);
        ownerMatchSignal.RequestMatch();   // D-436
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "dim_application", applicationKey.ToString(),
            detail: $"Application '{request.ApplicationName}' updated");
        return NoContent();
    }

    /// <summary>D-436: a picked directory person's name and email become the contact's text.</summary>
    private async Task<(SaveApplicationRequest? Request, string? Error)> ResolveDirectoryContactsAsync(SaveApplicationRequest request)
    {
        Owners.DirectoryPerson? owner = null, technical = null;
        if (request.OwnerPersonKey is { } ownerKey && (owner = await directoryPeople.GetAsync(ownerKey)) is null)
            return (null, "The owner picked from the directory wasn't found; pick them again.");
        if (request.TechnicalPersonKey is { } technicalKey && (technical = await directoryPeople.GetAsync(technicalKey)) is null)
            return (null, "The technical contact picked from the directory wasn't found; pick them again.");
        if (owner is null && technical is null) return (request, null);
        return (new SaveApplicationRequest
        {
            ApplicationCode = request.ApplicationCode,
            ApplicationName = request.ApplicationName,
            Description = request.Description,
            OwnerName = owner?.Name ?? request.OwnerName,
            OwnerEmail = owner is null ? request.OwnerEmail : owner.Email,
            TechnicalName = technical?.Name ?? request.TechnicalName,
            TechnicalEmail = technical is null ? request.TechnicalEmail : technical.Email,
            Notes = request.Notes,
            OwnerPersonKey = request.OwnerPersonKey,
            TechnicalPersonKey = request.TechnicalPersonKey
        }, null);
    }

    /// <summary>
    /// UI review W8-5: deletes an application that nothing uses. One that a Safe, an account, a target or a risk
    /// exception still points at is refused (409) with the counts, so nothing is orphaned.
    /// </summary>
    [HttpDelete("{applicationKey:int}")]
    [Authorize(Policy = Permissions.CurateApplicationMapping)]
    public async Task<IActionResult> Delete(int applicationKey)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var result = await repository.DeleteIfUnusedAsync(applicationKey);
        if (result is null) return NotFound();
        var (name, safes, accounts, targets, exceptions) = result.Value;
        if (safes + accounts + targets + exceptions > 0)
        {
            return Problem(title: "Application is in use",
                detail: $"'{name}' is still used by {safes} Safe(s), {accounts} account(s), {targets} target(s) and {exceptions} risk exception(s). Move or remove those first.",
                statusCode: StatusCodes.Status409Conflict);
        }
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "dim_application", applicationKey.ToString(),
            detail: $"Application '{name}' deleted");
        return NoContent();
    }
}
