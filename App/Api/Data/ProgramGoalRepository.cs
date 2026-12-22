using System.Globalization;
using Dapper;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Data;

/// <summary>
/// D-443: program goals (web.program_goal) and where each stands, from the nightly snapshot
/// (dbo.fact_account_progress_history). In scope and Compliant are the KPI Summary's and Trends' rules; an account
/// counts under an Application through its Safe or its own Application (as Trends), and under a business unit by its
/// current BusinessUnit (today's membership, as the dashboard filters, D-438). The snapshot is read once for all goals:
/// grouped by stage, status, Applications and business unit, which is far fewer rows than accounts. Row-level security
/// on fact_account (D-429) applies, so a scoped user sees their own Safes' figures.
/// </summary>
public sealed class ProgramGoalRepository(IDbConnectionFactory connectionFactory)
{
    public const string Compliant = "Compliant";
    public const string Stage = "Stage";
    public const string Status = "Status";
    public static readonly IReadOnlyList<string> Measures = [Compliant, Stage, Status];
    // Statuses outside the KPI's "in scope" (D-298): a Status goal can't be one of them.
    public static readonly IReadOnlyList<string> OutOfScopeStatuses = ["Risk Accepted / Excluded", "Archived"];
    public const int PaceDays = 28;
    public const int MinHistoryDays = 7;
    public const int MaxNameLength = 200;
    public const int MaxBusinessUnitLength = 200;

    private const string SelectGoalsSql = """
        SELECT g.GoalKey, g.GoalName, g.Measure, g.StageKey, stg.StageName, g.StatusKey, sts.StatusName,
               g.ApplicationKey, app.ApplicationName, g.BusinessUnit, g.TargetPercent, g.TargetDate
        FROM web.program_goal g
        LEFT JOIN dbo.dim_blueprint_stage stg ON stg.StageKey = g.StageKey
        LEFT JOIN dbo.dim_progress_status sts ON sts.StatusKey = g.StatusKey
        LEFT JOIN web.dim_application app ON app.ApplicationKey = g.ApplicationKey
        """;

    // Fills @agg from the snapshots in @dates, then counts each goal in @goals per snapshot.
    private const string CountSql = """
        DECLARE @agg TABLE (SnapshotDateKey INT NOT NULL, StageOrder INT NOT NULL, StatusKey INT NOT NULL, InScope BIT NOT NULL,
                            IsCompliant BIT NOT NULL, SafeApplicationKey INT NULL, OwnApplicationKey INT NULL,
                            BusinessUnit NVARCHAR(200) NULL, AccountCount INT NOT NULL);
        INSERT INTO @agg
        SELECT h.SnapshotDateKey, stg.StageOrder, h.StatusKey,
               CASE WHEN ISNULL(sts.StatusName, '') NOT IN ('Risk Accepted / Excluded', 'Archived') THEN 1 ELSE 0 END,
               CASE WHEN stg.StageOrder >= dbo.fn_MilestoneStageOrder(N'Compliant') AND sts.StatusName = 'Complete' THEN 1 ELSE 0 END,
               ds.ApplicationKey, cur.ApplicationKey, NULLIF(LTRIM(RTRIM(cur.BusinessUnit)), N''), COUNT(*)
        FROM dbo.fact_account_progress_history h
        JOIN @dates dt ON dt.SnapshotDateKey = h.SnapshotDateKey
        JOIN dbo.fact_account fa ON fa.AccountKey = h.AccountKey
        LEFT JOIN dbo.dim_safe ds ON ds.SafeKey = fa.SafeKey
        LEFT JOIN dbo.fact_account_progress cur ON cur.AccountKey = fa.AccountKey
        JOIN dbo.dim_blueprint_stage stg ON stg.StageKey = h.StageKey
        JOIN dbo.dim_progress_status sts ON sts.StatusKey = h.StatusKey
        GROUP BY h.SnapshotDateKey, stg.StageOrder, h.StatusKey, sts.StatusName, ds.ApplicationKey, cur.ApplicationKey,
                 NULLIF(LTRIM(RTRIM(cur.BusinessUnit)), N'')
        OPTION (RECOMPILE);

        SELECT g.GoalKey, a.SnapshotDateKey,
               SUM(CASE WHEN a.InScope = 1 THEN a.AccountCount ELSE 0 END) AS InScopeAccounts,
               SUM(CASE WHEN a.InScope = 1 AND ((g.Measure = N'Compliant' AND a.IsCompliant = 1)
                                             OR (g.Measure = N'Stage' AND a.StageOrder >= gs.StageOrder)
                                             OR (g.Measure = N'Status' AND a.StatusKey = g.StatusKey))
                        THEN a.AccountCount ELSE 0 END) AS GoalAccounts
        FROM web.program_goal g
        JOIN @goals sel ON sel.GoalKey = g.GoalKey
        LEFT JOIN dbo.dim_blueprint_stage gs ON gs.StageKey = g.StageKey
        JOIN @agg a ON (g.ApplicationKey IS NULL OR a.SafeApplicationKey = g.ApplicationKey OR a.OwnApplicationKey = g.ApplicationKey)
                   AND (g.BusinessUnit IS NULL OR a.BusinessUnit = g.BusinessUnit)
        GROUP BY g.GoalKey, a.SnapshotDateKey;
        """;

