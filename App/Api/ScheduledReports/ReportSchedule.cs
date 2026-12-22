namespace BlueTrack.Api.ScheduledReports;

/// <summary>
/// D-444: when a scheduled report next runs. Daily, weekly (a day of the week)
/// or monthly (a day 1-28, or 0 for the month's last day), at a time of day, in
/// server local time. A run that was missed (the server was down) runs once when
/// it comes back; the next time is worked out from then, so there is no catch-up.
/// </summary>
public static class ReportSchedule
{
    public const string Daily = "Daily";
    public const string Weekly = "Weekly";
    public const string Monthly = "Monthly";
    public static readonly IReadOnlyList<string> Frequencies = [Daily, Weekly, Monthly];

    /// <summary>The first run time strictly after <paramref name="after"/>.</summary>
    public static DateTime Next(DateTime after, string frequency, TimeOnly time, int? dayOfWeek, int? dayOfMonth)
    {
        var at = time.ToTimeSpan();
        switch (frequency)
        {
            case Daily:
            {
                var candidate = after.Date + at;
                return candidate > after ? candidate : candidate.AddDays(1);
            }
            case Weekly:
            {
                var day = dayOfWeek ?? throw new ArgumentException("A weekly schedule needs a day of the week.", nameof(dayOfWeek));
                for (var i = 0; i <= 7; i++)
                {
                    var date = after.Date.AddDays(i);
                    if ((int)date.DayOfWeek == day && date + at > after) return date + at;
                }
                throw new InvalidOperationException("Unreachable: a week always holds the day.");
            }
            case Monthly:
            {
                var day = dayOfMonth ?? throw new ArgumentException("A monthly schedule needs a day of the month.", nameof(dayOfMonth));
                var month = new DateTime(after.Year, after.Month, 1, 0, 0, 0, after.Kind);
                for (var i = 0; i < 3; i++)
                {
                    var first = month.AddMonths(i);
                    var date = first.AddDays((day == 0 ? DateTime.DaysInMonth(first.Year, first.Month) : day) - 1);
                    if (date + at > after) return date + at;
                }
                throw new InvalidOperationException("Unreachable: the next month always holds the day.");
            }
            default:
                throw new ArgumentException($"Unknown frequency '{frequency}'.", nameof(frequency));
        }
    }
}
