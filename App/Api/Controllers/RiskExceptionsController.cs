using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Audit;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Controllers;

[ApiController]
[Route("api/risk-exceptions")]
[Authorize]
public sealed class RiskExceptionsController(
    RiskExceptionRepository repository,
    CurrentUserResolver currentUserResolver,
    AuditLogger auditLogger) : ControllerBase
{
    /// <summary>D-183: the Risk Exceptions import's CSV template (headers only).</summary>
    [HttpGet("import/template")]
    [Authorize(Policy = Permissions.ApproveExceptions)]
    public IActionResult GetImportTemplate() =>
        File(Encoding.UTF8.GetBytes(string.Join(',', Imports.RiskExceptionImportService.Columns) + "\r\n"), "text/csv", "risk-exceptions-template.csv");

    /// <summary>D-183: imports exceptions approved in another tool; see RiskExceptionImportService. Gated like creating an exception.</summary>
    [HttpPost("import")]
    [Authorize(Policy = Permissions.ApproveExceptions)]
    [RequestSizeLimit(30_000_000)]   // D-198: also outside IIS, whose default is ~30 MB
    public async Task<IActionResult> Import(IFormFile file, [FromServices] Imports.RiskExceptionImportService importService)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var rows = await RiskScoring.CsvFileReader.ReadRowsAsync(file.OpenReadStream());
        return Ok(await importService.ImportAsync(rows, user.UserKey));
    }

    /// <summary>D-42: stacked filters (status/accountKey/scopeType) plus multi-column sort. D-124 Phase 3: page/pageSize add server-side paging; X-Filtered-Count carries how many rows match the current filter, ignoring paging.</summary>
    [Authorize(Policy = Permissions.ViewDashboard)]   // D-197: reading tracked data needs ViewDashboard, not just a sign-in
    [HttpGet]
    public async Task<IActionResult> GetList(
        [FromQuery] string? status = null,
        [FromQuery] long? accountKey = null,
        [FromQuery] string? scopeType = null,
        [FromQuery] string? sort = null,
        [FromQuery] int? page = null,
        [FromQuery] int? pageSize = null)
    {
        var sortBy = SortParser.Parse(sort);
        var results = await repository.GetListAsync(status, accountKey, scopeType, sortBy, page, pageSize);
        Response.Headers["X-Total-Count"] = (await repository.GetTotalCountAsync()).ToString();
        Response.Headers["X-Filtered-Count"] = (await repository.GetFilteredCountAsync(status, accountKey, scopeType)).ToString();
        return Ok(results);
    }

    /// <summary>D-420: every exception the list's filters match, in its sort, as CSV or Excel; audit-logged as a ReportExport.</summary>
    [Authorize(Policy = Permissions.ViewDashboard)]
    [HttpGet("export")]
    public async Task<IActionResult> Export([FromServices] Reports.ReportExportService exportService, [FromQuery] string? format,
        [FromQuery] string? status = null, [FromQuery] long? accountKey = null, [FromQuery] string? scopeType = null, [FromQuery] string? sort = null)
    {
        var matching = await repository.GetFilteredCountAsync(status, accountKey, scopeType);
        var parameters = new Dictionary<string, string?> { ["status"] = status, ["accountKey"] = accountKey?.ToString(), ["scopeType"] = scopeType, ["sort"] = sort };
        return await exportService.ExportAsync(this, Reports.ReportExports.RiskExceptions, format, parameters, matching, async limit =>
            Reports.ReportTable.From(Reports.ReportExports.RiskExceptionsColumns,
                await repository.GetListAsync(status, accountKey, scopeType, SortParser.Parse(sort), null, null, exportLimit: limit)));
    }

    /// <summary>Approval worklist: every currently-Active exception (requires ApproveExceptions, D-07).</summary>
    [HttpGet("active")]
    [Authorize(Policy = Permissions.ApproveExceptions)]
    public async Task<IActionResult> GetActive()
    {
        return Ok(await repository.GetActiveAsync());
    }

    /// <summary>Overdue-review worklist: Active exceptions past ReviewDate (D-19).</summary>
    [Authorize(Policy = Permissions.ViewDashboard)]   // D-197: reading tracked data needs ViewDashboard, not just a sign-in
    [HttpGet("overdue-review")]
    public async Task<IActionResult> GetOverdueReview()
    {
        return Ok(await repository.GetOverdueReviewAsync());
    }

    /// <summary>
    /// UI review W3-4: the accounts an application-scoped exception covers (the first 200, with the full count in
    /// X-Total-Count). Empty for an account-scoped exception; 404 for an unknown one.
    /// </summary>
    [Authorize(Policy = Permissions.ViewDashboard)]
    [HttpGet("{exceptionKey:int}/accounts")]
    public async Task<IActionResult> GetCoveredAccounts(int exceptionKey)
    {
        var result = await repository.GetCoveredAccountsAsync(exceptionKey, 200);
        if (result is null) return NotFound();
        Response.Headers["X-Total-Count"] = result.Value.Total.ToString();
        return Ok(result.Value.Accounts);
    }

    [Authorize(Policy = Permissions.ViewDashboard)]   // D-197: reading tracked data needs ViewDashboard, not just a sign-in
    [HttpGet("{exceptionKey:int}")]
    public async Task<IActionResult> GetByKey(int exceptionKey)
    {
        var detail = await repository.GetByKeyAsync(exceptionKey);
        if (detail is null)
        {
            return NotFound();
        }

        var user = await currentUserResolver.ResolveAsync(User);
        if (user is not null)
        {
            await auditLogger.LogReadIfEnabledAsync(user.UserKey, "risk_exception", exceptionKey.ToString());
        }

        return Ok(detail);
    }

    [HttpPost]
    [Authorize(Policy = Permissions.ApproveExceptions)]
    public async Task<IActionResult> Create([FromBody] CreateRiskExceptionRequest request)
    {
        var hasAccount = request.AccountKey is not null;
        var hasApplication = request.ApplicationKey is not null;
        if (hasAccount == hasApplication)
        {
            // Exactly one must be set (D-18/Q-25) -- both or neither is invalid.
            return Problem(
                title: "Invalid exception scope",
                detail: "Exactly one of accountKey or applicationKey must be set.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null)
        {
            return Unauthorized();
        }

        var exceptionKey = await repository.CreateAsync(request, user.UserKey);

        await auditLogger.LogAsync(
            "ExceptionApproved",
            user.UserKey,
            entityName: "risk_exception",
            entityKey: exceptionKey.ToString(),
            detail: $"Exception created, scoped to {(hasAccount ? $"AccountKey {request.AccountKey}" : $"ApplicationKey {request.ApplicationKey}")}",
            fieldChanges:
            [
                new FieldChange("Justification", null, request.Justification),
                new FieldChange("ReviewDate", null, request.ReviewDate.ToString("yyyy-MM-dd")),
                new FieldChange("ExternalTicketReference", null, request.ExternalTicketReference)
            ]);

        return CreatedAtAction(nameof(GetByKey), new { exceptionKey }, new { exceptionKey });
    }

    /// <summary>Re-approval (workflow step 4): extends ReviewDate without changing status.</summary>
    [HttpPut("{exceptionKey:int}/extend-review")]
    [Authorize(Policy = Permissions.ApproveExceptions)]
    public async Task<IActionResult> ExtendReview(int exceptionKey, [FromBody] ExtendReviewRequest request)
    {
        var before = await repository.GetByKeyAsync(exceptionKey);
        if (before is null)
        {
            return NotFound();
        }

        if (before.StatusName != "Active")
        {
            return Problem(title: "Not active", detail: $"This exception is {before.StatusName}; only Active exceptions can be re-approved.",
                statusCode: StatusCodes.Status409Conflict);
        }

        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null)
        {
            return Unauthorized();
        }

        await repository.ExtendReviewAsync(exceptionKey, request.NewReviewDate);

        await auditLogger.LogAsync(
            "ExceptionReviewExtended",
            user.UserKey,
            entityName: "risk_exception",
            entityKey: exceptionKey.ToString(),
            fieldChanges: [new FieldChange("ReviewDate", before.ReviewDate.ToString("yyyy-MM-dd"), request.NewReviewDate.ToString("yyyy-MM-dd"))]);

        return NoContent();
    }

    /// <summary>Revocation (workflow step 4). D-190: a reason is required, recorded on the audit event.</summary>
    [HttpPut("{exceptionKey:int}/revoke")]
    [Authorize(Policy = Permissions.ApproveExceptions)]
    public async Task<IActionResult> Revoke(int exceptionKey, [FromBody] RevokeRiskExceptionRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > BulkActions.BulkActionRunner.MaxReasonLength)
        {
            return Problem(title: "Invalid revoke", detail: $"A reason is required ({BulkActions.BulkActionRunner.MaxReasonLength} characters or fewer).",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var before = await repository.GetByKeyAsync(exceptionKey);
        if (before is null)
        {
            return NotFound();
        }

        if (before.StatusName != "Active")
        {
            return Problem(title: "Not active", detail: $"This exception is already {before.StatusName}; only Active exceptions can be revoked.",
                statusCode: StatusCodes.Status409Conflict);
        }

        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null)
        {
            return Unauthorized();
        }

        await RevokeOneAsync(before, request.Reason.Trim(), user.UserKey, bulk: false);
        return NoContent();
    }

    private async Task RevokeOneAsync(RiskExceptionDetail before, string reason, int userKey, bool bulk)
    {
        await repository.RevokeAsync(before.ExceptionKey);
        await auditLogger.LogAsync(
            "ExceptionRevoked",
            userKey,
            entityName: "risk_exception",
            entityKey: before.ExceptionKey.ToString(),
            detail: bulk ? "Bulk revoke" : null,
            reason: reason,
            fieldChanges: [new FieldChange("StatusName", before.StatusName, "Revoked")]);
    }

    /// <summary>D-190: "Select all matching" for the list's bulk actions -- no keys if more match than the bulk limit.</summary>
    [HttpGet("keys")]
    [Authorize(Policy = Permissions.ApproveExceptions)]
    public async Task<IActionResult> GetMatchingKeys([FromQuery] string? status, [FromQuery] string? scopeType,
        [FromServices] BulkActions.BulkActionRunner runner)
    {
        var max = await runner.GetMaxItemsAsync();
        var matching = await repository.GetFilteredCountAsync(status, null, scopeType);
        var keys = matching > max ? [] : await repository.GetFilteredKeysAsync(status, scopeType, max);
        return Ok(new BulkKeysResult { MatchingCount = matching, MaxItems = max, Keys = keys });
    }

    /// <summary>D-190: a new review date for every selected Active exception (bulk re-approval), each audit-logged as a single extend is. No reason, as for a single extend.</summary>
    [HttpPost("bulk-extend-review")]
    [Authorize(Policy = Permissions.ApproveExceptions)]
    public async Task<IActionResult> BulkExtendReview([FromBody] BulkExtendReviewRequest request, [FromServices] BulkActions.BulkActionRunner runner)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var error = await runner.ValidateAsync(request.Keys);
        if (error is null && request.NewReviewDate == default) error = "Choose the new review date.";
        if (error is not null) return Problem(title: "Invalid bulk extend", detail: error, statusCode: StatusCodes.Status400BadRequest);

        var result = await BulkActions.BulkActionRunner.RunAsync(request.Keys, async key =>
        {
            var before = await repository.GetByKeyAsync(key) ?? throw new BulkActions.BulkActionRunner.SkipException("Exception not found.");
            if (before.StatusName != "Active") throw new BulkActions.BulkActionRunner.SkipException($"It's {before.StatusName}; only Active exceptions can be re-approved.", before.ExceptionID);
            await repository.ExtendReviewAsync(key, request.NewReviewDate);
            await auditLogger.LogAsync("ExceptionReviewExtended", user.UserKey, entityName: "risk_exception", entityKey: key.ToString(),
                detail: "Bulk extend review",
                fieldChanges: [new FieldChange("ReviewDate", before.ReviewDate.ToString("yyyy-MM-dd"), request.NewReviewDate.ToString("yyyy-MM-dd"))]);
            return before.ExceptionID;
        });
        return Ok(result);
    }

    /// <summary>D-190: revokes every selected Active exception; a reason is required and recorded on each one's audit event.</summary>
    [HttpPost("bulk-revoke")]
    [Authorize(Policy = Permissions.ApproveExceptions)]
    public async Task<IActionResult> BulkRevoke([FromBody] BulkRevokeRequest request, [FromServices] BulkActions.BulkActionRunner runner)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        if (await runner.ValidateAsync(request.Keys, reasonRequired: true, request.Reason) is { } error)
        {
            return Problem(title: "Invalid bulk revoke", detail: error, statusCode: StatusCodes.Status400BadRequest);
        }

        var reason = request.Reason.Trim();
        var result = await BulkActions.BulkActionRunner.RunAsync(request.Keys, async key =>
        {
            var before = await repository.GetByKeyAsync(key) ?? throw new BulkActions.BulkActionRunner.SkipException("Exception not found.");
            if (before.StatusName != "Active") throw new BulkActions.BulkActionRunner.SkipException($"It's already {before.StatusName}.", before.ExceptionID);
            await RevokeOneAsync(before, reason, user.UserKey, bulk: true);
            return before.ExceptionID;
        });
        return Ok(result);
    }
}