    /// <summary>Every goal (or one), by target date then name, each with its progress.</summary>
    public async Task<IReadOnlyList<ProgramGoal>> GetAllAsync(int? goalKey = null)
    {
        using var connection = connectionFactory.Create();
        var goals = (await connection.QueryAsync<GoalRow>(
            SelectGoalsSql + " WHERE @GoalKey IS NULL OR g.GoalKey = @GoalKey ORDER BY g.TargetDate, g.GoalName, g.GoalKey",
            new { GoalKey = goalKey })).Select(r => r.ToModel()).ToList();
        if (goals.Count == 0) return goals;

        // The latest snapshot, and the one the pace starts from: the latest at least 4 weeks before it, or else the
        // first, when that is at least a week before it.
        var sql = """
            DECLARE @goals TABLE (GoalKey INT PRIMARY KEY);
            INSERT INTO @goals SELECT value FROM OPENJSON(@GoalKeys) WITH (value INT '$');
            DECLARE @latest INT = (SELECT MAX(SnapshotDateKey) FROM dbo.fact_account_progress_history);
            DECLARE @latestDate DATE = (SELECT FullDate FROM dbo.dim_date WHERE DateKey = @latest);
            DECLARE @baseline INT = (SELECT MAX(SnapshotDateKey) FROM dbo.fact_account_progress_history
                                     WHERE SnapshotDateKey <= CONVERT(INT, FORMAT(DATEADD(DAY, -@PaceDays, @latestDate), 'yyyyMMdd')));
            IF @baseline IS NULL
                SET @baseline = (SELECT MIN(SnapshotDateKey) FROM dbo.fact_account_progress_history
                                 HAVING MIN(SnapshotDateKey) <= CONVERT(INT, FORMAT(DATEADD(DAY, -@MinHistoryDays, @latestDate), 'yyyyMMdd')));
            DECLARE @dates TABLE (SnapshotDateKey INT PRIMARY KEY, SnapshotDate DATE NOT NULL);
            INSERT INTO @dates SELECT DateKey, FullDate FROM dbo.dim_date WHERE DateKey IN (@latest, @baseline);
            SELECT SnapshotDateKey, SnapshotDate, CAST(CASE WHEN SnapshotDateKey = @latest THEN 1 ELSE 0 END AS BIT) AS IsLatest FROM @dates;
            """ + CountSql;
        using var grid = await connection.QueryMultipleAsync(sql, new
        {
            GoalKeys = System.Text.Json.JsonSerializer.Serialize(goals.Select(g => g.GoalKey)),
            PaceDays,
            MinHistoryDays
        });
        var dates = (await grid.ReadAsync<(int SnapshotDateKey, DateTime SnapshotDate, bool IsLatest)>()).AsList();
        var counts = (await grid.ReadAsync<CountRow>()).ToLookup(c => c.GoalKey);
        var latest = dates.FirstOrDefault(d => d.IsLatest);
        var baseline = dates.FirstOrDefault(d => !d.IsLatest);

        foreach (var goal in goals)
        {
            Snapshot? At((int SnapshotDateKey, DateTime SnapshotDate, bool IsLatest) date)
            {
                if (date.SnapshotDateKey == 0) return null;
                var row = counts[goal.GoalKey].FirstOrDefault(c => c.SnapshotDateKey == date.SnapshotDateKey);
                return new Snapshot(DateOnly.FromDateTime(date.SnapshotDate), row?.InScopeAccounts ?? 0, row?.GoalAccounts ?? 0);
            }
            goal.Progress = Evaluate(goal.TargetPercent, goal.TargetDate, At(latest), At(baseline));
        }
        return goals;
    }

    public async Task<ProgramGoal?> GetAsync(int goalKey) => (await GetAllAsync(goalKey)).FirstOrDefault();

