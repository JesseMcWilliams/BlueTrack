using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using BlueTrack.Api.Reports;

namespace BlueTrack.Api.Controllers;

/// <summary>D-390: Reports > Logon and Reconcile Accounts, and its export, under ViewDashboard like the other reports.</summary>
[ApiController]
[Route("api/reports/account-use")]
[Authorize(Policy = Permissions.ViewDashboard)]
public sealed class AccountUseReportController(AccountUseReportRepository repository, ReportExportService exportService) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get() => Ok(await repository.GetAsync());

    [HttpGet("export")]
    public async Task<IActionResult> Export([FromQuery] string? format) =>
        await exportService.ExportAsync(this, ReportExports.AccountUse, format, ReportExportService.NoParameters,
            await repository.GetAsync(), ReportExports.AccountUseColumns);
}
