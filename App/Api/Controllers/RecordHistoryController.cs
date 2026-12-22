using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Controllers;

/// <summary>
/// D-442: the History section on a record's page. Whoever may open the page sees its history (who changed what and
/// when), within their data scope: the permission is the page's own, and a record their Safe scope hides is a 404.
/// </summary>
[ApiController]
[Route("api/history")]
[Authorize]
public sealed class RecordHistoryController(RecordHistoryRepository repository, ReferenceDataRepository referenceData) : ControllerBase
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 200;

    // The permission each kind's page needs (routePermissions.js).
    private static readonly IReadOnlyDictionary<string, string> PagePermission = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["account"] = Permissions.ViewDashboard,
        ["safe"] = Permissions.ViewDashboard,
        ["exception"] = Permissions.ViewDashboard,
        ["application"] = Permissions.CurateApplicationMapping,
        ["target"] = Permissions.ManageTargets,
        ["access-group"] = Permissions.ManageAccessGroups
    };

    // Key fields whose values are shown by name, and the reference list each comes from.
    private static readonly IReadOnlyDictionary<string, string> KeyFieldLists = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["CurrentStageKey"] = "dim_blueprint_stage",
        ["StageKey"] = "dim_blueprint_stage",
        ["CurrentStatusKey"] = "dim_progress_status",
        ["StatusKey"] = "dim_progress_status",
        ["RiskLevelKey"] = "dim_risk_level",
        ["AccountTypeKey"] = "dim_account_type",
        ["SORKey"] = "dim_source_of_record",
        ["ApplicationKey"] = "dim_application"
    };

    [HttpGet("{kind}/{key:long}")]
    public async Task<IActionResult> Get(string kind, long key, [FromQuery] int page = 1, [FromQuery] int pageSize = DefaultPageSize)
    {
        if (!RecordHistoryRepository.Kinds.Contains(kind)) return NotFound();
        if (!User.HasClaim(PermissionClaimsTransformation.PermissionClaimType, PagePermission[kind])) return Forbid();
        if (page < 1 || pageSize < 1 || pageSize > MaxPageSize)
            return Problem(title: "Bad paging", detail: $"page must be 1 or more and pageSize 1 to {MaxPageSize}.", statusCode: StatusCodes.Status400BadRequest);
        if (!await repository.ExistsAsync(kind, key)) return NotFound();

        var (entries, hasMore) = await repository.GetAsync(kind, key, page, pageSize);
        if (entries.Any(e => e.Changes.Any(c => KeyFieldLists.ContainsKey(c.FieldName))))
        {
            var lists = await referenceData.GetAllReferenceDataAsync();
            string? NameOf(string list, string? value) =>
                value is not null && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var k)
                    ? lists[list].FirstOrDefault(o => o.Key == k)?.Name
                    : null;
            foreach (var entry in entries)
            {
                entry.Changes = entry.Changes.Select(c => KeyFieldLists.TryGetValue(c.FieldName, out var list)
                    ? c with { OldName = NameOf(list, c.OldValue), NewName = NameOf(list, c.NewValue) }
                    : c).ToList();
            }
        }
        return Ok(new RecordHistoryPage { Entries = entries, HasMore = hasMore });
    }
}
