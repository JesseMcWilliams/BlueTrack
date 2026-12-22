using Dapper;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Data;

/// <summary>
/// D-442: one record's change history, from the audit log (web.audit_event and its field changes): the record's own
/// events and its direct parts', and for an account the stage, status and risk level changes in the nightly snapshot
/// (fact_account_progress_history) that no audited edit explains. The record's own table is read first, so the Safe
/// scoping (D-429) decides whether the user may see it at all.
/// </summary>
public sealed class RecordHistoryRepository(IDbConnectionFactory connectionFactory)
{
    public static readonly IReadOnlySet<string> Kinds = new HashSet<string>(StringComparer.Ordinal)
        { "account", "safe", "application", "target", "access-group", "exception" };

    /// <summary>Whether the record exists and the user's data scope shows it.</summary>
    public async Task<bool> ExistsAsync(string kind, long key)
    {
        var sql = kind switch
        {
            "account" => "SELECT 1 FROM dbo.fact_account WHERE AccountKey = @key",
            "safe" => "SELECT 1 FROM dbo.dim_safe WHERE SafeKey = @key",
            "application" => "SELECT 1 FROM web.dim_application WHERE ApplicationKey = @key",
            "target" => "SELECT 1 FROM web.dim_target WHERE TargetKey = @key",
            "access-group" => "SELECT 1 FROM web.dim_access_group WHERE AccessGroupKey = @key",
            "exception" => "SELECT 1 FROM web.risk_exception WHERE ExceptionKey = @key",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleOrDefaultAsync<int?>(sql, new { key }) is not null;
    }

    // The (EntityName, EntityKey) pairs that make up a record, each with the part of the record it is.
    private static string KeysSql(string kind) => kind switch
    {
        "account" => """
            INSERT INTO @keys (EntityName, EntityKey, Part, PartLabel, EventType)
            SELECT N'fact_account_progress', @KeyText, N'progress', NULL, NULL
            UNION ALL SELECT N'fact_account', @KeyText, N'account', NULL, NULL
            UNION ALL SELECT N'account_risk_score', @KeyText, N'riskScore', NULL, NULL
            UNION ALL SELECT N'risk_exception', CAST(re.ExceptionKey AS NVARCHAR(100)), N'exception', re.ExceptionID, NULL
                      FROM web.risk_exception re WHERE re.AccountKey = @Key
            UNION ALL SELECT N'account_reconciliation', CAST(ar.ReconciliationKey AS NVARCHAR(100)), N'reconciliation', NULL, NULL
                      FROM dbo.account_reconciliation ar WHERE ar.LegacyAccountKey = @Key OR ar.CurrentAccountKey = @Key;
            """,
        // A Safe's access reviews are its accounts' AccountComplianceReviewed events.
        "safe" => """
            INSERT INTO @keys (EntityName, EntityKey, Part, PartLabel, EventType)
            SELECT N'dim_safe', @KeyText, N'safe', NULL, NULL
            UNION ALL SELECT N'fact_account', CAST(fa.AccountKey AS NVARCHAR(100)), N'accountReview', COALESCE(fa.UserName, fa.AccountName), N'AccountComplianceReviewed'
                      FROM dbo.fact_account fa WHERE fa.SafeKey = @Key;
            """,
        "application" => """
            INSERT INTO @keys (EntityName, EntityKey, Part, PartLabel, EventType)
            SELECT N'dim_application', @KeyText, N'application', NULL, NULL
            UNION ALL SELECT N'risk_exception', CAST(re.ExceptionKey AS NVARCHAR(100)), N'exception', re.ExceptionID, NULL
                      FROM web.risk_exception re WHERE re.ApplicationKey = @Key AND re.AccountKey IS NULL;
            """,
        "target" => "INSERT INTO @keys (EntityName, EntityKey, Part, PartLabel, EventType) VALUES (N'dim_target', @KeyText, N'target', NULL, NULL);",
        "access-group" => "INSERT INTO @keys (EntityName, EntityKey, Part, PartLabel, EventType) VALUES (N'dim_access_group', @KeyText, N'accessGroup', NULL, NULL);",
        "exception" => "INSERT INTO @keys (EntityName, EntityKey, Part, PartLabel, EventType) VALUES (N'risk_exception', @KeyText, N'exception', NULL, NULL);",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    // An Application's Safe mapping is logged on the Safe (dim_safe), naming the Application's key in the detail:
    // "ApplicationKey set to 5", "ApplicationKey set to 5 (CSV import; was 3)". The join to dim_safe applies the user's
    // Safe scope (D-429), so a mapping on a Safe they can't see is left out. (A Safe's mapping cleared on the Safe page
    // doesn't name the Application it had, so it shows on the Safe's history only.)
    private const string SafeMappingSql = """
        UNION ALL
        SELECT ae.AuditEventKey, ae.OccurredAt, aet.EventTypeName, u.DisplayName, ae.Detail, ae.Reason, N'safeMapping',
               ds.SafeName, NULL, NULL, NULL
        FROM web.audit_event ae
        JOIN web.dim_audit_event_type aet ON aet.AuditEventTypeKey = ae.AuditEventTypeKey
        JOIN web.app_user u ON u.UserKey = ae.PerformedByUserKey
        JOIN dbo.dim_safe ds ON ds.SafeKey = TRY_CAST(ae.EntityKey AS INT)
        WHERE ae.EntityName = N'dim_safe'
          AND (ae.Detail = N'ApplicationKey set to ' + @KeyText
               OR ae.Detail LIKE N'ApplicationKey set to ' + @KeyText + N' (%'
               OR ae.Detail LIKE N'%; was ' + @KeyText + N')')
        """;

    // D-442: the nightly snapshot's changes to an account's stage, status and risk level, one row per field and day,
    // except a change an audited edit of that field to that value made since the day before.
    private const string SnapshotSql = """
        WITH h AS (
            SELECT SnapshotDateKey, StageKey, StatusKey, RiskLevelKey,
                   LAG(SnapshotDateKey) OVER (ORDER BY SnapshotDateKey) AS PrevKey,
                   LAG(StageKey) OVER (ORDER BY SnapshotDateKey) AS PrevStage,
                   LAG(StatusKey) OVER (ORDER BY SnapshotDateKey) AS PrevStatus,
                   LAG(RiskLevelKey) OVER (ORDER BY SnapshotDateKey) AS PrevRisk
            FROM dbo.fact_account_progress_history
            WHERE AccountKey = @Key
        ), c AS (
            SELECT h.SnapshotDateKey, h.PrevKey, v.FieldName, v.OldValue, v.NewValue
            FROM h
            CROSS APPLY (VALUES (N'CurrentStageKey', h.PrevStage, h.StageKey),
                                (N'CurrentStatusKey', h.PrevStatus, h.StatusKey),
                                (N'RiskLevelKey', h.PrevRisk, h.RiskLevelKey)) v (FieldName, OldValue, NewValue)
            WHERE h.PrevKey IS NOT NULL
              AND (v.OldValue <> v.NewValue OR (v.OldValue IS NULL AND v.NewValue IS NOT NULL) OR (v.OldValue IS NOT NULL AND v.NewValue IS NULL))
        )
        INSERT INTO @snap (OccurredAt, FieldName, OldValue, NewValue)
        SELECT CAST(dn.FullDate AS DATETIME2), c.FieldName, CAST(c.OldValue AS NVARCHAR(20)), CAST(c.NewValue AS NVARCHAR(20))
        FROM c
        JOIN dbo.dim_date dn ON dn.DateKey = c.SnapshotDateKey
        JOIN dbo.dim_date dp ON dp.DateKey = c.PrevKey
        WHERE NOT EXISTS (
            SELECT 1 FROM web.audit_event ae
            JOIN web.audit_field_change fc ON fc.AuditEventKey = ae.AuditEventKey
            WHERE ae.EntityName = N'fact_account_progress' AND ae.EntityKey = @KeyText
              AND ae.OccurredAt >= CAST(dp.FullDate AS DATETIME2) AND ae.OccurredAt < DATEADD(DAY, 1, CAST(dn.FullDate AS DATETIME2))
              AND fc.FieldName = c.FieldName AND ISNULL(fc.NewValue, N'') = ISNULL(CAST(c.NewValue AS NVARCHAR(20)), N''));
        """;

    /// <summary>A page of the record's history, newest first, and whether there is more.</summary>
    public async Task<(IReadOnlyList<RecordHistoryEntry> Entries, bool HasMore)> GetAsync(string kind, long key, int page, int pageSize)
    {
        var sql = $"""
            DECLARE @keys TABLE (EntityName NVARCHAR(200) NOT NULL, EntityKey NVARCHAR(100) NOT NULL, Part NVARCHAR(30) NOT NULL,
                                 PartLabel NVARCHAR(300) NULL, EventType NVARCHAR(100) NULL, PRIMARY KEY (EntityName, EntityKey));
            DECLARE @snap TABLE (SnapKey INT IDENTITY(1,1) PRIMARY KEY, OccurredAt DATETIME2 NOT NULL, FieldName NVARCHAR(200) NOT NULL,
                                 OldValue NVARCHAR(20) NULL, NewValue NVARCHAR(20) NULL);
            {KeysSql(kind)}
            {(kind == "account" ? SnapshotSql : "")}

            SELECT AuditEventKey, OccurredAt, EventType, PerformedBy, Detail, Reason, Part, PartLabel, FieldName, OldValue, NewValue
            FROM (
                SELECT ae.AuditEventKey, ae.OccurredAt, aet.EventTypeName AS EventType, u.DisplayName AS PerformedBy, ae.Detail, ae.Reason,
                       k.Part, k.PartLabel, CAST(NULL AS NVARCHAR(200)) AS FieldName, CAST(NULL AS NVARCHAR(20)) AS OldValue, CAST(NULL AS NVARCHAR(20)) AS NewValue
                FROM @keys k
                JOIN web.audit_event ae ON ae.EntityName = k.EntityName AND ae.EntityKey = k.EntityKey
                JOIN web.dim_audit_event_type aet ON aet.AuditEventTypeKey = ae.AuditEventTypeKey
                JOIN web.app_user u ON u.UserKey = ae.PerformedByUserKey
                WHERE k.EventType IS NULL OR aet.EventTypeName = k.EventType
                {(kind == "application" ? SafeMappingSql : "")}
                UNION ALL
                SELECT CAST(NULL AS BIGINT), s.OccurredAt, N'NightlySnapshot', NULL, NULL, NULL, N'snapshot', NULL, s.FieldName, s.OldValue, s.NewValue
                FROM @snap s
            ) x
            ORDER BY OccurredAt DESC, AuditEventKey DESC, FieldName
            OFFSET @Skip ROWS FETCH NEXT @Take ROWS ONLY
            OPTION (RECOMPILE);
            """;

        using var connection = connectionFactory.Create();
        var rows = (await connection.QueryAsync<Row>(sql, new
        {
            Key = key,
            KeyText = key.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Skip = (page - 1) * pageSize,
            Take = pageSize + 1
        })).AsList();

        var hasMore = rows.Count > pageSize;
        if (hasMore) rows.RemoveAt(rows.Count - 1);

        var eventKeys = rows.Where(r => r.AuditEventKey is not null).Select(r => r.AuditEventKey!.Value).ToArray();
        var changeRows = eventKeys.Length == 0
            ? []
            : (await connection.QueryAsync<(long AuditEventKey, string FieldName, string? OldValue, string? NewValue)>(
                "SELECT AuditEventKey, FieldName, OldValue, NewValue FROM web.audit_field_change WHERE AuditEventKey IN @eventKeys ORDER BY AuditFieldChangeKey",
                new { eventKeys })).AsList();
        var changes = changeRows.ToLookup(c => c.AuditEventKey);

        var entries = rows.Select(r => new RecordHistoryEntry
        {
            AuditEventKey = r.AuditEventKey,
            OccurredAt = DateTime.SpecifyKind(r.OccurredAt, r.AuditEventKey is null ? DateTimeKind.Unspecified : DateTimeKind.Utc),
            EventType = r.EventType,
            PerformedBy = r.PerformedBy,
            Detail = r.Detail,
            Reason = r.Reason,
            Part = r.Part,
            PartLabel = r.PartLabel,
            Changes = r.AuditEventKey is { } eventKey
                ? changes[eventKey].Select(c => new RecordHistoryChange(c.FieldName, c.OldValue, c.NewValue)).ToList()
                : [new RecordHistoryChange(r.FieldName!, r.OldValue, r.NewValue)]
        }).ToList();
        return (entries, hasMore);
    }

    private sealed class Row
    {
        public long? AuditEventKey { get; init; }
        public DateTime OccurredAt { get; init; }
        public string EventType { get; init; } = "";
        public string? PerformedBy { get; init; }
        public string? Detail { get; init; }
        public string? Reason { get; init; }
        public string Part { get; init; } = "";
        public string? PartLabel { get; init; }
        public string? FieldName { get; init; }
        public string? OldValue { get; init; }
        public string? NewValue { get; init; }
    }
}
