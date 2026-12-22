using System.Net.Http.Json;
using BlueTrack.Api.Data;
using BlueTrack.Api.Models;
using BlueTrack.Api.Tests.Integration;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// D-438: the dashboard's filters (Application, business unit, Safe, owner; several values each) on KPI Summary,
/// Stage/Status Summary, Overdue / At-Risk, the Risk Exception list and the Accounts list. Three throwaway accounts:
/// 1 in Application A through its Safe, 2 in A by its own Application, 3 in B; 2 and 3 share a business unit.
/// </summary>
public class DashboardFiltersTests : IClassFixture<BlueTrackWebApplicationFactory>, IAsyncLifetime
{
    private readonly BlueTrackWebApplicationFactory _factory;
    private readonly string _tag = $"df{Guid.NewGuid():N}"[..12];
    private readonly CreatedRiskExceptions _created = new();
    private int _appA, _appB, _safe1, _safe2;
    private long _acc1, _acc2, _acc3;
    private string SalesUnit => $"Sales, East {_tag}";
    private string OpsUnit => $"Ops {_tag}";

    public DashboardFiltersTests(BlueTrackWebApplicationFactory factory) => _factory = factory;

    public async Task InitializeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        async Task<int> AppAsync(string code) => _created.AddApplication(await connection.QuerySingleAsync<int>(
            "INSERT INTO web.dim_application (ApplicationCode, ApplicationName) OUTPUT inserted.ApplicationKey VALUES (@code, @code)", new { code }));
        _appA = await AppAsync($"{_tag}A");
        _appB = await AppAsync($"{_tag}B");
        async Task<int> SafeAsync(string name, int? applicationKey) => await connection.QuerySingleAsync<int>(
            "INSERT INTO dbo.dim_safe (SourceSystemKey, SafeUrlId, SafeName, ApplicationKey) OUTPUT inserted.SafeKey VALUES (1, @name, @name, @applicationKey)", new { name, applicationKey });
        _safe1 = await SafeAsync($"{_tag}-S1", _appA);
        _safe2 = await SafeAsync($"{_tag}-S2", null);
        _acc1 = await AccountAsync(_safe1, null, SalesUnit, $"Zed Owner{_tag}", "2000-01-01");
        _acc2 = await AccountAsync(_safe2, _appA, OpsUnit, null, null);
        _acc3 = await AccountAsync(_safe2, _appB, OpsUnit, null, null);
    }

    public async Task DisposeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("DELETE FROM dbo.fact_account_progress_history WHERE AccountKey IN @keys", new { keys = new[] { _acc1, _acc2, _acc3 } });
        await _created.DeleteAsync();
        await connection.ExecuteAsync("DELETE FROM dbo.dim_safe WHERE SafeKey IN @keys", new { keys = new[] { _safe1, _safe2 } });
    }

    private async Task<long> AccountAsync(int safeKey, int? applicationKey, string businessUnit, string? owner, string? targetDate)
    {
        var name = $"{_tag}-{Guid.NewGuid():N}"[..30];
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var key = await connection.QuerySingleAsync<long>("""
            INSERT INTO dbo.fact_account (SourceSystemKey, SourceAccountId, AccountName, UserName, SafeKey, IsDeleted)
            OUTPUT inserted.AccountKey VALUES (1, @name, @name, @name, @safeKey, 0)
            """, new { name, safeKey });
        await connection.ExecuteAsync("""
            INSERT INTO dbo.fact_account_progress (AccountKey, CurrentStageKey, CurrentStatusKey, ApplicationKey, BusinessUnit, OwnerName, TargetRemediationDate)
            SELECT @key, (SELECT TOP (1) StageKey FROM dbo.dim_blueprint_stage ORDER BY StageOrder),
                   (SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = 'In Progress'), @applicationKey, @businessUnit, @owner, @targetDate
            """, new { key, applicationKey, businessUnit, owner, targetDate });
        return _created.AddAccount(key);
    }

    private HttpClient Viewer()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, "TestUser.Viewer");
        return client;
    }

    private static string Query(params (string Key, object Value)[] values) =>
        string.Join('&', values.Select(v => $"{v.Key}={Uri.EscapeDataString(v.Value.ToString()!)}"));

    private async Task<KpiSummary> KpiAsync(params (string, object)[] values) =>
        (await Viewer().GetFromJsonAsync<KpiSummary>($"/api/reports/kpi-summary?{Query(values)}"))!;

    [Fact]
    public async Task KpiSummary_CountsOnlyTheMatchingAccounts_AnyValueOfAList_AndEveryList()
    {
        var byApp = await KpiAsync(("application", _appA));
        Assert.Equal(2, byApp.TotalAccounts);   // Through the Safe (1) and the account's own Application (2).
        Assert.Equal(0, byApp.UntrackedAdCandidates);
        Assert.Equal(0, byApp.UntrackedDnaAccounts);
        Assert.Equal(3, (await KpiAsync(("application", _appA), ("application", _appB))).TotalAccounts);
        Assert.Equal(2, (await KpiAsync(("businessUnit", OpsUnit))).TotalAccounts);
        Assert.Equal(1, (await KpiAsync(("businessUnit", OpsUnit), ("application", _appA))).TotalAccounts);
        Assert.Equal(1, (await KpiAsync(("businessUnit", SalesUnit))).TotalAccounts);   // A comma in a unit's name.
        Assert.Equal(3, (await KpiAsync(("safe", _safe1), ("safe", _safe2))).TotalAccounts);
        Assert.Equal(1, (await KpiAsync(("owner", $"owner{_tag}"))).TotalAccounts);
    }

    [Fact]
    public async Task StageStatusSummary_KeepsEveryCell_AndCountsTheFilteredAccounts()
    {
        var all = (await Viewer().GetFromJsonAsync<List<StageStatusFunnelRow>>("/api/reports/stage-status-summary"))!;
        var filtered = (await Viewer().GetFromJsonAsync<List<StageStatusFunnelRow>>($"/api/reports/stage-status-summary?application={_appA}"))!;
        Assert.Equal(all.Count, filtered.Count);
        Assert.Equal(2, filtered.Sum(r => r.AccountCount));
    }

    [Fact]
    public async Task OverdueAtRisk_And_TheAccountsList_Follow_TheFilters()
    {
        var overdue = (await Viewer().GetFromJsonAsync<List<AccountProgressSummary>>($"/api/reports/overdue-at-risk?application={_appA}"))!;
        Assert.Equal([_acc1], overdue.Select(a => a.AccountKey));

        async Task<int> CountAsync(string query)
        {
            var response = await Viewer().GetAsync($"/api/account-progress?pageSize=1&{query}");
            response.EnsureSuccessStatusCode();
            return int.Parse(response.Headers.GetValues("X-Filtered-Count").Single());
        }
        Assert.Equal(2, await CountAsync($"application={_appA}"));
        Assert.Equal(2, await CountAsync(Query(("businessUnit", OpsUnit))));
        Assert.Equal(3, await CountAsync($"safe={_safe1}&safe={_safe2}"));
        Assert.Equal(1, await CountAsync($"safe={_safe1}"));   // A Safe's page, as before.
    }

    [Fact]
    public async Task RiskExceptions_MatchThroughTheirAccount_OrTheirApplication_WhenOnlyApplicationsAreChosen()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        foreach (var (accountKey, applicationKey) in new (long?, int?)[] { (_acc3, null), (null, _appB) })
        {
            _created.Add(await connection.QuerySingleAsync<int>("""
                INSERT INTO web.risk_exception (ExceptionID, AccountKey, ApplicationKey, Justification, ApprovedByName, ApprovalDate, ReviewDate, ExceptionStatusKey)
                OUTPUT inserted.ExceptionKey
                SELECT @id, @accountKey, @applicationKey, N'D-438 test', N'Test approver', '2020-01-01', '2099-01-01',
                       (SELECT ExceptionStatusKey FROM web.dim_exception_status WHERE StatusName = 'Active')
                """, new { id = $"{_tag}-{Guid.NewGuid():N}"[..30], accountKey, applicationKey }));
        }

        async Task<int> CountAsync(string query)
        {
            var response = await Viewer().GetAsync($"/api/risk-exceptions?pageSize=1&{query}");
            response.EnsureSuccessStatusCode();
            return int.Parse(response.Headers.GetValues("X-Filtered-Count").Single());
        }
        Assert.Equal(2, await CountAsync($"application={_appB}"));
        Assert.Equal(1, await CountAsync($"application={_appB}&{Query(("businessUnit", OpsUnit))}"));   // Not the Application-wide one.
        Assert.Equal(1, await CountAsync(Query(("businessUnit", OpsUnit))));
        Assert.Equal(0, await CountAsync($"application={_appA}"));
    }

    [Fact]
    public async Task FilterOptions_ListTheBusinessUnits_AndNameTheChosenSafes()
    {
        var options = (await Viewer().GetFromJsonAsync<ScopeFilterOptions>($"/api/reports/scope-filter-options?safe={_safe1}"))!;
        Assert.Contains(SalesUnit, options.BusinessUnits);
        Assert.Contains(OpsUnit, options.BusinessUnits);
        Assert.Contains(options.Applications, a => a.ApplicationKey == _appA);
        Assert.Equal([$"{_tag}-S1"], options.Safes.Select(s => s.SafeName));
    }

    // Step 14b: the snapshot 7 days ago, counted through today's Application.
    [Fact]
    public async Task KpiSummary_ComparesWithTheSnapshotDaysAgo_ThroughTodaysMembership()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var snapshotDate = await connection.QuerySingleAsync<DateTime>("""
            DECLARE @key INT = CAST(FORMAT(DATEADD(DAY, -7, GETDATE()), 'yyyyMMdd') AS INT);
            INSERT INTO dbo.fact_account_progress_history (SnapshotDateKey, AccountKey, StageKey, StatusKey)
            SELECT @key, a.AccountKey, (SELECT TOP (1) StageKey FROM dbo.dim_blueprint_stage ORDER BY StageOrder),
                   (SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = a.StatusName)
            FROM (VALUES (@acc1, N'Archived'), (@acc2, N'In Progress'), (@acc3, N'In Progress')) a (AccountKey, StatusName);
            SELECT FullDate FROM dbo.dim_date WHERE DateKey = @key;
            """, new { acc1 = _acc1, acc2 = _acc2, acc3 = _acc3 });

        var summary = await KpiAsync(("application", _appA), ("compare", 7));
        var earlier = Assert.IsType<KpiComparison>(summary.Comparison);
        Assert.Equal(DateOnly.FromDateTime(snapshotDate), earlier.SnapshotDate);
        Assert.Equal(7, earlier.Days);
        Assert.Equal(2, earlier.TotalAccounts);
        Assert.Equal(1, earlier.ArchivedAccounts);
        Assert.Equal(1, earlier.InScopeAccounts);
        Assert.Null((await KpiAsync(("application", _appA))).Comparison);   // Not asked for.

        var csv = ReportExportTests.ParseCsv(await Viewer().GetByteArrayAsync($"/api/reports/kpi-summary/export?format=csv&application={_appA}&compare=7"));
        var day = earlier.SnapshotDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(["KPI", "Count", "Percentage", $"Count on {day}", $"Percentage on {day}", "Change in count", "Change in percentage points"], csv[0]);
        var inScope = csv.Single(r => r[0] == "Accounts In Scope vs. All Accounts");
        Assert.Equal(["2 / 2", "100", "1 / 2", "50", "1", "50"], inScope.Skip(1));

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await Viewer().GetAsync("/api/reports/kpi-summary?compare=-1")).StatusCode);
    }

    [Fact]
    public async Task KpiBreakdown_CountsEachAccountOnce_ByApplicationOrBusinessUnit_AndExports()
    {
        async Task<List<KpiBreakdownRow>> BreakdownAsync(string query) =>
            (await Viewer().GetFromJsonAsync<List<KpiBreakdownRow>>($"/api/reports/kpi-breakdown?{query}"))!;

        var byApp = await BreakdownAsync($"safe={_safe1}&safe={_safe2}");
        Assert.Equal([(_appA.ToString(), $"{_tag}A", 2), (_appB.ToString(), $"{_tag}B", 1)], byApp.Select(r => (r.Key, r.Name, r.TotalAccounts)));
        Assert.All(byApp, r => Assert.Equal(r.TotalAccounts, r.InScopeAccounts));

        var byUnit = await BreakdownAsync($"by=businessUnit&application={_appA}&application={_appB}");
        Assert.Equal([(OpsUnit, 2), (SalesUnit, 1)], byUnit.Select(r => (r.Key!, r.TotalAccounts)));

        var csv = ReportExportTests.ParseCsv(await Viewer().GetByteArrayAsync($"/api/reports/kpi-breakdown/export?format=csv&safe={_safe1}&safe={_safe2}"));
        Assert.Equal(["Application", "All Accounts", "In Scope", "Onboarded", "Managed", "Compliant", "Archived", "% Compliant"], csv[0]);
        Assert.Equal([$"{_tag}A", "2", "2", "0", "0", "0", "0", "0"], csv[1]);

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await Viewer().GetAsync("/api/reports/kpi-breakdown?by=owner")).StatusCode);
    }

    [Fact]
    public void Create_TrimsDropsBlanksAndRepeats_AndKeepsAtMost200()
    {
        var filter = AccountScopeFilter.Create([3, 3, 0, -1], [" Ops ", "ops", "", null], Enumerable.Range(1, 300), "  ");
        Assert.Equal([3], filter.ApplicationKeys);
        Assert.Equal(["Ops"], filter.BusinessUnits);
        Assert.Equal(AccountScopeFilter.MaxValues, filter.SafeKeys.Count);
        Assert.Null(filter.Owner);
        Assert.True(AccountScopeFilter.None.IsEmpty);
        Assert.False(AccountScopeFilter.Create([1], null, null, null).HasAccountOnlyParts);
        Assert.True(AccountScopeFilter.Create(null, null, null, "x").HasAccountOnlyParts);
    }
}
