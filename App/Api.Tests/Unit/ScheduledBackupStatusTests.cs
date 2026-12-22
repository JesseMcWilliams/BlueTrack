using BlueTrack.Api.Backups;
using Xunit;

namespace BlueTrack.Api.Tests.Unit;

/// <summary>D-434: when a scheduled backup counts as missing.</summary>
public class ScheduledBackupStatusTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

    private static ScheduledBackupStatus Status(string? time, DateTime? setAt, DateTime? succeeded, string? lastOutcome = null) =>
        new(time, setAt, succeeded, lastOutcome is null ? null : Now.AddHours(-1), lastOutcome, null);

    [Fact]
    public void NoBackupTime_IsNeverMissing() =>
        Assert.False(Status(null, Now.AddDays(-9), null).IsMissing(Now));

    [Fact]
    public void ALastSuccessWithin25Hours_IsNotMissing() =>
        Assert.False(Status("01:00", Now.AddDays(-9), Now.AddHours(-24.9)).IsMissing(Now));

    [Fact]
    public void ALastSuccessOver25HoursAgo_IsMissing() =>
        Assert.True(Status("01:00", Now.AddDays(-9), Now.AddHours(-25.1)).IsMissing(Now));

    [Fact]
    public void NeverRun_CountsFromWhenTheTimeWasSet()
    {
        Assert.False(Status("01:00", Now.AddHours(-2), null).IsMissing(Now));
        Assert.True(Status("01:00", Now.AddHours(-26), null).IsMissing(Now));
    }

    [Fact]
    public void ATimeSetAfterTheLastSuccess_CountsFromTheSetting() =>
        Assert.False(Status("01:00", Now.AddHours(-3), Now.AddDays(-30)).IsMissing(Now));

    [Fact]
    public void AFailedLastRun_IsReported_ButIsNotMissingWithin25Hours()
    {
        var status = Status("01:00", Now.AddDays(-9), Now.AddHours(-23), "Failed");
        Assert.True(status.LastRunFailed);
        Assert.False(status.IsMissing(Now));
    }
}
