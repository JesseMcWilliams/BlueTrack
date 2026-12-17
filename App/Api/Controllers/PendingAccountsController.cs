using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Audit;
using BlueTrack.Api.Auth;
using BlueTrack.Api.PendingAccounts;
using BlueTrack.Api.Reports;

namespace BlueTrack.Api.Controllers;

/// <summary>
/// D-391: Reports > Pending Accounts: CyberArk's Pending Accounts list as Self-Hosted Direct last read it, under
/// ViewDiscoveredAccounts as the AD discovered and DNA accounts are; tracking accounts from it in BlueTrack needs
/// ManageDiscoveredAccounts, as tracking DNA accounts does (D-342). Audit entries record counts, never an account.
/// </summary>
[ApiController]
[Route("api/reports/pending-accounts")]
public sealed class PendingAccountsController(
    PendingAccountRepository repository,
    CurrentUserResolver currentUserResolver,
    AuditLogger auditLogger,
    ReportExportService exportService) : ControllerBase
{
    public const int MaxTrackAtOnce = 1000;

    [HttpGet("summary")]
    [Authorize(Policy = Permissions.ViewDiscoveredAccounts)]
    public async Task<IActionResult> GetSummary() => Ok(await repository.GetSummaryAsync());

    [HttpGet]
    [Authorize(Policy = Permissions.ViewDiscoveredAccounts)]
    public async Task<IActionResult> Get([FromQuery] string? platformType = null, [FromQuery] bool? privileged = null, [FromQuery] bool? enabled = null,
        [FromQuery] bool? tracked = null, [FromQuery] string? search = null, [FromQuery] string? sort = null,
        [FromQuery] int? page = null, [FromQuery] int? pageSize = null)
    {
        var (normalizedPage, normalizedPageSize) = PagingParams.Normalize(page, pageSize);
        var (rows, matching, total) = await repository.GetPageAsync(
            new PendingAccountFilter(platformType, privileged, enabled, tracked, search, sort), normalizedPage, normalizedPageSize);
        Response.Headers["X-Total-Count"] = total.ToString();
        Response.Headers["X-Filtered-Count"] = matching.ToString();
        return Ok(rows);
    }

    /// <summary>The whole list as the page filters and sorts it, as CSV or Excel; audit-logged as a ReportExport.</summary>
    [HttpGet("export")]
    [Authorize(Policy = Permissions.ViewDiscoveredAccounts)]
    public async Task<IActionResult> Export([FromQuery] string? format, [FromQuery] string? platformType = null, [FromQuery] bool? privileged = null,
        [FromQuery] bool? enabled = null, [FromQuery] bool? tracked = null, [FromQuery] string? search = null, [FromQuery] string? sort = null)
    {
        var filter = new PendingAccountFilter(platformType, privileged, enabled, tracked, search, sort);
        var (_, matching, _) = await repository.GetPageAsync(filter, 1, 1);
        var parameters = new Dictionary<string, string?>
        {
            ["platformType"] = platformType, ["privileged"] = privileged?.ToString(), ["enabled"] = enabled?.ToString(),
            ["tracked"] = tracked?.ToString(), ["search"] = search, ["sort"] = sort
        };
        return await exportService.ExportAsync(this, ReportExports.PendingAccounts, format, parameters, matching, async _ =>
        {
            var (rows, _, _) = await repository.GetPageAsync(filter, 1, null);
            return ReportTable.From(ReportExports.PendingAccountColumns, rows);
        });
    }

    public sealed class TrackPendingAccountsRequest
    {
        public IReadOnlyList<int>? PendingAccountKeys { get; init; }
    }

    /// <summary>
    /// Tracks the chosen pending accounts in BlueTrack (at most 1,000 at a time), then links any that CyberArk already
    /// has, which moves them to Onboarded (usp_Link_FeedAccounts).
    /// </summary>
    [HttpPost("track")]
    [Authorize(Policy = Permissions.ManageDiscoveredAccounts)]
    public async Task<IActionResult> Track([FromBody] TrackPendingAccountsRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var keys = (request.PendingAccountKeys ?? []).Distinct().ToList();
        if (keys.Count is 0 or > MaxTrackAtOnce)
            return Problem(title: "Can't track these accounts", detail: "Choose 1 to 1,000 pending accounts.", statusCode: StatusCodes.Status400BadRequest);
        var tracked = await repository.TrackAsync(keys, user.DisplayName ?? "an admin");
        var (linked, _) = tracked > 0 ? await repository.LinkOnboardedAsync(user.UserKey) : (0, 0);
        await auditLogger.LogAsync("PendingAccountsTracked", user.UserKey, "pending_account", entityKey: null,
            detail: $"{tracked} pending account(s) tracked in BlueTrack ({keys.Count} chosen; the others were tracked already)"
                + (linked > 0 ? $"; {linked} already in CyberArk, so linked to it." : "."));
        return Ok(new { tracked, linked });
    }
}
