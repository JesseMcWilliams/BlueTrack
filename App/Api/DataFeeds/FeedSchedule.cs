using System.Globalization;

namespace BlueTrack.Api.DataFeeds;

/// <summary>
/// D-181: parsing and checks for the data-feed schedule settings in
/// web.app_config -- the nightly run time, and the business hours inside
/// which Run now warns. Times are "HH:mm", server local time; days are
/// comma-separated three-letter English names ("Mon,Tue,Wed,Thu,Fri").
/// </summary>
public static class FeedSchedule
{
    private static readonly string[] DayNames = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];

    public static bool TryParseTime(string? value, out TimeOnly time) =>
        TimeOnly.TryParseExact(value?.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    /// <summary>Null if any entry isn't a three-letter day name; duplicates are ignored.</summary>
    public static IReadOnlySet<DayOfWeek>? TryParseDays(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var days = new HashSet<DayOfWeek>();
        foreach (var part in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var index = Array.FindIndex(DayNames, d => string.Equals(d, part, StringComparison.OrdinalIgnoreCase));
            if (index < 0) return null;
            days.Add((DayOfWeek)index);
        }
        return days.Count == 0 ? null : days;
    }

    /// <summary>
    /// Whether <paramref name="now"/> falls inside business hours: on one of
    /// the business days, at or after the start and before the end. An end
    /// at or before the start (an overnight window) isn't supported and
    /// means "never inside"; the settings page rejects it.
    /// </summary>
    public static bool IsWithinBusinessHours(DateTime now, string start, string end, string days)
    {
        if (!TryParseTime(start, out var startTime) || !TryParseTime(end, out var endTime) || endTime <= startTime) return false;
        var businessDays = TryParseDays(days);
        if (businessDays is null || !businessDays.Contains(now.DayOfWeek)) return false;
        var time = TimeOnly.FromDateTime(now);
        return time >= startTime && time < endTime;
    }

    /// <summary>The next moment at or after <paramref name="now"/> whose time of day is <paramref name="runTime"/>.</summary>
    public static DateTime NextRun(DateTime now, TimeOnly runTime)
    {
        var today = now.Date + runTime.ToTimeSpan();
        return today >= now ? today : today.AddDays(1);
    }

    /// <summary>
    /// Whether the daily <paramref name="runTime"/> fell in the window after
    /// <paramref name="after"/> up to and including <paramref name="upTo"/>.
    /// The background service checks this each time it wakes, with the
    /// previous wake time as <paramref name="after"/>, so a run time changed
    /// on the settings page takes effect without a restart, and a run time
    /// already past when the app starts doesn't fire until the next day.
    /// </summary>
    public static bool RunTimeFellBetween(DateTime after, DateTime upTo, TimeOnly runTime) =>
        NextRun(after.AddTicks(1), runTime) <= upTo;

    /// <summary>The most run times one feed can have (D-435).</summary>
    public const int MaxFeedTimes = 24;

    /// <summary>
    /// D-435: a feed's own run times ("04:00,13:00"), sorted, duplicates
    /// removed. Null if empty or if any entry isn't "HH:mm".
    /// </summary>
    public static IReadOnlyList<TimeOnly>? TryParseTimes(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var times = new SortedSet<TimeOnly>();
        foreach (var part in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!TryParseTime(part, out var time)) return null;
            times.Add(time);
        }
        return times.Count == 0 ? null : times.ToList();
    }

    /// <summary>D-435: the stored form of a feed's times ("04:00,13:00"), or null for none (the feed uses DataFeedRunTime).</summary>
    public static string? NormalizeTimes(string? value) =>
        TryParseTimes(value) is { } times ? string.Join(",", times.Select(t => t.ToString("HH:mm", CultureInfo.InvariantCulture))) : null;

    /// <summary>D-435: the stored form of a feed's days in week order ("Mon,Wed"), or null for none or all seven (every day).</summary>
    public static string? NormalizeDays(string? value)
    {
        var days = TryParseDays(value);
        if (days is null || days.Count == 7) return null;
        // Monday first, as the edit page shows them.
        return string.Join(",", Enumerable.Range(1, 7).Select(i => (DayOfWeek)(i % 7)).Where(days.Contains).Select(d => DayNames[(int)d]));
    }

    /// <summary>
    /// D-435: whether a feed with these run times and days fell due after
    /// <paramref name="after"/>, up to and including <paramref name="upTo"/>:
    /// some run time passed on a day the feed runs. <paramref name="days"/>
    /// null means every day. Like <see cref="RunTimeFellBetween"/>, the
    /// background service passes its previous wake time as <paramref name="after"/>.
    /// </summary>
    public static bool FeedFellDue(DateTime after, DateTime upTo, IReadOnlyList<TimeOnly> times, IReadOnlySet<DayOfWeek>? days)
    {
        foreach (var time in times)
        {
            // A long run can hold the service past midnight, so check every
            // occurrence in the window, not only the first.
            for (var due = NextRun(after.AddTicks(1), time); due <= upTo; due = due.AddDays(1))
            {
                if (days is null || days.Contains(due.DayOfWeek)) return true;
            }
        }
        return false;
    }

    /// <summary>D-435: the feed's next run at or after <paramref name="now"/>; null when <paramref name="days"/> is empty.</summary>
    public static DateTime? NextFeedRun(DateTime now, IReadOnlyList<TimeOnly> times, IReadOnlySet<DayOfWeek>? days)
    {
        DateTime? next = null;
        foreach (var time in times)
        {
            // Within eight days every day of the week comes round.
            var first = NextRun(now, time);
            for (var i = 0; i < 8; i++)
            {
                var due = first.AddDays(i);
                if (days is not null && !days.Contains(due.DayOfWeek)) continue;
                if (next is null || due < next) next = due;
                break;
            }
        }
        return next;
    }

    /// <summary>
    /// D-435: the run times a feed uses -- its own, or <paramref name="defaultRunTime"/>
    /// (DataFeedRunTime) when it has none. Empty when it has none and the default
    /// can't be read.
    /// </summary>
    public static IReadOnlyList<TimeOnly> EffectiveTimes(string? scheduleTimes, string? defaultRunTime) =>
        TryParseTimes(scheduleTimes) ?? (TryParseTime(defaultRunTime, out var runTime) ? [runTime] : []);

    /// <summary>D-435: validation messages for a feed's own schedule; empty when valid. Null or blank means "not set".</summary>
    public static IReadOnlyList<string> ValidateFeedSchedule(string? times, string? days)
    {
        var errors = new List<string>();
        if (!string.IsNullOrWhiteSpace(times))
        {
            var parsed = TryParseTimes(times);
            if (parsed is null) errors.Add("Run times must be times as HH:mm (24-hour), separated by commas.");
            else if (parsed.Count > MaxFeedTimes) errors.Add($"A feed can have at most {MaxFeedTimes} run times.");
        }
        if (!string.IsNullOrWhiteSpace(days) && TryParseDays(days) is null) errors.Add("Run days must be comma-separated day names, e.g. Mon,Wed,Fri.");
        if (days is not null && string.IsNullOrWhiteSpace(days)) errors.Add("Choose at least one day for the feed to run.");
        return errors;
    }

    /// <summary>Validation messages for the schedule settings in a save request; empty when valid. Null fields are skipped (unchanged).</summary>
    public static IReadOnlyList<string> Validate(string? runTime, int? retentionDays, string? start, string? end, string? days)
    {
        var errors = new List<string>();
        if (runTime is not null && !TryParseTime(runTime, out _)) errors.Add("DataFeedRunTime must be a time as HH:mm (24-hour).");
        if (retentionDays is not null && (retentionDays < 1 || retentionDays > 365)) errors.Add("DataFeedRunRetentionDays must be between 1 and 365.");
        TimeOnly startTime = default, endTime = default;
        var startOk = start is null || TryParseTime(start, out startTime);
        var endOk = end is null || TryParseTime(end, out endTime);
        if (!startOk) errors.Add("BusinessHoursStart must be a time as HH:mm (24-hour).");
        if (!endOk) errors.Add("BusinessHoursEnd must be a time as HH:mm (24-hour).");
        if (start is not null && end is not null && startOk && endOk && endTime <= startTime) errors.Add("BusinessHoursEnd must be later than BusinessHoursStart.");
        if (days is not null && TryParseDays(days) is null) errors.Add("BusinessDays must be comma-separated day names, e.g. Mon,Tue,Wed,Thu,Fri.");
        return errors;
    }
}
