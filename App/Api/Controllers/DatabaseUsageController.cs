using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using BlueTrack.Api.Reports;

namespace BlueTrack.Api.Controllers;

/// <summary>D-392: Admin > Database Usage, and its tables as an export, under ViewDeploymentInfo like Admin > Deployment.</summary>
[ApiController]
[Route("api/admin/database-usage")]
[Authorize(Policy = Permissions.ViewDeploymentInfo)]
public sealed class DatabaseUsageController(DatabaseUsageRepository repository, ReportExportService exportService) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get() => Ok(await repository.GetAsync());

    [HttpGet("export")]
    public async Task<IActionResult> Export([FromQuery] string? format) =>
        await exportService.ExportAsync(this, ReportExports.DatabaseUsage, format, ReportExportService.NoParameters,
            (await repository.GetAsync()).Tables, ReportExports.DatabaseUsageColumns);
}