    /// <summary>The goal's measure at each period's snapshot in the range (Trends' periods: a day, or an ISO week's last snapshot).</summary>
    public async Task<IReadOnlyList<GoalSeriesPoint>> GetSeriesAsync(int goalKey, DateOnly from, DateOnly to, bool byWeek)
    {
        using var connection = connectionFactory.Create();
        var sql = """
            DECLARE @goals TABLE (GoalKey INT PRIMARY KEY);
            INSERT INTO @goals VALUES (@GoalKey);
            DECLARE @periods TABLE (SnapshotDateKey INT PRIMARY KEY, PeriodStart DATE NOT NULL, SnapshotDate DATE NOT NULL);
            INSERT INTO @periods (SnapshotDateKey, PeriodStart, SnapshotDate)
            SELECT MAX(d.DateKey), p.PeriodStart, MAX(d.FullDate)
            FROM (SELECT DISTINCT SnapshotDateKey FROM dbo.fact_account_progress_history
                  WHERE SnapshotDateKey BETWEEN @FromKey AND @ToKey) s
            JOIN dbo.dim_date d ON d.DateKey = s.SnapshotDateKey
            CROSS APPLY (SELECT CASE WHEN @IsWeek = 1
                                     THEN DATEADD(DAY, -(DATEDIFF(DAY, '19000101', d.FullDate) % 7), d.FullDate)
                                     ELSE d.FullDate END AS PeriodStart) p
            GROUP BY p.PeriodStart;
            DECLARE @dates TABLE (SnapshotDateKey INT PRIMARY KEY, SnapshotDate DATE NOT NULL);
            INSERT INTO @dates SELECT SnapshotDateKey, SnapshotDate FROM @periods;
            SELECT SnapshotDateKey, PeriodStart, SnapshotDate FROM @periods ORDER BY PeriodStart;
            """ + CountSql;
        using var grid = await connection.QueryMultipleAsync(sql, new
        {
            GoalKey = goalKey,
            FromKey = DateKey(from),
            ToKey = DateKey(to),
            IsWeek = byWeek
        });
        var periods = (await grid.ReadAsync<(int SnapshotDateKey, DateTime PeriodStart, DateTime SnapshotDate)>()).AsList();
        var counts = (await grid.ReadAsync<CountRow>()).ToDictionary(c => c.SnapshotDateKey);
        return periods.Select(p =>
        {
            counts.TryGetValue(p.SnapshotDateKey, out var c);
            int inScope = c?.InScopeAccounts ?? 0, goalAccounts = c?.GoalAccounts ?? 0;
            return new GoalSeriesPoint(DateOnly.FromDateTime(p.PeriodStart), DateOnly.FromDateTime(p.SnapshotDate), inScope, goalAccounts,
                Round(Percent(goalAccounts, inScope)));
        }).ToList();
    }

    public sealed record Snapshot(DateOnly Date, int InScopeAccounts, int GoalAccounts);

    /// <summary>Where a goal stands, from the latest snapshot and the one the pace starts from (see GoalProgress).</summary>
    public static GoalProgress Evaluate(decimal targetPercent, DateOnly targetDate, Snapshot? latest, Snapshot? baseline)
    {
        var current = latest is null ? null : Percent(latest.GoalAccounts, latest.InScopeAccounts);
        if (latest is null || current is null)
            return new GoalProgress { SnapshotDate = latest?.Date, Status = "NoData" };

        var target = (double)targetPercent;
        var basePercent = baseline is null ? null : Percent(baseline.GoalAccounts, baseline.InScopeAccounts);
        double? pace = null;
        if (baseline is not null && basePercent is not null && latest.Date > baseline.Date)
            pace = (current.Value - basePercent.Value) / (latest.Date.DayNumber - baseline.Date.DayNumber) * 7;

        DateOnly? projected = null;
        string status;
        if (current >= target) status = "Met";
        else if (pace is null) status = "NotEnoughHistory";
        else
        {
            if (pace > 0)
            {
                var days = Math.Ceiling((target - current.Value) / (pace.Value / 7));
                // Further out than ten years is no forecast at all.
                if (days <= 3653) projected = latest.Date.AddDays((int)days);
            }
            status = projected is not null && projected <= targetDate ? "OnTrack" : "AtRisk";
        }

        return new GoalProgress
        {
            SnapshotDate = latest.Date,
            InScopeAccounts = latest.InScopeAccounts,
            GoalAccounts = latest.GoalAccounts,
            CurrentPercent = Round(current),
            BaselineDate = baseline?.Date,
            BaselinePercent = Round(basePercent),
            PacePerWeek = pace is null ? null : Math.Round(pace.Value, 2, MidpointRounding.AwayFromZero),
            ProjectedDate = projected,
            Status = status
        };
    }

