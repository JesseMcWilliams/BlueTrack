using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Audit;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Controllers;

/// <summary>
/// D-440: saved views of the main lists (Accounts, Safes, Risk Exceptions, Targets, Access Groups). A view is the
/// list's address query, so it holds no data and needs only a sign-in: the list still checks its own permission when
/// the view is opened. Anyone saves private views; sharing one with everyone needs ShareViews. A view is changed or
/// deleted by its owner, or, when shared, by an admin (ManageApplicationConfiguration). Shared views are audited.
/// </summary>
[ApiController]
[Route("api/saved-views")]
[Authorize]
public sealed class SavedViewsController(
    CurrentUserResolver currentUserResolver,
    SavedViewRepository repository,
    AuditLogger auditLogger) : ControllerBase
{
    private const string AuditEvent = "SharedView";

    private bool Has(string permission) => User.HasClaim(PermissionClaimsTransformation.PermissionClaimType, permission);

    private bool CanEdit(SavedViewRepository.Row row, int userKey) =>
        row.OwnerUserKey == userKey || (row.IsShared && Has(Permissions.ManageApplicationConfiguration));

    private SavedView ToModel(SavedViewRepository.Row row, int userKey) => new()
    {
        SavedViewKey = row.SavedViewKey,
        List = row.ListKey,
        Name = row.ViewName,
        Query = SavedViewRules.ReadQuery(row.QueryJson),
        Columns = SavedViewRules.ReadColumns(row.ColumnsJson),
        IsShared = row.IsShared,
        OwnerName = row.OwnerName,
        IsMine = row.OwnerUserKey == userKey,
        CanEdit = CanEdit(row, userKey)
    };

    private ObjectResult Invalid(string detail) =>
        Problem(title: "Invalid view", detail: detail, statusCode: StatusCodes.Status400BadRequest);

    private ObjectResult NameTaken() =>
        Problem(title: "Name in use", detail: "You already have a view with that name on this list.", statusCode: StatusCodes.Status409Conflict);

    private ObjectResult NoSharing() =>
        Problem(title: "Permission needed", detail: "Sharing a view with everyone needs the ShareViews permission.", statusCode: StatusCodes.Status403Forbidden);

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? list)
    {
        if (list is null || !SavedViewRules.Lists.Contains(list)) return Invalid("Unknown list.");
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var (views, defaultKey) = await repository.ListAsync(list, user.UserKey);
        return Ok(new SavedViewList(views.Select(v => ToModel(v, user.UserKey)).ToList(), defaultKey));
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] SaveViewRequest request)
    {
        if (request.List is null || !SavedViewRules.Lists.Contains(request.List)) return Invalid("Unknown list.");
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > SavedViewRules.MaxNameLength) return Invalid($"A view needs a name of up to {SavedViewRules.MaxNameLength} characters.");
        var (queryJson, queryError) = SavedViewRules.QueryJson(request.Query);
        if (queryError is not null) return Invalid(queryError);
        var (columnsJson, columnsError) = SavedViewRules.ColumnsJson(request.Columns);
        if (columnsError is not null) return Invalid(columnsError);
        if (request.IsShared && !Has(Permissions.ShareViews)) return NoSharing();

        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        if (await repository.CountOwnAsync(request.List, user.UserKey) >= SavedViewRules.MaxViewsPerList)
            return Invalid($"You can keep up to {SavedViewRules.MaxViewsPerList} views of a list. Delete one first.");

        var key = await repository.InsertAsync(request.List, user.UserKey, name, queryJson!, columnsJson, request.IsShared);
        if (key is null) return NameTaken();
        if (request.IsShared)
            await auditLogger.LogAsync(AuditEvent, user.UserKey, "saved_view", key.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                detail: $"Shared view '{name}' on {request.List} saved.");

        var row = await repository.GetAsync(key.Value);
        return StatusCode(StatusCodes.Status201Created, ToModel(row!, user.UserKey));
    }

    [HttpPut("{savedViewKey:int}")]
    public async Task<IActionResult> Update(int savedViewKey, [FromBody] SaveViewRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var row = await repository.GetAsync(savedViewKey);
        if (row is null || (row.OwnerUserKey != user.UserKey && !row.IsShared)) return NotFound();
        if (!CanEdit(row, user.UserKey))
            return Problem(title: "Not your view", detail: "Only the view's owner, or an admin for a shared view, can change it.", statusCode: StatusCodes.Status403Forbidden);

        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > SavedViewRules.MaxNameLength) return Invalid($"A view needs a name of up to {SavedViewRules.MaxNameLength} characters.");
        var (queryJson, queryError) = SavedViewRules.QueryJson(request.Query);
        if (queryError is not null) return Invalid(queryError);
        var (columnsJson, columnsError) = SavedViewRules.ColumnsJson(request.Columns);
        if (columnsError is not null) return Invalid(columnsError);
        if (request.IsShared && !row.IsShared && !Has(Permissions.ShareViews)) return NoSharing();

        if (!await repository.UpdateAsync(savedViewKey, name, queryJson!, columnsJson, request.IsShared)) return NameTaken();
        if (row.IsShared || request.IsShared)
        {
            var what = !request.IsShared ? "unshared" : !row.IsShared ? "shared" : "changed";
            await auditLogger.LogAsync(AuditEvent, user.UserKey, "saved_view", savedViewKey.ToString(System.Globalization.CultureInfo.InvariantCulture),
                detail: $"View '{row.ViewName}' on {row.ListKey} {what}" + (name != row.ViewName ? $" (now '{name}')." : "."));
        }
        return Ok(ToModel((await repository.GetAsync(savedViewKey))!, user.UserKey));
    }

    [HttpDelete("{savedViewKey:int}")]
    public async Task<IActionResult> Delete(int savedViewKey)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var row = await repository.GetAsync(savedViewKey);
        if (row is null || (row.OwnerUserKey != user.UserKey && !row.IsShared)) return NotFound();
        if (!CanEdit(row, user.UserKey))
            return Problem(title: "Not your view", detail: "Only the view's owner, or an admin for a shared view, can delete it.", statusCode: StatusCodes.Status403Forbidden);

        await repository.DeleteAsync(savedViewKey);
        if (row.IsShared)
            await auditLogger.LogAsync(AuditEvent, user.UserKey, "saved_view", savedViewKey.ToString(System.Globalization.CultureInfo.InvariantCulture),
                detail: $"Shared view '{row.ViewName}' on {row.ListKey} deleted.");
        return NoContent();
    }

    /// <summary>The view the user's list opens with (null: none). Any view the user sees: their own or a shared one.</summary>
    [HttpPut("default")]
    public async Task<IActionResult> SetDefault([FromBody] SetDefaultViewRequest request)
    {
        if (request.List is null || !SavedViewRules.Lists.Contains(request.List)) return Invalid("Unknown list.");
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        if (request.SavedViewKey is { } key)
        {
            var row = await repository.GetAsync(key);
            if (row is null || row.ListKey != request.List || (row.OwnerUserKey != user.UserKey && !row.IsShared)) return NotFound();
        }
        await repository.SetDefaultAsync(user.UserKey, request.List, request.SavedViewKey);
        return NoContent();
    }
}
