using System.Net;
using System.Net.Http.Json;
using BlueTrack.Api.Models;
using BlueTrack.Api.Tests.Integration;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>
/// D-443: program goals. ManageGoals (Analyst, Admin) creates, changes and deletes them; anyone with ViewDashboard sees
/// them with where they stand. A business unit of the test's own has four accounts: one compliant 4 weeks ago, two
/// today, so a 100% Compliant goal moves 6.25 points a week and reaches it in about 8 weeks.
/// </summary>
public class ProgramGoalsTests : IClassFixture<BlueTrackWebApplicationFactory>, IAsyncLifetime
{
    private readonly BlueTrackWebApplicationFactory _factory;
    private readonly string _tag = $"pg{Guid.NewGuid():N}"[..12];
    private readonly List<long> _accounts = [];

    public ProgramGoalsTests(BlueTrackWebApplicationFactory factory) => _factory = factory;

    private HttpClient Client(string user)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserHeaderName, user);
        return client;
    }

    public async Task InitializeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        for (var i = 0; i < 4; i++)
        {
            var key = await connection.QuerySingleAsync<long>(
                "INSERT INTO fact_account (SourceSystemKey, SourceAccountId, AccountName, IsDeleted) OUTPUT inserted.AccountKey VALUES (1, @id, 'ContractTest Goal Account', 0)",
                new { id = $"ContractTest_{Guid.NewGuid():N}" });
            _accounts.Add(key);
            // Compliant 4 weeks ago: the first; today: the first two.
            await connection.ExecuteAsync("""
                DECLARE @today DATE = CAST(GETDATE() AS DATE);
                DECLARE @compliantStage INT = (SELECT TOP 1 StageKey FROM dbo.dim_blueprint_stage WHERE StageOrder >= dbo.fn_MilestoneStageOrder(N'Compliant') ORDER BY StageOrder);
                DECLARE @firstStage INT = (SELECT TOP 1 StageKey FROM dbo.dim_blueprint_stage ORDER BY StageOrder);
                DECLARE @complete INT = (SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = 'Complete');
                DECLARE @inProgress INT = (SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = 'In Progress');
                INSERT INTO dbo.fact_account_progress (AccountKey, CurrentStageKey, CurrentStatusKey, BusinessUnit)
                VALUES (@a, @firstStage, @inProgress, N' ' + @bu + N' ');
                INSERT INTO dbo.fact_account_progress_history (SnapshotDateKey, AccountKey, StageKey, StatusKey)
                SELECT CONVERT(INT, FORMAT(DATEADD(DAY, -28, @today), 'yyyyMMdd')), @a,
                       CASE WHEN @i = 0 THEN @compliantStage ELSE @firstStage END, CASE WHEN @i = 0 THEN @complete ELSE @inProgress END
                UNION ALL
                SELECT CONVERT(INT, FORMAT(@today, 'yyyyMMdd')), @a,
                       CASE WHEN @i < 2 THEN @compliantStage ELSE @firstStage END, CASE WHEN @i < 2 THEN @complete ELSE @inProgress END;
                """, new { a = key, i, bu = _tag });
        }
    }

    public async Task DisposeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        await connection.ExecuteAsync("""
            DELETE FROM web.program_goal WHERE GoalName LIKE @tag;
            DELETE FROM dbo.fact_account_progress_history WHERE AccountKey IN @accounts;
            DELETE FROM dbo.fact_account_progress WHERE AccountKey IN @accounts;
            DELETE FROM fact_account WHERE AccountKey IN @accounts;
            """, new { tag = $"%{_tag}%", accounts = _accounts });
    }

    private object Body(string name, string measure = "Compliant", decimal target = 100m, int days = 60, int? stageKey = null, int? statusKey = null,
        int? applicationKey = null, string? businessUnit = "") => new
    {
        goalName = name,
        measure,
        stageKey,
        statusKey,
        applicationKey,
        businessUnit = businessUnit == "" ? _tag : businessUnit,
        targetPercent = target,
        targetDate = DateOnly.FromDateTime(DateTime.Today).AddDays(days)
    };

    [Fact]
    public async Task AGoal_ShowsWhereItStands_AndItsSeries()
    {
        var response = await Client("TestUser.Analyst").PostAsJsonAsync("/api/goals", Body($"All compliant {_tag}"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var goal = (await response.Content.ReadFromJsonAsync<ProgramGoal>())!;
        Assert.Equal(_tag, goal.BusinessUnit);   // trimmed

        var progress = goal.Progress!;
        Assert.Equal("OnTrack", progress.Status);
        Assert.Equal(4, progress.InScopeAccounts);
        Assert.Equal(2, progress.GoalAccounts);
        Assert.Equal(50.0, progress.CurrentPercent);
        Assert.Equal(25.0, progress.BaselinePercent);
        Assert.Equal(6.25, progress.PacePerWeek);
        Assert.InRange(progress.ProjectedDate!.Value.DayNumber - DateOnly.FromDateTime(DateTime.Today).DayNumber, 55, 57);

        // A Viewer sees it, on the list too.
        var viewer = Client("TestUser.Viewer");
        Assert.Contains((await viewer.GetFromJsonAsync<List<ProgramGoal>>("/api/goals"))!, g => g.GoalKey == goal.GoalKey && g.Progress!.Status == "OnTrack");

        var today = DateOnly.FromDateTime(DateTime.Today);
        var series = (await viewer.GetFromJsonAsync<GoalSeries>($"/api/goals/{goal.GoalKey}/series?from={today.AddDays(-30):yyyy-MM-dd}&to={today:yyyy-MM-dd}"))!;
        Assert.Equal("day", series.Granularity);
        var mine = series.Points.Where(p => p.SnapshotDate == today.AddDays(-28) || p.SnapshotDate == today).ToList();
        Assert.Equal([25.0, 50.0], mine.Select(p => p.Percent!.Value));
    }

    [Fact]
    public async Task StageAndStatusGoals_CountTheirOwnAccounts()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var firstStage = await connection.QuerySingleAsync<int>("SELECT TOP 1 StageKey FROM dbo.dim_blueprint_stage ORDER BY StageOrder");
        var inProgress = await connection.QuerySingleAsync<int>("SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = 'In Progress'");
        var analyst = Client("TestUser.Analyst");

        var stage = (await (await analyst.PostAsJsonAsync("/api/goals", Body($"Stage {_tag}", "Stage", 100m, stageKey: firstStage, statusKey: inProgress)))
            .Content.ReadFromJsonAsync<ProgramGoal>())!;
        Assert.Null(stage.StatusKey);   // only the measure's own key is kept
        Assert.Equal(4, stage.Progress!.GoalAccounts);
        Assert.Equal("Met", stage.Progress.Status);

        var status = (await (await analyst.PostAsJsonAsync("/api/goals", Body($"Status {_tag}", "Status", 10m, statusKey: inProgress)))
            .Content.ReadFromJsonAsync<ProgramGoal>())!;
        Assert.Equal(2, status.Progress!.GoalAccounts);
    }

    [Fact]
    public async Task OnlyManageGoals_ChangesGoals_AndChangesAreAuditedAndChecked()
    {
        var viewer = Client("TestUser.Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync("/api/goals", Body($"No {_tag}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client("TestUser.DoesNotExist").GetAsync("/api/goals")).StatusCode);

        var analyst = Client("TestUser.Analyst");
        var goal = (await (await analyst.PostAsJsonAsync("/api/goals", Body($"Edit {_tag}"))).Content.ReadFromJsonAsync<ProgramGoal>())!;
        Assert.Equal(HttpStatusCode.Conflict, (await analyst.PostAsJsonAsync("/api/goals", Body($"Edit {_tag}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync($"/api/goals/{goal.GoalKey}", Body($"Edit {_tag}", target: 90m))).StatusCode);

        var updated = await analyst.PutAsJsonAsync($"/api/goals/{goal.GoalKey}", Body($"Edit {_tag}", target: 90m));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(90m, (await updated.Content.ReadFromJsonAsync<ProgramGoal>())!.TargetPercent);

        await using (var connection = new SqlConnection(TestDatabase.ConnectionString))
        {
            var change = await connection.QuerySingleAsync<(string OldValue, string NewValue)>("""
                SELECT fc.OldValue, fc.NewValue FROM web.audit_field_change fc JOIN web.audit_event ae ON ae.AuditEventKey = fc.AuditEventKey
                WHERE ae.EntityName = 'program_goal' AND ae.EntityKey = @key AND fc.FieldName = 'TargetPercent' AND fc.OldValue IS NOT NULL
                """, new { key = goal.GoalKey.ToString() });
            Assert.Equal(("100.0", "90.0"), change);
        }

        foreach (var bad in new[]
        {
            Body("", "Compliant"),
            Body($"B1 {_tag}", "Other"),
            Body($"B2 {_tag}", "Stage"),
            Body($"B3 {_tag}", target: 0m),
            Body($"B4 {_tag}", target: 100.5m),
            Body($"B5 {_tag}", target: 50.25m),
            Body($"B6 {_tag}", applicationKey: 1),
            Body($"B7 {_tag}", applicationKey: 999999, businessUnit: null)
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await analyst.PostAsJsonAsync("/api/goals", bad)).StatusCode);
        }
        await using (var connection = new SqlConnection(TestDatabase.ConnectionString))
        {
            var excluded = await connection.QuerySingleAsync<int>("SELECT StatusKey FROM dbo.dim_progress_status WHERE StatusName = 'Risk Accepted / Excluded'");
            Assert.Equal(HttpStatusCode.BadRequest, (await analyst.PostAsJsonAsync("/api/goals", Body($"B8 {_tag}", "Status", statusKey: excluded))).StatusCode);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await analyst.DeleteAsync($"/api/goals/{goal.GoalKey}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/goals/{goal.GoalKey}")).StatusCode);
    }
}