    private static double? Percent(int count, int inScope) => inScope == 0 ? null : (double)count / inScope * 100;
    private static double? Round(double? value) => value is null ? null : Math.Round(value.Value, 1, MidpointRounding.AwayFromZero);

    /// <summary>The new goal's key, or null when the name is taken.</summary>
    public async Task<int?> InsertAsync(SaveGoalRequest goal, int userKey)
    {
        using var connection = connectionFactory.Create();
        try
        {
            return await connection.QuerySingleAsync<int>("""
                INSERT INTO web.program_goal (GoalName, Measure, StageKey, StatusKey, ApplicationKey, BusinessUnit, TargetPercent, TargetDate, CreatedBy, ModifiedBy)
                OUTPUT inserted.GoalKey
                VALUES (@GoalName, @Measure, @StageKey, @StatusKey, @ApplicationKey, @BusinessUnit, @TargetPercent, @TargetDate, @UserKey, @UserKey)
                """, Parameters(goal, userKey));
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627)
        {
            return null;
        }
    }

    /// <summary>False when the name is taken.</summary>
    public async Task<bool> UpdateAsync(int goalKey, SaveGoalRequest goal, int userKey)
    {
        using var connection = connectionFactory.Create();
        var parameters = Parameters(goal, userKey);
        parameters.Add("GoalKey", goalKey);
        try
        {
            await connection.ExecuteAsync("""
                UPDATE web.program_goal
                SET GoalName = @GoalName, Measure = @Measure, StageKey = @StageKey, StatusKey = @StatusKey, ApplicationKey = @ApplicationKey,
                    BusinessUnit = @BusinessUnit, TargetPercent = @TargetPercent, TargetDate = @TargetDate,
                    ModifiedBy = @UserKey, ModifiedDate = SYSUTCDATETIME()
                WHERE GoalKey = @GoalKey
                """, parameters);
            return true;
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627)
        {
            return false;
        }
    }

    public async Task<bool> DeleteAsync(int goalKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.ExecuteAsync("DELETE FROM web.program_goal WHERE GoalKey = @goalKey", new { goalKey }) > 0;
    }

    /// <summary>Whether the stage, status and Application a goal names exist, and the status's name.</summary>
    public async Task<(bool StageExists, string? StatusName, bool ApplicationExists)> CheckKeysAsync(int? stageKey, int? statusKey, int? applicationKey)
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<(bool, string?, bool)>("""
            SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.dim_blueprint_stage WHERE StageKey = @stageKey) THEN 1 ELSE 0 END AS BIT),
                   (SELECT StatusName FROM dbo.dim_progress_status WHERE StatusKey = @statusKey),
                   CAST(CASE WHEN EXISTS (SELECT 1 FROM web.dim_application WHERE ApplicationKey = @applicationKey) THEN 1 ELSE 0 END AS BIT)
            """, new { stageKey, statusKey, applicationKey });
    }

    private static DynamicParameters Parameters(SaveGoalRequest goal, int userKey)
    {
        var parameters = new DynamicParameters(new
        {
            goal.GoalName, goal.Measure, goal.StageKey, goal.StatusKey, goal.ApplicationKey, goal.BusinessUnit, goal.TargetPercent,
            TargetDate = goal.TargetDate?.ToDateTime(TimeOnly.MinValue),
            UserKey = userKey
        });
        return parameters;
    }

    private static int DateKey(DateOnly date) => int.Parse(date.ToString("yyyyMMdd", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private sealed class CountRow
    {
        public int GoalKey { get; init; }
        public int SnapshotDateKey { get; init; }
        public int InScopeAccounts { get; init; }
        public int GoalAccounts { get; init; }
    }

    private sealed class GoalRow
    {
        public int GoalKey { get; init; }
        public string GoalName { get; init; } = "";
        public string Measure { get; init; } = "";
        public int? StageKey { get; init; }
        public string? StageName { get; init; }
        public int? StatusKey { get; init; }
        public string? StatusName { get; init; }
        public int? ApplicationKey { get; init; }
        public string? ApplicationName { get; init; }
        public string? BusinessUnit { get; init; }
        public decimal TargetPercent { get; init; }
        public DateTime TargetDate { get; init; }

        public ProgramGoal ToModel() => new()
        {
            GoalKey = GoalKey, GoalName = GoalName, Measure = Measure, StageKey = StageKey, StageName = StageName,
            StatusKey = StatusKey, StatusName = StatusName, ApplicationKey = ApplicationKey, ApplicationName = ApplicationName,
            BusinessUnit = BusinessUnit, TargetPercent = TargetPercent, TargetDate = DateOnly.FromDateTime(TargetDate)
        };
    }
}
