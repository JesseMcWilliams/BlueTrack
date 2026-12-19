using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using BlueTrack.Api.Reports;

namespace BlueTrack.Api.Controllers;

/// <summary>D-282: Reports > CyberArk Applications (AAM application IDs from Self-Hosted Direct), under ViewDashboard like the other reports.</summary>
[ApiController]
[Route("api/reports/cyberark-applications")]
[Authorize(Policy = Permissions.ViewDashboard)]
public sealed class CyberArkApplicationsController(SafeAccessRepository repository, ReportExportService exportService) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetAll() => Ok(await repository.GetApplicationsAsync());

    /// <summary>D-412: one application with the Safes it can retrieve from.</summary>
    [HttpGet("{key:int}")]
    public async Task<IActionResult> GetOne(int key) => await repository.GetApplicationAsync(key) is { } detail ? Ok(detail) : NotFound();

    /// <summary>D-419: the report as CSV or Excel; audit-logged as a ReportExport.</summary>
    [HttpGet("export")]
    public async Task<IActionResult> Export([FromQuery] string? format) =>
        await exportService.ExportAsync(this, ReportExports.CyberArkApplications, format, new Dictionary<string, string?>(),
            await repository.GetApplicationsAsync(), ReportExports.CyberArkApplicationsColumns);

    /// <summary>D-419: the Safes one application can retrieve from, as CSV or Excel.</summary>
    [HttpGet("{key:int}/safes/export")]
    public async Task<IActionResult> ExportSafes(int key, [FromQuery] string? format)
    {
        if (await repository.GetApplicationAsync(key) is not { } detail) return NotFound();
        var parameters = new Dictionary<string, string?> { ["appId"] = detail.Application.AppId };
        return await exportService.ExportAsync(this, ReportExports.CyberArkApplicationSafes, format, parameters, detail.Safes, ReportExports.CyberArkApplicationSafesColumns);
    }
}
