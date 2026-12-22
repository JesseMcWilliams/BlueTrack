using BlueTrack.Api.ScheduledReports;
using Xunit;

namespace BlueTrack.Api.Tests.Unit;

/// <summary>D-444: when a scheduled report next runs, who it may go to, and how a page's query is kept.</summary>
public class ScheduledReportRulesTests
{
    private static readonly TimeOnly SixThirty = new(6, 30);

    [Fact]
    public void Daily_IsTodayAtTheTime_OrTomorrowOnceItHasPassed()
    {
        Assert.Equal(new DateTime(2026, 12, 22, 6, 30, 0), ReportSchedule.Next(new DateTime(2026, 12, 22, 6, 0, 0), ReportSchedule.Daily, SixThirty, null, null));
        Assert.Equal(new DateTime(2026, 12, 23, 6, 30, 0), ReportSchedule.Next(new DateTime(2026, 12, 22, 6, 30, 0), ReportSchedule.Daily, SixThirty, null, null));
        Assert.Equal(new DateTime(2027, 1, 1, 6, 30, 0), ReportSchedule.Next(new DateTime(2026, 12, 31, 23, 0, 0), ReportSchedule.Daily, SixThirty, null, null));
    }

    [Fact]
    public void Weekly_IsTheNextOfThatDay_AWeekOnWhenTodaysTimeHasPassed()
    {
        // 2026-12-22 is a Tuesday (2).
        Assert.Equal(new DateTime(2026, 12, 22, 6, 30, 0), ReportSchedule.Next(new DateTime(2026, 12, 22, 1, 0, 0), ReportSchedule.Weekly, SixThirty, 2, null));
        Assert.Equal(new DateTime(2026, 12, 29, 6, 30, 0), ReportSchedule.Next(new DateTime(2026, 12, 22, 7, 0, 0), ReportSchedule.Weekly, SixThirty, 2, null));
        Assert.Equal(new DateTime(2026, 12, 27, 6, 30, 0), ReportSchedule.Next(new DateTime(2026, 12, 22, 7, 0, 0), ReportSchedule.Weekly, SixThirty, 0, null));
    }

    [Fact]
    public void Monthly_IsThatDay_OrTheLastDayForZero()
    {
        Assert.Equal(new DateTime(2027, 1, 15, 6, 30, 0), ReportSchedule.Next(new DateTime(2026, 12, 22, 7, 0, 0), ReportSchedule.Monthly, SixThirty, null, 15));
        Assert.Equal(new DateTime(2026, 12, 31, 6, 30, 0), ReportSchedule.Next(new DateTime(2026, 12, 22, 7, 0, 0), ReportSchedule.Monthly, SixThirty, null, 0));
        Assert.Equal(new DateTime(2027, 2, 28, 6, 30, 0), ReportSchedule.Next(new DateTime(2027, 1, 31, 7, 0, 0), ReportSchedule.Monthly, SixThirty, null, 0));
        Assert.Equal(new DateTime(2028, 2, 29, 6, 30, 0), ReportSchedule.Next(new DateTime(2028, 2, 1, 0, 0, 0), ReportSchedule.Monthly, SixThirty, null, 0));
    }

    [Fact]
    public void MailRetries_DoubleFromFiveMinutes_SixTimes_AndNeverReachTheNextRun()
    {
        var now = new DateTime(2026, 12, 22, 7, 0, 0);
        var farOff = now.AddDays(7);
        var waits = Enumerable.Range(0, 6).Select(done => ScheduledReportRunner.NextRetry(now, done, farOff)).ToList();
        Assert.Equal([5, 10, 20, 40, 80, 160], waits.Select(w => (int)(w.RetryAt!.Value - now).TotalMinutes));
        Assert.Equal([1, 2, 3, 4, 5, 6], waits.Select(w => w.RetryCount));
        Assert.Equal((null, 0), ScheduledReportRunner.NextRetry(now, 6, farOff));
        // The next scheduled run comes first: no retry, the run sends it.
        Assert.Equal((null, 0), ScheduledReportRunner.NextRetry(now, 3, now.AddMinutes(30)));
        Assert.NotNull(ScheduledReportRunner.NextRetry(now, 2, now.AddMinutes(30)).RetryAt);
    }

    [Fact]
    public void Domains_AreCleaned_AndABadOneIsRefused()
    {
        Assert.True(RecipientRules.TryNormalizeDomains(" Example.COM; @corp.example.org,example.com ", out var normalized, out _));
        Assert.Equal("example.com, corp.example.org", normalized);
        Assert.True(RecipientRules.TryNormalizeDomains("", out var empty, out _));
        Assert.Equal("", empty);
        Assert.False(RecipientRules.TryNormalizeDomains("example.com, not_a domain!", out _, out var error));
        Assert.Contains("not_a", error);
        Assert.False(RecipientRules.TryNormalizeDomains("localhost", out _, out _));
    }

    [Fact]
    public void Recipients_MustBeAllowedDomains_OrTheSubscribersOwnAddress()
    {
        string[] domains = ["example.com"];
        Assert.Null(RecipientRules.Check(["a@example.com", "B@Example.com"], domains, null));
        Assert.Null(RecipientRules.Check(["me@home.test"], [], "Me@Home.test"));
        Assert.Contains("isn't allowed", RecipientRules.Check(["a@sub.example.com"], domains, null));
        Assert.Contains("isn't allowed", RecipientRules.Check(["a@elsewhere.test"], [], "me@home.test"));
        Assert.Contains("doesn't know it", RecipientRules.Check(["a@elsewhere.test"], [], null));
        Assert.Contains("isn't an email address", RecipientRules.Check(["Someone <a@example.com>"], domains, null));
        Assert.Contains("at least one", RecipientRules.Check([], domains, null));
        Assert.Contains("up to 20", RecipientRules.Check(Enumerable.Range(0, 21).Select(i => $"u{i}@example.com").ToList(), domains, null));
        Assert.Equal(["a@example.com", "b@example.com"], RecipientRules.ParseRecipients("a@example.com; b@example.com,\nA@example.com"));
    }

    [Fact]
    public void Query_DropsFormat_KeepsRepeatedKeys_InAStableOrder()
    {
        Assert.Equal("a=1&b=x%20y&b=z", ReportRequestRunner.CleanQuery("?format=csv&b=x%20y&a=1&b=z"));
        Assert.Equal("", ReportRequestRunner.CleanQuery(null));
        Assert.Equal("", ReportRequestRunner.CleanQuery("FORMAT=xlsx"));
    }
}
