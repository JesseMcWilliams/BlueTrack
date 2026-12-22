using BlueTrack.Api.Data;
using Xunit;

namespace BlueTrack.Api.Tests.Unit;

/// <summary>D-443: a goal's pace, projected date and status from the latest snapshot and the one 4 weeks before.</summary>
public class GoalForecastTests
{
    private static readonly DateOnly Today = new(2026, 12, 22);
    private static ProgramGoalRepository.Snapshot At(int daysAgo, int goal, int inScope) => new(Today.AddDays(-daysAgo), inScope, goal);

    [Fact]
    public void OnTrack_WhenThePaceReachesTheTargetByItsDate()
    {
        // 25% to 50% in 4 weeks: 6.25 points a week, 50 more points take 8 weeks.
        var p = ProgramGoalRepository.Evaluate(100m, Today.AddDays(60), At(0, 2, 4), At(28, 1, 4));
        Assert.Equal("OnTrack", p.Status);
        Assert.Equal(50.0, p.CurrentPercent);
        Assert.Equal(25.0, p.BaselinePercent);
        Assert.Equal(6.25, p.PacePerWeek);
        Assert.InRange(p.ProjectedDate!.Value.DayNumber - Today.DayNumber, 55, 57);
    }

    [Fact]
    public void AtRisk_WhenTheProjectionIsLate_OrThereIsNoProgress()
    {
        Assert.Equal("AtRisk", ProgramGoalRepository.Evaluate(100m, Today.AddDays(30), At(0, 2, 4), At(28, 1, 4)).Status);

        var flat = ProgramGoalRepository.Evaluate(100m, Today.AddDays(300), At(0, 2, 4), At(28, 2, 4));
        Assert.Equal("AtRisk", flat.Status);
        Assert.Equal(0.0, flat.PacePerWeek);
        Assert.Null(flat.ProjectedDate);

        var falling = ProgramGoalRepository.Evaluate(80m, Today.AddDays(300), At(0, 1, 4), At(28, 2, 4));
        Assert.Equal("AtRisk", falling.Status);
        Assert.True(falling.PacePerWeek < 0);
    }

    [Fact]
    public void Met_NotEnoughHistory_AndNoData()
    {
        Assert.Equal("Met", ProgramGoalRepository.Evaluate(50m, Today.AddDays(-5), At(0, 2, 4), null).Status);
        Assert.Equal("NotEnoughHistory", ProgramGoalRepository.Evaluate(90m, Today.AddDays(30), At(0, 2, 4), null).Status);
        Assert.Equal("NoData", ProgramGoalRepository.Evaluate(90m, Today.AddDays(30), At(0, 0, 0), At(28, 0, 0)).Status);
        Assert.Equal("NoData", ProgramGoalRepository.Evaluate(90m, Today.AddDays(30), null, null).Status);
    }

    [Fact]
    public void ATargetDateThatHasPassed_WithoutTheTarget_IsAtRisk()
    {
        Assert.Equal("AtRisk", ProgramGoalRepository.Evaluate(100m, Today.AddDays(-1), At(0, 3, 4), At(28, 1, 4)).Status);
    }
}
