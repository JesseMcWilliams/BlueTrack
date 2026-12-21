using System.Globalization;

namespace BlueTrack.Api.RiskExceptions;

/// <summary>
/// D-427: the "remind before the review date" setting (web.app_config.ExceptionReminderDays): a comma-separated
/// list of whole days, 0 (the review date itself) to <see cref="MaxDays"/>, at most <see cref="MaxCount"/> of them.
/// Stored normalized: distinct, largest first ("30,7,1"); empty means no reminders.
/// </summary>
public static class ExceptionReminderDays
{
    public const int MaxDays = 365;
    public const int MaxCount = 10;

    public static bool TryNormalize(string? text, out string normalized, out string? error)
    {
        normalized = "";
        error = null;
        var parts = (text ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var days = new SortedSet<int>(Comparer<int>.Create((a, b) => b.CompareTo(a)));
        foreach (var part in parts)
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var day) || day > MaxDays)
            {
                error = $"Reminder days must be whole numbers from 0 to {MaxDays}, separated by commas (for example 30, 7, 1). '{part}' isn't one.";
                return false;
            }
            days.Add(day);
        }
        if (days.Count > MaxCount)
        {
            error = $"Give at most {MaxCount} reminder days.";
            return false;
        }
        normalized = string.Join(",", days.Select(d => d.ToString(CultureInfo.InvariantCulture)));
        return true;
    }

    /// <summary>The stored list as numbers; a malformed value (only possible by editing the table) gives none.</summary>
    public static IReadOnlyList<int> Parse(string? stored) =>
        TryNormalize(stored, out var normalized, out _) && normalized.Length > 0
            ? normalized.Split(',').Select(d => int.Parse(d, CultureInfo.InvariantCulture)).ToList()
            : [];
}
