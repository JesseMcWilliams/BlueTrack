using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using BlueTrack.Api.Audit;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Controllers;

/// <summary>
/// D-443: program goals. Anyone with ViewDashboard sees them and where each stands (the Goals report, the Dashboard's
/// Goals card, Trends); ManageGoals creates, changes and deletes them, audited as FieldEdit on program_goal.
/// </summary>
[ApiController]
[Route("api/goals")]
[Authorize(Policy = Permissions.ViewDashboard)]
public sealed class ProgramGoalsController(ProgramGoalRepository repository, CurrentUserResolver currentUserResolver, AuditLogger auditLogger) : ControllerBase
{
    private const string AuditEntity = "program_goal";
    private const int MaxRangeDays = 3660;

    [HttpGet]
    public async Task<IActionResult> GetAll() => Ok(await repository.GetAllAsync());

    [HttpGet("{goalKey:int}")]
    public async Task<IActionResult> Get(int goalKey) =>
        await repository.GetAsync(goalKey) is { } goal ? Ok(goal) : NotFound();

    /// <summary>The goal's measure in each Trends period between from and to (by day or ISO week), for its chart on Trends.</summary>
    [HttpGet("{goalKey:int}/series")]
    public async Task<IActionResult> GetSeries(int goalKey, [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null, [FromQuery] string? granularity = null)
    {
        var end = to ?? DateOnly.FromDateTime(DateTime.Today);
        var start = from ?? end.AddDays(-89);
        if (start > end || end.DayNumber - start.DayNumber > MaxRangeDays) return Invalid("From must be on or before To, at most ten years apart.");
        var byWeek = string.Equals(granularity, TrendsRepository.Week, StringComparison.OrdinalIgnoreCase);
        if (granularity is not null && !byWeek && !string.Equals(granularity, TrendsRepository.Day, StringComparison.OrdinalIgnoreCase))
            return Invalid("granularity must be day or week.");

        var goal = await repository.GetAsync(goalKey);
        if (goal is null) return NotFound();
        return Ok(new GoalSeries
        {
            Goal = goal,
            Granularity = byWeek ? TrendsRepository.Week : TrendsRepository.Day,
            Points = await repository.GetSeriesAsync(goalKey, start, end, byWeek)
        });
    }

    [Authorize(Policy = Permissions.ManageGoals)]
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] SaveGoalRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var (goal, error) = await ValidateAsync(request);
        if (error is not null) return error;

