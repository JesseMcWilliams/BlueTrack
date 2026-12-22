using System.Text.Json;
using System.Text.RegularExpressions;

namespace BlueTrack.Api.Models;

/// <summary>
/// D-440: a saved view of a list: its address query (filters and sort; every value a list, so a filter with several
/// values fits) and, from step 15b, its columns. Shared views are visible to everyone; <see cref="CanEdit"/> says
/// whether the signed-in user may change or delete it (its owner, or an admin for a shared one).
/// </summary>
public sealed class SavedView
{
    public int SavedViewKey { get; init; }
    public string List { get; init; } = "";
    public string Name { get; init; } = "";
    public IReadOnlyDictionary<string, string[]> Query { get; init; } = new Dictionary<string, string[]>();
    public IReadOnlyList<string>? Columns { get; init; }
    public bool IsShared { get; init; }
    public string? OwnerName { get; init; }
    public bool IsMine { get; init; }
    public bool CanEdit { get; init; }
}

/// <summary>D-440: GET /api/saved-views?list=: the views the user sees on that list and the one it opens with.</summary>
public sealed record SavedViewList(IReadOnlyList<SavedView> Views, int? DefaultViewKey);

public sealed class SaveViewRequest
{
    public string? List { get; init; }
    public string? Name { get; init; }
    public Dictionary<string, string[]>? Query { get; init; }
    public List<string>? Columns { get; init; }
    public bool IsShared { get; init; }
}

public sealed class SetDefaultViewRequest
{
    public string? List { get; init; }
    public int? SavedViewKey { get; init; }
}

/// <summary>D-440: what a saved view may hold. Small on purpose: a view is a list's address, not data.</summary>
public static partial class SavedViewRules
{
    public static readonly IReadOnlySet<string> Lists = new HashSet<string>(StringComparer.Ordinal)
        { "accounts", "safes", "risk-exceptions", "targets", "access-groups" };

    public const int MaxNameLength = 100;
    public const int MaxViewsPerList = 50;
    private const int MaxQueryKeys = 30;
    private const int MaxValuesPerKey = 200;
    private const int MaxValueLength = 500;
    private const int MaxQueryJson = 4000;
    private const int MaxColumns = 60;
    private const int MaxColumnsJson = 2000;

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,39}$")]
    private static partial Regex KeyPattern();

    /// <summary>The query as stored (JSON), without the page number and empty values; or the reason it can't be saved.</summary>
    public static (string? Json, string? Error) QueryJson(Dictionary<string, string[]>? query)
    {
        var kept = new SortedDictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var (key, values) in query ?? [])
        {
            if (key == "page") continue;
            if (!KeyPattern().IsMatch(key)) return (null, $"'{key}' isn't a list filter.");
            var list = (values ?? []).Where(v => !string.IsNullOrEmpty(v)).ToArray();
            if (list.Length == 0) continue;
            if (list.Length > MaxValuesPerKey || list.Any(v => v.Length > MaxValueLength)) return (null, $"The '{key}' filter holds too much to save.");
            kept[key] = list;
        }
        if (kept.Count > MaxQueryKeys) return (null, "The view has too many filters to save.");
        var json = JsonSerializer.Serialize(kept);
        return json.Length > MaxQueryJson ? (null, "The view's filters are too long to save.") : (json, null);
    }

    public static (string? Json, string? Error) ColumnsJson(List<string>? columns)
    {
        if (columns is null) return (null, null);
        if (columns.Count > MaxColumns || columns.Any(c => c is null || !KeyPattern().IsMatch(c))) return (null, "The columns aren't the list's columns.");
        var json = JsonSerializer.Serialize(columns.Distinct(StringComparer.Ordinal));
        return json.Length > MaxColumnsJson ? (null, "Too many columns.") : (json, null);
    }

    public static Dictionary<string, string[]> ReadQuery(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, string[]>>(json) ?? [];

    public static List<string>? ReadColumns(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<List<string>>(json);
}
