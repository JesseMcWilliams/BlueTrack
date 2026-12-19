using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using BlueTrack.Api.Reports;

namespace BlueTrack.Api.Controllers;

/// <summary>
/// D-423: the Safes list (/safes). Under ViewDashboard, like a Safe's own page (GET /api/safes/{key});
/// GET /api/safes stays the Application Mapping page's list, under CurateApplicationMapping.
/// </summary>
[ApiController]
[Route("api/safe-list")]
[Authorize(Policy = Permissions.ViewDashboard)]
public sealed class SafeListController(SafeListRepository repository) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] string? search = null, [FromQuery] string? source = null,
        [FromQuery] string? policyResult = null, [FromQuery] bool unassigned = false, [FromQuery] int? applicationKey = null,
        [FromQuery] string? sort = null, [FromQuery] int? page = null, [FromQuery] int? pageSize = null)
    {
        if (Invalid(policyResult) is { } error) return error;
        var filter = new SafeListRepository.Filter(search, source, policyResult, unassigned, applicationKey);
        Response.Headers["X-Total-Count"] = (await repository.TotalCountAsync()).ToString();
        Response.Headers["X-Filtered-Count"] = (await repository.CountAsync(filter)).ToString();
        return Ok(await repository.GetAsync(filter, SortParser.Parse(sort), page, pageSize));
    }

    /// <summary>The Source filter's choices.</summary>
    [HttpGet("sources")]
    public async Task<IActionResult> GetSources() => Ok(await repository.GetSourcesAsync());

    /// <summary>Every Safe the list's filters match, in its sort, as CSV or Excel.</summary>
    [HttpGet("export")]
    public async Task<IActionResult> Export([FromServices] ReportExportService exportService, [FromQuery] string? format,
        [FromQuery] string? search = null, [FromQuery] string? source = null, [FromQuery] string? policyResult = null,
        [FromQuery] bool unassigned = false, [FromQuery] int? applicationKey = null, [FromQuery] string? sort = null)
    {
        if (Invalid(policyResult) is { } error) return error;
        var filter = new SafeListRepository.Filter(search, source, policyResult, unassigned, applicationKey);
        var parameters = new Dictionary<string, string?>
        {
            ["search"] = search, ["source"] = source, ["policyResult"] = policyResult,
            ["unassigned"] = unassigned ? "true" : null, ["applicationKey"] = applicationKey?.ToString(), ["sort"] = sort
        };
        return await exportService.ExportAsync(this, ReportExports.SafeList, format, parameters, await repository.CountAsync(filter), async limit =>
            ReportTable.From(ReportExports.SafeListColumns, await repository.GetAsync(filter, SortParser.Parse(sort), null, null, exportLimit: limit)));
    }

    private ObjectResult? Invalid(string? policyResult) =>
        string.IsNullOrWhiteSpace(policyResult) || SafeListRepository.PolicyResults.Contains(policyResult) ? null
            : Problem(title: "Invalid policy result", detail: $"Policy result must be one of {string.Join(", ", SafeListRepository.PolicyResults)}.",
                statusCode: StatusCodes.Status400BadRequest);
}
