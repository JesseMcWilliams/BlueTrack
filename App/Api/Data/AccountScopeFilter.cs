using System.Globalization;
using System.Text.Json;
using Dapper;

namespace BlueTrack.Api.Data;

/// <summary>
/// D-438: the query string of the dashboard's filters (Dashboard, KPI Summary, Stage/Status Summary, the Overdue /
/// At-Risk worklist and the exception worklists): <c>application=1&amp;application=2&amp;businessUnit=Sales&amp;safe=7&amp;owner=smith</c>.
/// Bound with [FromQuery], so each name may repeat.
/// </summary>
public sealed class ScopeFilterQuery
{
    public int[]? Application { get; init; }
    public string[]? BusinessUnit { get; init; }
    public int[]? Safe { get; init; }
    public string? Owner { get; init; }

    public AccountScopeFilter ToFilter(bool includeOwner = true) =>
        AccountScopeFilter.Create(Application, BusinessUnit, Safe, includeOwner ? Owner : null);
}

/// <summary>
/// D-438: which accounts the dashboard's filters select. Each list matches any of its values; the lists combine with
/// AND. An account is in an Application when its own Application (fact_account_progress.ApplicationKey) or its Safe's
/// is one of them (as Trends, D-221); in a business unit when its trimmed BusinessUnit equals one; in a Safe by
/// fact_account.SafeKey; and the owner text is "contains" on OwnerName. Membership is always today's.
/// </summary>
public sealed record AccountScopeFilter(IReadOnlyList<int> ApplicationKeys, IReadOnlyList<string> BusinessUnits, IReadOnlyList<int> SafeKeys, string? Owner)
{
    /// <summary>The most values a list keeps; more are ignored, so a long link can't make a huge query.</summary>
    public const int MaxValues = 200;

    public static readonly AccountScopeFilter None = new([], [], [], null);

    public static AccountScopeFilter Create(IEnumerable<int>? applicationKeys, IEnumerable<string?>? businessUnits, IEnumerable<int>? safeKeys, string? owner) => new(
        (applicationKeys ?? []).Where(k => k > 0).Distinct().Take(MaxValues).ToList(),
        (businessUnits ?? []).Select(b => b?.Trim()).Where(b => !string.IsNullOrEmpty(b)).Select(b => b!.Length > 200 ? b[..200] : b)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxValues).ToList(),
        (safeKeys ?? []).Where(k => k > 0).Distinct().Take(MaxValues).ToList(),
        string.IsNullOrWhiteSpace(owner) ? null : owner.Trim());

    public bool IsEmpty => ApplicationKeys.Count == 0 && BusinessUnits.Count == 0 && SafeKeys.Count == 0 && Owner is null;

    /// <summary>Business unit, Safe or owner: properties of an account, which an Application-wide exception doesn't have.</summary>
    public bool HasAccountOnlyParts => BusinessUnits.Count > 0 || SafeKeys.Count > 0 || Owner is not null;

    /// <summary>
    /// The condition on an account, for the aliases of its fact_account and fact_account_progress rows (AND it in). Uses
    /// @ScopeApps, @ScopeSafes (comma lists), @ScopeBusinessUnits (a JSON array, as a unit may hold a comma) and
    /// @ScopeOwner (a LIKE pattern): <see cref="AddTo"/>.
    /// </summary>
    public static string Sql(string fa, string fap) => $"""
        (@ScopeApps IS NULL OR {fap}.ApplicationKey IN (SELECT CAST(value AS INT) FROM STRING_SPLIT(@ScopeApps, ','))
             OR EXISTS (SELECT 1 FROM dbo.dim_safe scope_safe WHERE scope_safe.SafeKey = {fa}.SafeKey
                        AND scope_safe.ApplicationKey IN (SELECT CAST(value AS INT) FROM STRING_SPLIT(@ScopeApps, ','))))
         AND (@ScopeSafes IS NULL OR {fa}.SafeKey IN (SELECT CAST(value AS INT) FROM STRING_SPLIT(@ScopeSafes, ',')))
         AND (@ScopeBusinessUnits IS NULL OR LTRIM(RTRIM({fap}.BusinessUnit)) IN (SELECT LTRIM(RTRIM(value)) FROM OPENJSON(@ScopeBusinessUnits)))
         AND (@ScopeOwner IS NULL OR {fap}.OwnerName LIKE @ScopeOwner)
        """;

    /// <summary>
    /// The condition on a Risk Exception (alias re): one on an account matches through its account; one on a whole
    /// Application matches the Application filter by its Application, and never when business unit, Safe or owner is set.
    /// </summary>
    public static string ExceptionSql(string re) => $"""
        (@ScopeActive = 0
         OR ({re}.AccountKey IS NOT NULL AND EXISTS (
                SELECT 1 FROM dbo.fact_account scope_fa
                LEFT JOIN dbo.fact_account_progress scope_fap ON scope_fap.AccountKey = scope_fa.AccountKey
                WHERE scope_fa.AccountKey = {re}.AccountKey AND {Sql("scope_fa", "scope_fap")}))
         OR ({re}.AccountKey IS NULL AND @ScopeAccountOnly = 0
             AND {re}.ApplicationKey IN (SELECT CAST(value AS INT) FROM STRING_SPLIT(@ScopeApps, ','))))
        """;

    public void AddTo(DynamicParameters parameters)
    {
        parameters.Add("ScopeApps", ApplicationKeys.Count == 0 ? null : Csv(ApplicationKeys));
        parameters.Add("ScopeSafes", SafeKeys.Count == 0 ? null : Csv(SafeKeys));
        parameters.Add("ScopeBusinessUnits", BusinessUnits.Count == 0 ? null : JsonSerializer.Serialize(BusinessUnits));
        parameters.Add("ScopeOwner", Owner is null ? null : $"%{Owner.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]")}%");
        parameters.Add("ScopeActive", !IsEmpty);
        parameters.Add("ScopeAccountOnly", HasAccountOnlyParts);
    }

    /// <summary>The parameters on their own, plus <paramref name="others"/> (an anonymous object), for Dapper.</summary>
    public DynamicParameters Parameters(object? others = null)
    {
        var parameters = new DynamicParameters(others);
        AddTo(parameters);
        return parameters;
    }

    /// <summary>For an export's audit entry.</summary>
    public IEnumerable<KeyValuePair<string, string?>> AuditParameters()
    {
        if (ApplicationKeys.Count > 0) yield return new("application", Csv(ApplicationKeys));
        if (BusinessUnits.Count > 0) yield return new("businessUnit", string.Join("; ", BusinessUnits));
        if (SafeKeys.Count > 0) yield return new("safe", Csv(SafeKeys));
        if (Owner is not null) yield return new("owner", Owner);
    }

    private static string Csv(IEnumerable<int> keys) => string.Join(',', keys.Select(k => k.ToString(CultureInfo.InvariantCulture)));
}
