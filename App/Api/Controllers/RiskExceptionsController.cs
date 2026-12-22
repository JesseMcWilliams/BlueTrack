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
    AuditLogger auditLogger,
    AccountProgress.ExceptionAccountLinker accountLinker) : ControllerBase
{
    private const int MaxCommentLength = BulkActions.BulkActionRunner.MaxReasonLength;

    private bool Has(string permission) => User.HasClaim(PermissionClaimsTransformation.PermissionClaimType, permission);

    /// <summary>D-426: the approval worklist's status needs the signed-in user; every other status ignores it.</summary>
    private async Task<int?> UserKeyForStatusAsync(string? status) =>
        status == "AwaitingMe" ? (await currentUserResolver.ResolveAsync(User))?.UserKey ?? -1 : null;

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
        [FromQuery] int? pageSize = null,
        [FromQuery] Data.ScopeFilterQuery? scope = null)
    {
        var sortBy = SortParser.Parse(sort);
        var userKey = await UserKeyForStatusAsync(status);
        var filter = scope?.ToFilter();   // D-438: the dashboard's filters
        var results = await repository.GetListAsync(status, accountKey, scopeType, sortBy, page, pageSize, userKey: userKey, scope: filter);
        Response.Headers["X-Total-Count"] = (await repository.GetTotalCountAsync()).ToString();
        Response.Headers["X-Filtered-Count"] = (await repository.GetFilteredCountAsync(status, accountKey, scopeType, userKey, filter)).ToString();
        return Ok(results);
    }

    /// <summary>D-420: every exception the list's filters match, in its sort, as CSV or Excel; audit-logged as a ReportExport.</summary>
    [Authorize(Policy = Permissions.ViewDashboard)]
    [HttpGet("export")]
    public async Task<IActionResult> Export([FromServices] Reports.ReportExportService exportService, [FromQuery] string? format,
        [FromQuery] string? status = null, [FromQuery] long? accountKey = null, [FromQuery] string? scopeType = null, [FromQuery] string? sort = null,
        [FromQuery] Data.ScopeFilterQuery? scope = null)
    {
        var userKey = await UserKeyForStatusAsync(status);
        var filter = scope?.ToFilter() ?? Data.AccountScopeFilter.None;
        var matching = await repository.GetFilteredCountAsync(status, accountKey, scopeType, userKey, filter);
        var parameters = new Dictionary<string, string?> { ["status"] = status, ["accountKey"] = accountKey?.ToString(), ["scopeType"] = scopeType, ["sort"] = sort };
        foreach (var (key, value) in filter.AuditParameters()) parameters[key] = value;
        return await exportService.ExportAsync(this, Reports.ReportExports.RiskExceptions, format, parameters, matching, async limit =>
            Reports.ReportTable.From(Reports.ReportExports.RiskExceptionsColumns,
                await repository.GetListAsync(status, accountKey, scopeType, SortParser.Parse(sort), null, null, exportLimit: limit, userKey: userKey, scope: filter)));
    }

    /// <summary>Every currently-Active exception (requires ApproveExceptions, D-07). Kept for API callers; since D-426 the Approval Worklist reads GET ?status=AwaitingMe instead.</summary>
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
            var settings = await repository.GetApprovalSettingsAsync();
            detail.CanApprove = CanApprove(detail, user.UserKey) is null;
            detail.CanReject = CanReject(detail, user.UserKey) is null;
            detail.CanEdit = CanEdit(detail, user.UserKey, settings) is null;
            detail.CanApplyToAccount = await CanApplyToAccountAsync(detail, user.UserKey) is null;
        }

        return Ok(detail);
    }

    /// <summary>D-426: the approval settings the pages need (how many approvals a new exception needs; whether a rejected one can be resubmitted).</summary>
    [Authorize(Policy = Permissions.ViewDashboard)]
    [HttpGet("approval-settings")]
    public async Task<IActionResult> GetApprovalSettings() => Ok(await repository.GetApprovalSettingsAsync());

    // D-426: why the user can't do each action on this exception; null when they can. The pages read the same answers
    // (CanApprove, CanReject, CanEdit, CanApplyToAccount) to decide what to offer.
    private string? CanApprove(RiskExceptionDetail detail, int userKey) =>
        !Has(Permissions.ApproveExceptions) ? "Approving an exception needs the ApproveExceptions permission."
        : detail.StatusName != "Pending" ? $"This exception is {detail.StatusName}; only a Pending exception can be approved."
        : detail.RequestedBy == userKey ? "You requested this exception; someone else must approve it."
        : detail.Approvals.Any(a => a.ApprovedBy == userKey) ? "You have already approved this exception."
        : null;

    private string? CanReject(RiskExceptionDetail detail, int userKey) =>
        !Has(Permissions.ApproveExceptions) ? "Rejecting an exception needs the ApproveExceptions permission."
        : detail.StatusName != "Pending" ? $"This exception is {detail.StatusName}; only a Pending exception can be rejected."
        : detail.RequestedBy == userKey ? "You requested this exception; someone else must decide on it."
        : null;

    private const string NotRequesterOrApprover = "Only its requester or an approver can edit this exception.";

    private string? CanEdit(RiskExceptionDetail detail, int userKey, RiskExceptionApprovalSettings settings)
    {
        var isRequester = detail.RequestedBy == userKey && (Has(Permissions.RequestExceptions) || Has(Permissions.ApproveExceptions));
        if (!isRequester && !Has(Permissions.ApproveExceptions)) return NotRequesterOrApprover;
        if (detail.StatusName == "Pending") return null;
        if (detail.StatusName == "Rejected")
            return settings.RejectedCanResubmit ? null : "A rejected exception can't be resubmitted here; request a new one.";
        return $"This exception is {detail.StatusName}; only a Pending exception can be edited.";
    }

    private async Task<string?> CanApplyToAccountAsync(RiskExceptionDetail detail, int userKey)
    {
        if (detail.StatusName != "Active" || !detail.ApplyToAccountOnApproval || detail.AccountKey is null)
            return "This exception wasn't asked for from an account, or isn't Active.";
        if (!Has(Permissions.EditAccountProgress)) return "Setting an account's status needs the EditAccountProgress permission.";
        if (detail.RequestedBy != userKey && !Has(Permissions.ApproveExceptions)) return "Only its requester or an approver can apply it to the account.";
        return await accountLinker.IsLinkedAsync(detail.AccountKey.Value, detail.ExceptionKey) ? "The account is already linked to this exception." : null;
    }

    /// <summary>
    /// D-426: with RequestExceptions or ApproveExceptions. With approvals required (the setting, 1 to 3) the exception is
    /// Pending, needing that many; at 0 only an approver can create one, and it is Active at once (as before).
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateRiskExceptionRequest request)
    {
        var canApprove = Has(Permissions.ApproveExceptions);
        if (!canApprove && !Has(Permissions.RequestExceptions))
        {
            return Problem(title: "Permission needed", detail: "Requesting an exception needs the RequestExceptions or ApproveExceptions permission.",
                statusCode: StatusCodes.Status403Forbidden);
        }
        var settings = await repository.GetApprovalSettingsAsync();
        if (settings.ApprovalsRequired == 0 && !canApprove)
        {
            return Problem(title: "Approvals are turned off", detail: "No approval is required, so only an approver (ApproveExceptions) can create an exception.",
                statusCode: StatusCodes.Status403Forbidden);
        }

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

        var pending = settings.ApprovalsRequired > 0;
        var exceptionKey = await repository.CreateAsync(request, user.UserKey, settings.ApprovalsRequired, request.ApplyToAccount);

        await auditLogger.LogAsync(
            pending ? "ExceptionRequested" : "ExceptionApproved",
            user.UserKey,
            entityName: "risk_exception",
            entityKey: exceptionKey.ToString(),
            detail: $"Exception {(pending ? "requested" : "created")}, scoped to {(hasAccount ? $"AccountKey {request.AccountKey}" : $"ApplicationKey {request.ApplicationKey}")}"
                + (pending ? $"; needs {settings.ApprovalsRequired} approval{(settings.ApprovalsRequired == 1 ? "" : "s")}" : "")
                + (pending && hasAccount && request.ApplyToAccount ? "; sets the account to Risk Accepted / Excluded when approved" : ""),
            fieldChanges:
            [
                new FieldChange("Justification", null, request.Justification),
                new FieldChange("ReviewDate", null, request.ReviewDate.ToString("yyyy-MM-dd")),
                new FieldChange("ExternalTicketReference", null, request.ExternalTicketReference)
            ]);

        return CreatedAtAction(nameof(GetByKey), new { exceptionKey }, new { exceptionKey, statusName = pending ? "Pending" : "Active", approvalsRequired = settings.ApprovalsRequired });
    }

    /// <summary>
    /// D-426: changes a Pending exception's justification, review date and ticket (what it covers stays fixed), by its
    /// requester or an approver. Any edit clears its approvals. A Rejected one can be edited only when the setting
    /// allows resubmitting; the edit makes it Pending again.
    /// </summary>
    [HttpPut("{exceptionKey:int}")]
    public async Task<IActionResult> Edit(int exceptionKey, [FromBody] EditRiskExceptionRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Justification) || request.Justification.Length > 2000)
            return Problem(title: "Invalid exception", detail: "A justification is required (2000 characters or fewer).", statusCode: StatusCodes.Status400BadRequest);
        if (request.ExternalTicketReference?.Length > 200)
            return Problem(title: "Invalid exception", detail: "The external ticket reference must be 200 characters or fewer.", statusCode: StatusCodes.Status400BadRequest);
        if (request.ReviewDate == default)
            return Problem(title: "Invalid exception", detail: "Choose the review date.", statusCode: StatusCodes.Status400BadRequest);

        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var before = await repository.GetByKeyAsync(exceptionKey);
        if (before is null) return NotFound();
        var settings = await repository.GetApprovalSettingsAsync();
        if (CanEdit(before, user.UserKey, settings) is { } refusal)
        {
            // Not the requester or an approver: 403; otherwise the exception's status is why: 409.
            var forbidden = refusal == NotRequesterOrApprover;
            return Problem(title: "Can't edit", detail: refusal, statusCode: forbidden ? StatusCodes.Status403Forbidden : StatusCodes.Status409Conflict);
        }

        var cleared = await repository.EditAsync(exceptionKey, request, before.StatusName);
        if (cleared is null)
            return Problem(title: "Changed meanwhile", detail: "Someone decided on this exception while you were editing it. Reload it and try again.", statusCode: StatusCodes.Status409Conflict);

        List<FieldChange> changes = [];
        void AddIfChanged(string name, string? oldValue, string? newValue)
        {
            if (oldValue != newValue) changes.Add(new FieldChange(name, oldValue, newValue));
        }
        AddIfChanged("Justification", before.Justification, request.Justification);
        AddIfChanged("ReviewDate", before.ReviewDate.ToString("yyyy-MM-dd"), request.ReviewDate.ToString("yyyy-MM-dd"));
        AddIfChanged("ExternalTicketReference", before.ExternalTicketReference, request.ExternalTicketReference);
        AddIfChanged("StatusName", before.StatusName, "Pending");
        await auditLogger.LogAsync("ExceptionEdited", user.UserKey, entityName: "risk_exception", entityKey: exceptionKey.ToString(),
            detail: before.StatusName == "Rejected" ? $"Resubmitted after rejection; {cleared} approval(s) cleared" : $"{cleared} approval(s) cleared",
            fieldChanges: changes);
        return NoContent();
    }

    /// <summary>
    /// D-426: one approval of a Pending exception, from an approver who didn't request it and hasn't approved it. The
    /// approval that makes the number it needs makes it Active; if it was asked for from an account's page, the account
    /// is then set to Risk Accepted / Excluded with it, as its requester (refused, and reported, if someone else is
    /// editing the account: the exception's page then offers Apply to the account).
    /// </summary>
    [HttpPost("{exceptionKey:int}/approve")]
    [Authorize(Policy = Permissions.ApproveExceptions)]
    public async Task<IActionResult> Approve(int exceptionKey, [FromBody] RiskExceptionDecisionRequest? request)
    {
        var comment = string.IsNullOrWhiteSpace(request?.Comment) ? null : request.Comment.Trim();
        if (comment?.Length > MaxCommentLength)
            return Problem(title: "Invalid approval", detail: $"The comment must be {MaxCommentLength} characters or fewer.", statusCode: StatusCodes.Status400BadRequest);
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var before = await repository.GetByKeyAsync(exceptionKey);
        if (before is null) return NotFound();
        if (CanApprove(before, user.UserKey) is { } refusal)
            return Problem(title: "Can't approve", detail: refusal, statusCode: StatusCodes.Status409Conflict);

        var (result, error) = await ApproveOneAsync(before, comment, user.UserKey, bulk: false);
        return error is not null ? Problem(title: "Can't approve", detail: error, statusCode: StatusCodes.Status409Conflict) : Ok(result);
    }

    private async Task<(RiskExceptionApprovalResult? Result, string? Error)> ApproveOneAsync(RiskExceptionDetail before, string? comment, int userKey, bool bulk)
    {
        var outcome = await repository.ApproveAsync(before.ExceptionKey, userKey, comment);
        if (!outcome.Recorded) return (null, "Someone decided on this exception meanwhile. Reload it and try again.");

        await auditLogger.LogAsync("ExceptionApproved", userKey, entityName: "risk_exception", entityKey: before.ExceptionKey.ToString(),
            detail: (bulk ? "Bulk approve; " : "") + $"approval {outcome.ApprovalCount} of {outcome.ApprovalsRequired}",
            reason: comment,
            fieldChanges: outcome.BecameActive ? [new FieldChange("StatusName", "Pending", "Active")] : null);

        bool? applied = null;
        string? applyError = null;
        if (outcome.BecameActive && before.ApplyToAccountOnApproval && before.AccountKey is { } accountKey)
        {
            applyError = await accountLinker.LinkAsync(accountKey, before.ExceptionKey, before.RequestedBy ?? userKey,
                $"Applied on approval of {before.ExceptionID}");
            applied = applyError is null;
        }
        return (new RiskExceptionApprovalResult
        {
            StatusName = outcome.BecameActive ? "Active" : "Pending",
            ApprovalCount = outcome.ApprovalCount,
            ApprovalsRequired = outcome.ApprovalsRequired,
            AppliedToAccount = applied,
            ApplyError = applyError
        }, null);
    }

    /// <summary>D-426: rejects a Pending exception; a comment is required, stored on it and on the ExceptionRejected audit event.</summary>
    [HttpPost("{exceptionKey:int}/reject")]
    [Authorize(Policy = Permissions.ApproveExceptions)]
    public async Task<IActionResult> Reject(int exceptionKey, [FromBody] RiskExceptionDecisionRequest request)
    {
        var comment = request.Comment?.Trim();
        if (string.IsNullOrEmpty(comment) || comment.Length > MaxCommentLength)
            return Problem(title: "Invalid rejection", detail: $"A comment is required ({MaxCommentLength} characters or fewer).", statusCode: StatusCodes.Status400BadRequest);
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var before = await repository.GetByKeyAsync(exceptionKey);
        if (before is null) return NotFound();
        if (CanReject(before, user.UserKey) is { } refusal)
            return Problem(title: "Can't reject", detail: refusal, statusCode: StatusCodes.Status409Conflict);

        if (!await RejectOneAsync(before, comment, user.UserKey, bulk: false))
            return Problem(title: "Can't reject", detail: "Someone decided on this exception meanwhile. Reload it and try again.", statusCode: StatusCodes.Status409Conflict);
        return NoContent();
    }

    private async Task<bool> RejectOneAsync(RiskExceptionDetail before, string comment, int userKey, bool bulk)
    {
        if (!await repository.RejectAsync(before.ExceptionKey, userKey, RejectedByApprover, comment)) return false;
        await auditLogger.LogAsync("ExceptionRejected", userKey, entityName: "risk_exception", entityKey: before.ExceptionKey.ToString(),
            detail: bulk ? "Bulk reject" : null, reason: comment,
            fieldChanges: [new FieldChange("StatusName", "Pending", "Rejected")]);
        return true;
    }

    /// <summary>D-426: the reason stored on an exception an approver rejected (step 7 adds Expiration).</summary>
    public const string RejectedByApprover = "Rejected by approver";

    /// <summary>
    /// D-426: sets the account to Risk Accepted / Excluded with an Active exception asked for from its page, when that
    /// didn't happen on the final approval (someone was editing the account). By its requester or an approver, with
    /// EditAccountProgress; audited as theirs, under the account save rules (segregation of duties included).
    /// </summary>
    [HttpPost("{exceptionKey:int}/apply-to-account")]
    [Authorize(Policy = Permissions.EditAccountProgress)]
    public async Task<IActionResult> ApplyToAccount(int exceptionKey)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var before = await repository.GetByKeyAsync(exceptionKey);
        if (before is null) return NotFound();
        if (await CanApplyToAccountAsync(before, user.UserKey) is { } refusal)
            return Problem(title: "Can't apply", detail: refusal, statusCode: StatusCodes.Status409Conflict);
        if (await accountLinker.LinkAsync(before.AccountKey!.Value, exceptionKey, user.UserKey, $"Applied after the approval of {before.ExceptionID}") is { } error)
            return Problem(title: "Can't apply", detail: $"The account wasn't changed: {error}", statusCode: StatusCodes.Status409Conflict);
        return NoContent();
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
        var userKey = await UserKeyForStatusAsync(status);
        var matching = await repository.GetFilteredCountAsync(status, null, scopeType, userKey);
        var keys = matching > max ? [] : await repository.GetFilteredKeysAsync(status, scopeType, max, userKey);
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

    /// <summary>D-426: one approval from the signed-in user on each selected Pending exception; the rest are skipped and reported. The comment is optional.</summary>
    [HttpPost("bulk-approve")]
    [Authorize(Policy = Permissions.ApproveExceptions)]
    public async Task<IActionResult> BulkApprove([FromBody] BulkRiskExceptionDecisionRequest request, [FromServices] BulkActions.BulkActionRunner runner)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var comment = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim();
        var error = await runner.ValidateAsync(request.Keys);
        if (error is null && comment?.Length > MaxCommentLength) error = $"The comment must be {MaxCommentLength} characters or fewer.";
        if (error is not null) return Problem(title: "Invalid bulk approve", detail: error, statusCode: StatusCodes.Status400BadRequest);

        var result = await BulkActions.BulkActionRunner.RunAsync(request.Keys, async key =>
        {
            var before = await repository.GetByKeyAsync(key) ?? throw new BulkActions.BulkActionRunner.SkipException("Exception not found.");
            if (CanApprove(before, user.UserKey) is { } refusal) throw new BulkActions.BulkActionRunner.SkipException(refusal, before.ExceptionID);
            var (_, approveError) = await ApproveOneAsync(before, comment, user.UserKey, bulk: true);
            if (approveError is not null) throw new BulkActions.BulkActionRunner.SkipException(approveError, before.ExceptionID);
            return before.ExceptionID;
        });
        return Ok(result);
    }

    /// <summary>D-426: rejects each selected Pending exception; a comment is required and recorded on each one.</summary>
    [HttpPost("bulk-reject")]
    [Authorize(Policy = Permissions.ApproveExceptions)]
    public async Task<IActionResult> BulkReject([FromBody] BulkRiskExceptionDecisionRequest request, [FromServices] BulkActions.BulkActionRunner runner)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        if (await runner.ValidateAsync(request.Keys, reasonRequired: true, request.Comment) is { } error)
            return Problem(title: "Invalid bulk reject", detail: error, statusCode: StatusCodes.Status400BadRequest);

        var comment = request.Comment!.Trim();
        var result = await BulkActions.BulkActionRunner.RunAsync(request.Keys, async key =>
        {
            var before = await repository.GetByKeyAsync(key) ?? throw new BulkActions.BulkActionRunner.SkipException("Exception not found.");
            if (CanReject(before, user.UserKey) is { } refusal) throw new BulkActions.BulkActionRunner.SkipException(refusal, before.ExceptionID);
            if (!await RejectOneAsync(before, comment, user.UserKey, bulk: true))
                throw new BulkActions.BulkActionRunner.SkipException("Someone decided on it meanwhile.", before.ExceptionID);
            return before.ExceptionID;
        });
        return Ok(result);
    }
}