        var key = await repository.InsertAsync(goal!, user.UserKey);
        if (key is null) return NameTaken();
        var created = (await repository.GetAsync(key.Value))!;
        await auditLogger.LogAsync("FieldEdit", user.UserKey, AuditEntity, key.Value.ToString(CultureInfo.InvariantCulture),
            detail: AuditLogger.ClipDetail($"Goal '{created.GoalName}' created"), fieldChanges: Changes(null, created));
        return StatusCode(StatusCodes.Status201Created, created);
    }

    [Authorize(Policy = Permissions.ManageGoals)]
    [HttpPut("{goalKey:int}")]
    public async Task<IActionResult> Update(int goalKey, [FromBody] SaveGoalRequest request)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var before = await repository.GetAsync(goalKey);
        if (before is null) return NotFound();
        var (goal, error) = await ValidateAsync(request);
        if (error is not null) return error;

        if (!await repository.UpdateAsync(goalKey, goal!, user.UserKey)) return NameTaken();
        var after = (await repository.GetAsync(goalKey))!;
        var changes = Changes(before, after);
        if (changes.Count > 0)
            await auditLogger.LogAsync("FieldEdit", user.UserKey, AuditEntity, goalKey.ToString(CultureInfo.InvariantCulture),
                detail: AuditLogger.ClipDetail($"Goal '{after.GoalName}' changed"), fieldChanges: changes);
        return Ok(after);
    }

    [Authorize(Policy = Permissions.ManageGoals)]
    [HttpDelete("{goalKey:int}")]
    public async Task<IActionResult> Delete(int goalKey)
    {
        var user = await currentUserResolver.ResolveAsync(User);
        if (user is null) return Unauthorized();
        var before = await repository.GetAsync(goalKey);
        if (before is null || !await repository.DeleteAsync(goalKey)) return NotFound();
        await auditLogger.LogAsync("FieldEdit", user.UserKey, AuditEntity, goalKey.ToString(CultureInfo.InvariantCulture),
            detail: AuditLogger.ClipDetail($"Goal '{before.GoalName}' deleted"), fieldChanges: Changes(before, null));
        return NoContent();
    }

    private ObjectResult Invalid(string detail) =>
        Problem(title: "Invalid goal", detail: detail, statusCode: StatusCodes.Status400BadRequest);

    private ObjectResult NameTaken() =>
        Problem(title: "Name in use", detail: "Another goal already has this name.", statusCode: StatusCodes.Status409Conflict);

    // The request, cleaned (trimmed text, only the key its measure uses), or the 400 that says what's wrong.
    private async Task<(SaveGoalRequest? Goal, ObjectResult? Error)> ValidateAsync(SaveGoalRequest request)
    {
        var name = request.GoalName?.Trim() ?? "";
        if (name.Length is 0 or > ProgramGoalRepository.MaxNameLength)
            return (null, Invalid($"A goal needs a name of up to {ProgramGoalRepository.MaxNameLength} characters."));
        var measure = ProgramGoalRepository.Measures.FirstOrDefault(m => string.Equals(m, request.Measure, StringComparison.OrdinalIgnoreCase));
        if (measure is null) return (null, Invalid("Measure must be Compliant, Stage or Status."));
        int? stageKey = measure == ProgramGoalRepository.Stage ? request.StageKey : null;
        int? statusKey = measure == ProgramGoalRepository.Status ? request.StatusKey : null;
        var businessUnit = string.IsNullOrWhiteSpace(request.BusinessUnit) ? null : request.BusinessUnit.Trim();
        if (businessUnit is { Length: > ProgramGoalRepository.MaxBusinessUnitLength })
            return (null, Invalid($"A business unit has up to {ProgramGoalRepository.MaxBusinessUnitLength} characters."));
        if (request.ApplicationKey is not null && businessUnit is not null)
            return (null, Invalid("A goal is for everything, one Application or one business unit, not both."));
        if (request.TargetPercent is not { } target || target <= 0 || target > 100 || decimal.Round(target, 1) != target)
            return (null, Invalid("The target is a percentage above 0 and up to 100, with at most one decimal place."));
        if (request.TargetDate is null) return (null, Invalid("A goal needs a target date."));

        var (stageExists, statusName, applicationExists) = await repository.CheckKeysAsync(stageKey, statusKey, request.ApplicationKey);
        if (measure == ProgramGoalRepository.Stage && (stageKey is null || !stageExists)) return (null, Invalid("Choose the Blueprint stage the goal counts."));
        if (measure == ProgramGoalRepository.Status && (statusKey is null || statusName is null)) return (null, Invalid("Choose the status the goal counts."));
        if (statusName is not null && ProgramGoalRepository.OutOfScopeStatuses.Contains(statusName))
            return (null, Invalid($"'{statusName}' accounts aren't in scope, so a goal can't count them."));
        if (request.ApplicationKey is not null && !applicationExists) return (null, Invalid("That Application doesn't exist."));

        return (new SaveGoalRequest
        {
            GoalName = name, Measure = measure, StageKey = stageKey, StatusKey = statusKey, ApplicationKey = request.ApplicationKey,
            BusinessUnit = businessUnit, TargetPercent = target, TargetDate = request.TargetDate
        }, null);
    }

    private static List<FieldChange> Changes(ProgramGoal? before, ProgramGoal? after)
    {
        List<FieldChange> changes = [];
        void Add(string field, Func<ProgramGoal, string?> value)
        {
            string? old = before is null ? null : value(before), now = after is null ? null : value(after);
            if (old != now) changes.Add(new FieldChange(field, old, now));
        }
        Add("GoalName", g => g.GoalName);
        Add("Measure", g => g.Measure);
        Add("StageKey", g => g.StageKey?.ToString(CultureInfo.InvariantCulture));
        Add("StatusKey", g => g.StatusKey?.ToString(CultureInfo.InvariantCulture));
        Add("ApplicationKey", g => g.ApplicationKey?.ToString(CultureInfo.InvariantCulture));
        Add("BusinessUnit", g => g.BusinessUnit);
        Add("TargetPercent", g => g.TargetPercent.ToString("0.0", CultureInfo.InvariantCulture));
        Add("TargetDate", g => g.TargetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        return changes;
    }
}
