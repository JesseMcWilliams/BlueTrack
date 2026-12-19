using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Audit;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;

namespace BlueTrack.Api.Controllers;

/// <summary>
/// D-414: Admin > Risk Score, Algorithm (moved from Global Application Configuration, so it needs ManageRiskScoreBands
/// like the rest of Risk Score) and Scores (every item that sets a base score, read-only, each edited on its own page).
/// </summary>
[ApiController]
[Authorize(Policy = Permissions.ManageRiskScoreBands)]
public sealed class RiskSettingsController(
    RiskDefaultsRepository repository,
    RiskScoreReportRepository riskScoreReportRepository,
    CurrentUserResolver currentUserResolver,
    AuditLogger auditLogger) : ControllerBase
{
    public const int MaxItemScores = 500;

    [HttpGet("api/admin/risk-score/algorithm")]
    public async Task<IActionResult> GetAlgorithm() =>
        Ok(new RiskAlgorithmSetting { ActiveRiskAlgorithm = await repository.GetActiveRiskAlgorithmAsync() });

    /// <summary>A change marks every score to recalculate (D-306) and is audited as before (FieldEdit on app_config).</summary>
    [HttpPut("api/admin/risk-score/algorithm")]
    public async Task<IActionResult> SaveAlgorithm([FromBody] RiskAlgorithmSetting request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        if (!RiskAlgorithms.All.Contains(request.ActiveRiskAlgorithm))
            return Problem(title: "Invalid risk algorithm", detail: $"The algorithm is one of: {string.Join(", ", RiskAlgorithms.All)}.",
                statusCode: StatusCodes.Status400BadRequest);

        var before = await repository.GetActiveRiskAlgorithmAsync();
        if (before == request.ActiveRiskAlgorithm) return Ok(new { activeRiskAlgorithm = before, rescore = false });
        await repository.SetActiveRiskAlgorithmAsync(request.ActiveRiskAlgorithm);
        await riskScoreReportRepository.MarkAllStaleAsync();
        await auditLogger.LogAsync("FieldEdit", user.UserKey, "app_config", entityKey: null,
            fieldChanges: [new FieldChange("ActiveRiskAlgorithm", before, request.ActiveRiskAlgorithm)]);
        return Ok(new { activeRiskAlgorithm = request.ActiveRiskAlgorithm, rescore = true });
    }

    /// <summary>Targets, Access Groups and discovery OUs (not Exclude ones) with their base score, highest first.</summary>
    [HttpGet("api/admin/risk-score/item-scores")]
    public async Task<IActionResult> ItemScores([FromQuery] string? kind = null, [FromQuery] string? search = null)
    {
        if (kind is not null && !ItemScoreKinds.All.Contains(kind))
            return Problem(title: "Invalid kind", detail: $"Kind is one of: {string.Join(", ", ItemScoreKinds.All)}.", statusCode: StatusCodes.Status400BadRequest);
        var (total, items) = await repository.GetItemScoresAsync(kind, string.IsNullOrWhiteSpace(search) ? null : search.Trim(), MaxItemScores);
        return Ok(new { total, max = MaxItemScores, items });
    }
}

public static class RiskAlgorithms
{
    public static readonly IReadOnlyList<string> All = ["DominantPlusTail", "CombinedExposure"];
}

public static class ItemScoreKinds
{
    public const string Target = "Target";
    public const string AccessGroup = "AccessGroup";
    public const string DiscoveryOu = "DiscoveryOu";
    public static readonly IReadOnlyList<string> All = [Target, AccessGroup, DiscoveryOu];
}

public sealed class RiskAlgorithmSetting
{
    public string ActiveRiskAlgorithm { get; init; } = "";
}
