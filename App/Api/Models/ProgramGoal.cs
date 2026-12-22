namespace BlueTrack.Api.Models;

/// <summary>D-443: a program goal: a target share of the accounts in scope by a date, overall or for one Application
/// or one business unit; with where it stands (Progress) from the nightly snapshot.</summary>
public sealed class ProgramGoal
{
    public int GoalKey { get; init; }
    public required string GoalName { get; init; }
    /// <summary>Compliant (the KPI rule), Stage (at or past StageKey) or Status (StatusKey).</summary>
    public required string Measure { get; init; }
    public int? StageKey { get; init; }
    public string? StageName { get; init; }
    public int? StatusKey { get; init; }
    public string? StatusName { get; init; }
    public int? ApplicationKey { get; init; }
    public string? ApplicationName { get; init; }
    public string? BusinessUnit { get; init; }
    public decimal TargetPercent { get; init; }
    public DateOnly TargetDate { get; init; }
    public GoalProgress? Progress { get; set; }
}

/// <summary>
/// D-443: where a goal stands. Current is the latest snapshot; the pace is the change in percentage points per week
/// since the snapshot 4 weeks before it (or the first snapshot, when there are 1 to 4 weeks of them); the projected
/// date is when that pace reaches the target. Status: Met, OnTrack (projected on or before the target date), AtRisk
/// (after it, or no progress), NotEnoughHistory (under a week of snapshots) or NoData (nothing in scope).
/// </summary>
public sealed class GoalProgress
{
    public DateOnly? SnapshotDate { get; init; }
    public int InScopeAccounts { get; init; }
    public int GoalAccounts { get; init; }
    public double? CurrentPercent { get; init; }
    public DateOnly? BaselineDate { get; init; }
    public double? BaselinePercent { get; init; }
    public double? PacePerWeek { get; init; }
    public DateOnly? ProjectedDate { get; init; }
    public required string Status { get; init; }
}

public sealed class SaveGoalRequest
{
    public string? GoalName { get; init; }
    public string? Measure { get; init; }
    public int? StageKey { get; init; }
    public int? StatusKey { get; init; }
    public int? ApplicationKey { get; init; }
    public string? BusinessUnit { get; init; }
    public decimal? TargetPercent { get; init; }
    public DateOnly? TargetDate { get; init; }
}

/// <summary>D-443: a goal's measure in each Trends period (the period's snapshot), for its chart.</summary>
public sealed class GoalSeries
{
    public required ProgramGoal Goal { get; init; }
    public required string Granularity { get; init; }
    public required IReadOnlyList<GoalSeriesPoint> Points { get; init; }
}

public sealed record GoalSeriesPoint(DateOnly PeriodStart, DateOnly SnapshotDate, int InScopeAccounts, int GoalAccounts, double? Percent);
