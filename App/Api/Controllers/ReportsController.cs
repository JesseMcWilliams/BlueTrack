using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.AdDiscovery;
using BlueTrack.Api.Audit;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using BlueTrack.Api.Models;
using BlueTrack.Api.Reports;

namespace BlueTrack.Api.Controllers;

[ApiController]
[Route("api/reports")]
[Authorize]
public sealed class ReportsController(
    ReportsRepository repository,
    RiskScoreReportRepository riskScoreReportRepository,
    RiskExceptionRepository riskExceptionRepository,
    DiscoveredAccountRepository discoveredAccountRepository,
    CurrentUserResolver currentUserResolver,
    DecommissionRepository decommissionRepository,
    ReportExportService exportService,
    TrendsRepository trendsRepository,
    AccountClassificationRepository classificationRepository,
    AccountClassificationService classificationService,
    AuditLogger auditLogger) : ControllerBase
{
    // D-220: each report's GET .../export?format=csv|xlsx sits beside it, under the
    // same policy, and takes the same filter/sort parameters the page sends.
    private static Dictionary<string, string?> Params(params (string Key, string? Value)[] values) =>
        values.ToDictionary(v => v.Key, v => v.Value);

    /// <summary>D-186: safes whose name matches the safe decommission pattern (not ignored safes). Same access as the other general reports.</summary>
    [Authorize(Policy = Permissions.ViewDashboard)]   // D-197: reading tracked data needs ViewDashboard, not just a sign-in
    [HttpGet("decom-safes")]
    public async Task<IActionResult> GetDecomSafes() => Ok(await decommissionRepository.GetSafesAsync());

    [Authorize(Policy = Permissions.ViewDashboard)]
    [HttpGet("decom-safes/export")]
    public async Task<IActionResult> ExportDecomSafes([FromQuery] string? format) =>
        await exportService.ExportAsync(this, ReportExports.DecomSafes, format, ReportExportService.NoParameters,
            await decommissionRepository.GetSafesAsync(), ReportExports.DecomSafesColumns);

    /// <summary>D-186: accounts in those safes, or whose name matches the account pattern, with any other safe holding the same account.</summary>
    [Authorize(Policy = Permissions.ViewDashboard)]   // D-197: reading tracked data needs ViewDashboard, not just a sign-in
    [HttpGet("decom-accounts")]
    public async Task<IActionResult> GetDecomAccounts() => Ok(await decommissionRepository.GetAccountsAsync());

    /// <summary>D-220: notDeletedOnly is the page's "Only accounts not yet deleted" box.</summary>
    [Authorize(Policy = Permissions.ViewDashboard)]
    [HttpGet("decom-accounts/export")]
    public async Task<IActionResult> ExportDecomAccounts([FromQuery] string? format, [FromQuery] bool notDeletedOnly = false)
    {
        var rows = await decommissionRepository.GetAccountsAsync();
        var shown = notDeletedOnly ? rows.Where(r => !r.IsDeleted).ToList() : rows;
        return await exportService.ExportAsync(this, ReportExports.DecomAccounts, format,
            Params(("notDeletedOnly", notDeletedOnly ? "true" : null)), shown, ReportExports.DecomAccountsColumns);
    }

    [Authorize(Policy = Permissions.ViewDashboard)]   // D-197: reading tracked data needs ViewDashboard, not just a sign-in
    [HttpGet("overdue-at-risk")]
    public async Task<IActionResult> GetOverdueAtRisk([FromQuery] ScopeFilterQuery scope)
    {
        var results = await repository.GetOverdueAtRiskListAsync(scope.ToFilter());   // D-438: the dashboard's filters
        return Ok(results);
    }

    [Authorize(Policy = Permissions.ViewDashboard)]
    [HttpGet("overdue-at-risk/export")]
    public async Task<IActionResult> ExportOverdueAtRisk([FromQuery] string? format, [FromQuery] ScopeFilterQuery scope) =>
        await exportService.ExportAsync(this, ReportExports.OverdueAtRisk, format, ScopeParams(scope.ToFilter()),
            await repository.GetOverdueAtRiskListAsync(scope.ToFilter()), ReportExports.OverdueAtRiskColumns);

    /// <summary>
    /// D-438: the dashboard filters' choices: every Application, the business units accounts use, and the names of the
    /// Safes in <paramref name="safe"/> (a link's chosen Safes; the Safe filter searches GET /api/safe-list).
    /// </summary>
    [Authorize(Policy = Permissions.ViewDashboard)]
    [HttpGet("scope-filter-options")]
    public async Task<IActionResult> GetScopeFilterOptions([FromQuery] int[]? safe) =>
        Ok(await repository.GetScopeFilterOptionsAsync(safe ?? []));

    private static Dictionary<string, string?> ScopeParams(AccountScopeFilter scope) => scope.AuditParameters().ToDictionary(p => p.Key, p => p.Value);

    [Authorize(Policy = Permissions.ViewDashboard)]   // D-197: reading tracked data needs ViewDashboard, not just a sign-in
    [HttpGet("stage-status-summary")]
    public async Task<IActionResult> GetStageStatusSummary([FromQuery] ScopeFilterQuery scope)
    {
        var results = await repository.GetStageStatusFunnelSummaryAsync(scope.ToFilter());
        return Ok(results);
    }

    /// <summary>D-220: exported as the page shows it -- a row per stage, a column per status, then Total.</summary>
    [Authorize(Policy = Permissions.ViewDashboard)]
    [HttpGet("stage-status-summary/export")]
    public async Task<IActionResult> ExportStageStatusSummary([FromQuery] string? format, [FromQuery] ScopeFilterQuery scope)
    {
        var table = ReportExports.StageStatusTable(await repository.GetStageStatusFunnelSummaryAsync(scope.ToFilter()));
        return await exportService.ExportAsync(this, ReportExports.StageStatusSummary, format, ScopeParams(scope.ToFilter()),
            table.Rows.Count, _ => Task.FromResult(table));
    }

    /// <summary>
    /// Gated by ConfirmReconciliation per D-56 -- found ungated while
    /// building frontend permission-aware UI (which needs the backend gate
    /// to actually exist before it means anything to hide the link).
    /// </summary>
    [HttpGet("reconciliation-review-queue")]
    [Authorize(Policy = Permissions.ConfirmReconciliation)]
    public async Task<IActionResult> GetReconciliationReviewQueue()
    {
        var results = await repository.GetReconciliationReviewQueueAsync();
        return Ok(results);
    }

    [HttpGet("reconciliation-review-queue/export")]
    [Authorize(Policy = Permissions.ConfirmReconciliation)]
    public async Task<IActionResult> ExportReconciliationReviewQueue([FromQuery] string? format) =>
        await exportService.ExportAsync(this, ReportExports.ReconciliationReview, format, ReportExportService.NoParameters,
            await repository.GetReconciliationReviewQueueAsync(), ReportExports.ReconciliationReviewColumns);

    /// <summary>
    /// D-145/D-147: Safe entitlements whose member ID matched no known user or
    /// group. D-232: only the unresolved ones unless showResolved, which adds
    /// those resolved by name, by hand or labelled external. Resolve/Undo are
    /// in EntitlementMemberResolutionController (ConfirmReconciliation).
    /// </summary>
    [Authorize(Policy = Permissions.ViewDashboard)]   // D-197: reading tracked data needs ViewDashboard, not just a sign-in
    [HttpGet("unresolved-entitlement-members")]
    public async Task<IActionResult> GetUnresolvedEntitlementMembers([FromQuery] bool showResolved = false)
    {
        var results = await repository.GetUnresolvedEntitlementMembersAsync(showResolved);
        return Ok(results);
    }

    [Authorize(Policy = Permissions.ViewDashboard)]
    [HttpGet("unresolved-entitlement-members/export")]
    public async Task<IActionResult> ExportUnresolvedEntitlementMembers([FromQuery] string? format, [FromQuery] bool showResolved = false) =>
        await exportService.ExportAsync(this, ReportExports.UnresolvedEntitlementMembers, format,
            Params(("showResolved", showResolved ? "true" : null)),
            await repository.GetUnresolvedEntitlementMembersAsync(showResolved), ReportExports.UnresolvedEntitlementMembersColumns);

    /// <summary>D-143: Total/In Scope/Onboarded/Managed/Compliant account counts. No specific permission required, matching Overdue/At-Risk and Stage/Status Summary above -- read-only, aggregate counts only, no account-level detail.</summary>
    [Authorize(Policy = Permissions.ViewDashboard)]   // D-197: reading tracked data needs ViewDashboard, not just a sign-in
    [HttpGet("kpi-summary")]
    public async Task<IActionResult> GetKpiSummary([FromQuery] ScopeFilterQuery scope, [FromQuery] int? compare = null)
    {
        if (InvalidCompare(compare) is { } invalid) return invalid;
        var result = await repository.GetKpiSummaryAsync(scope.ToFilter(), compare ?? 0);
        return Ok(result);
    }

    [Authorize(Policy = Permissions.ViewDashboard)]
    [HttpGet("kpi-summary/export")]
    public async Task<IActionResult> ExportKpiSummary([FromQuery] string? format, [FromQuery] ScopeFilterQuery scope, [FromQuery] int? compare = null)
    {
        if (InvalidCompare(compare) is { } invalid) return invalid;
        var table = ReportExports.KpiTable(await repository.GetKpiSummaryAsync(scope.ToFilter(), compare ?? 0));
        var audit = ScopeParams(scope.ToFilter());
        if (compare is > 0) audit["compare"] = compare.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return await exportService.ExportAsync(this, ReportExports.KpiSummary, format, audit,
            table.Rows.Count, _ => Task.FromResult(table));
    }

    /// <summary>D-438 (step 14b): compare with the snapshot this many days ago: 0 (none) to 366.</summary>
    private ObjectResult? InvalidCompare(int? compare) => compare is < 0 or > 366
        ? Problem(title: "Invalid comparison", detail: "Compare must be a number of days from 0 to 366.", statusCode: StatusCodes.Status400BadRequest)
        : null;

    /// <summary>D-438 (step 14b): the KPI counts per Application or business unit (by=application|businessUnit), with the dashboard filters.</summary>
    [Authorize(Policy = Permissions.ViewDashboard)]
    [HttpGet("kpi-breakdown")]
    public async Task<IActionResult> GetKpiBreakdown([FromQuery] ScopeFilterQuery scope, [FromQuery] string? by = null)
    {
        if (BreakdownBy(by) is not { } groupBy) return InvalidBreakdown();
        return Ok(await repository.GetKpiBreakdownAsync(groupBy, scope.ToFilter()));
    }

    [Authorize(Policy = Permissions.ViewDashboard)]
    [HttpGet("kpi-breakdown/export")]
    public async Task<IActionResult> ExportKpiBreakdown([FromQuery] string? format, [FromQuery] ScopeFilterQuery scope, [FromQuery] string? by = null)
    {
        if (BreakdownBy(by) is not { } groupBy) return InvalidBreakdown();
        var table = ReportExports.KpiBreakdownTable(groupBy, await repository.GetKpiBreakdownAsync(groupBy, scope.ToFilter()));
        var audit = ScopeParams(scope.ToFilter());
        audit["by"] = groupBy;
        return await exportService.ExportAsync(this, ReportExports.KpiBreakdown, format, audit,
            table.Rows.Count, _ => Task.FromResult(table));
    }

    private static string? BreakdownBy(string? by) =>
        string.IsNullOrEmpty(by) || string.Equals(by, ReportsRepository.ByApplication, StringComparison.OrdinalIgnoreCase) ? ReportsRepository.ByApplication
        : string.Equals(by, ReportsRepository.ByBusinessUnit, StringComparison.OrdinalIgnoreCase) ? ReportsRepository.ByBusinessUnit
        : null;

    private ObjectResult InvalidBreakdown() =>
        Problem(title: "Invalid breakdown", detail: "By must be application or businessUnit.", statusCode: StatusCodes.Status400BadRequest);

    /// <summary>D-101-105 Phase E: the new Risk Score report, gated by ViewRiskReport per the plan approved for D-119. D-124 Phase 3: page/pageSize add server-side paging; X-Filtered-Count is always equal to X-Total-Count here (no filter params on this report) but is still sent for consistency with the other five paginated endpoints.</summary>
    [HttpGet("risk-score")]
    [Authorize(Policy = Permissions.ViewRiskReport)]
    public async Task<IActionResult> GetRiskScoreReport([FromQuery] string? sort = null, [FromQuery] int? page = null, [FromQuery] int? pageSize = null)
    {
        var sortBy = SortParser.Parse(sort);
        var results = await riskScoreReportRepository.GetSummaryListAsync(sortBy, page, pageSize);
        Response.Headers["X-Total-Count"] = (await riskScoreReportRepository.GetTotalCountAsync()).ToString();
        Response.Headers["X-Filtered-Count"] = (await riskScoreReportRepository.GetFilteredCountAsync()).ToString();
        return Ok(results);
    }

    /// <summary>D-220: every row (all pages) in the page's sort order.</summary>
    [HttpGet("risk-score/export")]
    [Authorize(Policy = Permissions.ViewRiskReport)]
    public async Task<IActionResult> ExportRiskScoreReport([FromQuery] string? format, [FromQuery] string? sort = null) =>
        await exportService.ExportAsync(this, ReportExports.RiskScore, format, Params(("sort", sort)),
            await riskScoreReportRepository.GetFilteredCountAsync(),
            async limit => ReportTable.From(ReportExports.RiskScoreColumns,
                await riskScoreReportRepository.GetExportRowsAsync(SortParser.Parse(sort), limit)));

    [HttpGet("risk-score/{accountKey:long}/contributors")]
    [Authorize(Policy = Permissions.ViewRiskReport)]
    public async Task<IActionResult> GetRiskScoreContributors(long accountKey)
    {
        var results = await riskScoreReportRepository.GetContributorsAsync(accountKey);
        return Ok(results);
    }

    /// <summary>D-315: every account the report lists, for the bulk override's "Select all matching"; none when more than one bulk change may touch.</summary>
    [HttpGet("risk-score/keys")]
    [Authorize(Policy = Permissions.ViewRiskReport)]
    public async Task<IActionResult> GetRiskScoreKeys([FromServices] AppConfigRepository appConfigRepository)
    {
        var max = (await appConfigRepository.GetAsync()).BulkEditMaxAccounts;
        var matching = await riskScoreReportRepository.GetFilteredCountAsync();
        var keys = matching > max ? [] : await riskScoreReportRepository.GetKeysAsync(max);
        return Ok(new AccountProgressKeysResult { MatchingCount = matching, MaxAccounts = max, AccountKeys = keys });
    }

    /// <summary>Manual trigger for usp_RecalculateRiskScores -- it also runs automatically inside usp_RunFullLoad, this is just an immediate refresh.</summary>
    [HttpPost("risk-score/recalculate")]
    [Authorize(Policy = Permissions.ManageTargets)]   // D-198: it changes stored scores; a view permission isn't enough
    public async Task<IActionResult> RecalculateRiskScores()
    {
        await riskScoreReportRepository.RecalculateAllAsync();
        return NoContent();
    }

    /// <summary>
    /// Segregation-of-duties detective report (Option C): every historical
    /// case of the same user both approving a Risk Exception and linking it
    /// to an account, regardless of whether enforcement is (or ever was) on.
    /// </summary>
    [HttpGet("risk-exception-sod")]
    [Authorize(Policy = Permissions.ViewRiskExceptionSodReport)]
    public async Task<IActionResult> GetRiskExceptionSodReport()
    {
        var results = await riskExceptionRepository.GetSegregationOfDutiesViolationsAsync();
        return Ok(results);
    }

    [HttpGet("risk-exception-sod/export")]
    [Authorize(Policy = Permissions.ViewRiskExceptionSodReport)]
    public async Task<IActionResult> ExportRiskExceptionSodReport([FromQuery] string? format) =>
        await exportService.ExportAsync(this, ReportExports.RiskExceptionSod, format, ReportExportService.NoParameters,
            await riskExceptionRepository.GetSegregationOfDutiesViolationsAsync(), ReportExports.RiskExceptionSodColumns);

    /// <summary>AD Account Discovery feature (2026-09-16): real AD accounts not yet onboarded into CyberArk, matched against the Access Group inventory and risk-scored, gated by ViewDiscoveredAccounts. Defaults to Status='New' only -- Accept/Dismiss (below) move a row out of this default view without deleting it.</summary>
    [HttpGet("discovered-accounts")]
    [Authorize(Policy = Permissions.ViewDiscoveredAccounts)]
    public async Task<IActionResult> GetDiscoveredAccounts(
        [FromQuery] string? sort = null, [FromQuery] int? page = null, [FromQuery] int? pageSize = null, [FromQuery] string? accountClass = null, [FromQuery] bool dismissed = false,
        [FromQuery] string? foundBy = null, [FromQuery] int? newWithinDays = null, [FromQuery] bool notSeenInLastRun = false)
    {
        if (!TryParseClassFilter(accountClass, out var classFilter)) return ClassFilterProblem();
        if (DiscoveredAccountFilterProblem(foundBy, newWithinDays, notSeenInLastRun, out var filter) is { } problem) return problem;
        var sortBy = SortParser.Parse(sort);
        // UI review W5-4: dismissed=true shows the dismissed candidates (which can be restored) instead of the New ones.
        var status = dismissed ? "Dismissed" : "New";
        var results = await discoveredAccountRepository.GetListAsync(sortBy, page, pageSize, status, classFilter, filter);
        Response.Headers["X-Total-Count"] = (await discoveredAccountRepository.GetTotalCountAsync()).ToString();
        Response.Headers["X-Filtered-Count"] = (await discoveredAccountRepository.GetFilteredCountAsync(status, classFilter, filter)).ToString();
        return Ok(results);
    }

    /// <summary>D-220: every New row (all pages) in the page's sort order. D-233: and Class filter. D-385: and the discovery-by-OU filters.</summary>
    [HttpGet("discovered-accounts/export")]
    [Authorize(Policy = Permissions.ViewDiscoveredAccounts)]
    public async Task<IActionResult> ExportDiscoveredAccounts([FromQuery] string? format, [FromQuery] string? sort = null, [FromQuery] string? accountClass = null,
        [FromQuery] string? foundBy = null, [FromQuery] int? newWithinDays = null, [FromQuery] bool notSeenInLastRun = false)
    {
        if (!TryParseClassFilter(accountClass, out var classFilter)) return ClassFilterProblem();
        if (DiscoveredAccountFilterProblem(foundBy, newWithinDays, notSeenInLastRun, out var filter) is { } problem) return problem;
        return await exportService.ExportAsync(this, ReportExports.DiscoveredAccounts, format,
            Params(("sort", sort), ("accountClass", classFilter), ("foundBy", filter.FoundBy), ("newWithinDays", filter.NewWithinDays?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("notSeenInLastRun", notSeenInLastRun ? "true" : null)),
            await discoveredAccountRepository.GetFilteredCountAsync(accountClass: classFilter, filter: filter),
            async limit => ReportTable.From(ReportExports.DiscoveredAccountsColumns,
                await discoveredAccountRepository.GetExportRowsAsync(SortParser.Parse(sort), limit, accountClass: classFilter, filter: filter)));
    }

    /// <summary>D-385: Found by is Group, OU or Both; New in the last N days is 1 to 3650.</summary>
    private ObjectResult? DiscoveredAccountFilterProblem(string? foundBy, int? newWithinDays, bool notSeenInLastRun, out DiscoveredAccountFilter filter)
    {
        filter = new DiscoveredAccountFilter();
        string? canonical = null;
        if (!string.IsNullOrWhiteSpace(foundBy))
        {
            canonical = new[] { "Group", "OU", "Both" }.FirstOrDefault(v => string.Equals(v, foundBy.Trim(), StringComparison.OrdinalIgnoreCase));
            if (canonical is null) return Problem(title: "Invalid filter", detail: "Found by must be Group, OU or Both.", statusCode: StatusCodes.Status400BadRequest);
        }
        if (newWithinDays is < 1 or > 3650) return Problem(title: "Invalid filter", detail: "New in the last N days must be from 1 to 3650.", statusCode: StatusCodes.Status400BadRequest);
        filter = new DiscoveredAccountFilter(canonical, newWithinDays, notSeenInLastRun);
        return null;
    }

    private static bool TryParseClassFilter(string? value, out string? accountClass)
    {
        accountClass = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        accountClass = AccountClasses.Canonical(AccountClasses.All, value);
        return accountClass is not null;
    }

    private ObjectResult ClassFilterProblem() =>
        Problem(title: "Invalid class filter", detail: "Class must be Primary, Secondary, Admin, Service or Unknown.", statusCode: StatusCodes.Status400BadRequest);

    /// <summary>
    /// D-233: a discovered account's manual class and/or owner, kept across discovery runs (the discovery
    /// upsert never writes them); both null clears the override. Audited, then everything is reclassified
    /// (an override to or from Primary can change other accounts' owners).
    /// </summary>
    [HttpPut("discovered-accounts/{discoveredAccountKey:int}/classification")]
    [Authorize(Policy = Permissions.ManageDiscoveredAccounts)]
    public async Task<IActionResult> SaveDiscoveredAccountClassification(int discoveredAccountKey, [FromBody] SaveDiscoveredAccountClassificationRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        string? accountClass = null;
        if (!string.IsNullOrWhiteSpace(request.AccountClass))
        {
            accountClass = AccountClasses.Canonical(AccountClasses.All, request.AccountClass);
            if (accountClass is null) return ClassFilterProblem();
        }

        var owner = string.IsNullOrWhiteSpace(request.OwnerSamAccountName) ? null : request.OwnerSamAccountName.Trim();
        if (owner is not null && (owner.Length > 300 || owner.IndexOfAny(['\\', '@', '/', '(', ')', '*']) >= 0))
        {
            return Problem(title: "Invalid owner", detail: "Owner is the owner's sAMAccountName (no domain, 300 characters at most).", statusCode: StatusCodes.Status400BadRequest);
        }

        var (found, oldClass, oldOwner) = await classificationRepository.SaveOverrideAsync(discoveredAccountKey, accountClass, owner, user.UserKey);
        if (!found) return NotFound();

        await auditLogger.LogAsync("AccountClassification", user.UserKey, "discovered_account", discoveredAccountKey.ToString(),
            detail: accountClass is null && owner is null ? "Class/owner override cleared" : "Class/owner override set",
            fieldChanges:
            [
                new FieldChange("ClassOverride", oldClass, accountClass),
                new FieldChange("OwnerOverrideSamAccountName", oldOwner, owner)
            ]);
        await classificationService.ReclassifyAsync();
        return NoContent();
    }

    /// <summary>Which Access Groups a discovered account matched -- mirrors the Risk Score report's own per-account contributor drill-down.</summary>
    [HttpGet("discovered-accounts/{discoveredAccountKey:int}/access-groups")]
    [Authorize(Policy = Permissions.ViewDiscoveredAccounts)]
    public async Task<IActionResult> GetDiscoveredAccountAccessGroups(int discoveredAccountKey)
    {
        var results = await discoveredAccountRepository.GetMatchedAccessGroupsAsync(discoveredAccountKey);
        return Ok(results.Select(r => new { r.AccessGroupKey, r.GroupName }));
    }

    /// <summary>
    /// Requested directly (2026-09-16): moves a candidate into onboarding
    /// tracking -- a real dbo.fact_account/fact_account_progress row,
    /// immediately visible in the Account Progress list. Gated separately
    /// from ViewDiscoveredAccounts (ManageDiscoveredAccounts) since this
    /// writes real account inventory data, not just views a report --
    /// mirrors the ViewDeploymentInfo/TriggerBackup split.
    /// </summary>
    [HttpPost("discovered-accounts/{discoveredAccountKey:int}/accept")]
    [Authorize(Policy = Permissions.ManageDiscoveredAccounts)]
    public async Task<IActionResult> AcceptDiscoveredAccount(int discoveredAccountKey)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        var accountKey = await discoveredAccountRepository.AcceptAsync(discoveredAccountKey, user.UserKey);
        return Ok(new { accountKey });
    }

    /// <summary>UI review W5-4: undoes a dismiss; the candidate is New again.</summary>
    [HttpPost("discovered-accounts/{discoveredAccountKey:int}/restore")]
    [Authorize(Policy = Permissions.ManageDiscoveredAccounts)]
    public async Task<IActionResult> RestoreDiscoveredAccount(int discoveredAccountKey)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        await discoveredAccountRepository.RestoreAsync(discoveredAccountKey, user.UserKey);
        return NoContent();
    }

    /// <summary>False positive, or already onboarded (PossibleExistingAccountKey already flagged that) -- resolved with no dbo.fact_account write.</summary>
    [HttpPost("discovered-accounts/{discoveredAccountKey:int}/dismiss")]
    [Authorize(Policy = Permissions.ManageDiscoveredAccounts)]
    public async Task<IActionResult> DismissDiscoveredAccount(int discoveredAccountKey)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();

        await discoveredAccountRepository.DismissAsync(discoveredAccountKey, user.UserKey);
        return NoContent();
    }

    /// <summary>
    /// D-221: Reports > Trends -- accounts by stage, % complete (D-143's KPI rule) and
    /// accounts by risk level over time, from the daily snapshot table. from/to default
    /// to the last 90 days (server date); granularity day (default) or week. One series
    /// per period; see TrendsRepository.
    /// </summary>
    [Authorize(Policy = Permissions.ViewDashboard)]
    [HttpGet("trends")]
    public async Task<IActionResult> GetTrends(
        [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null, [FromQuery] string? granularity = null,
        [FromQuery] int? applicationKey = null, [FromQuery] int? safeKey = null)
    {
        var request = TrendsRequest.Validate(from, to, granularity, applicationKey, safeKey);
        if (request.Error is not null) return TrendsProblem(request.Error);
        return Ok(await trendsRepository.GetTrendsAsync(request.From, request.To, request.Granularity, applicationKey, safeKey));
    }

    /// <summary>D-221: the Trends page's Application and Safe lists.</summary>
    [Authorize(Policy = Permissions.ViewDashboard)]
    [HttpGet("trends/filter-options")]
    public async Task<IActionResult> GetTrendsFilterOptions() => Ok(await trendsRepository.GetFilterOptionsAsync());

    /// <summary>D-220/D-221: one row per period with every series' columns, same filters.</summary>
    [Authorize(Policy = Permissions.ViewDashboard)]
    [HttpGet("trends/export")]
    public async Task<IActionResult> ExportTrends(
        [FromQuery] string? format,
        [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null, [FromQuery] string? granularity = null,
        [FromQuery] int? applicationKey = null, [FromQuery] int? safeKey = null)
    {
        var request = TrendsRequest.Validate(from, to, granularity, applicationKey, safeKey);
        if (request.Error is not null) return TrendsProblem(request.Error);
        var table = ReportExports.TrendsTable(
            await trendsRepository.GetTrendsAsync(request.From, request.To, request.Granularity, applicationKey, safeKey));
        return await exportService.ExportAsync(this, ReportExports.Trends, format,
            Params(("from", request.From.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)),
                   ("to", request.To.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)),
                   ("granularity", request.Granularity),
                   ("applicationKey", applicationKey?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                   ("safeKey", safeKey?.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            table.Rows.Count, _ => Task.FromResult(table));
    }

    private ObjectResult TrendsProblem(string detail) =>
        Problem(title: "Invalid Trends request", detail: detail, statusCode: StatusCodes.Status400BadRequest);
}
