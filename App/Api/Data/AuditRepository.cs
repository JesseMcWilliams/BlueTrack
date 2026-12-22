using Dapper;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Data;

/// <summary>
/// Backs the Audit Log Viewer's search/filter (by user, date range, event
/// type, entity, per Design_Audit-Logging.md's Admin UI Requirements) and
/// its field-level drill-down.
/// </summary>
public sealed class AuditRepository(IDbConnectionFactory connectionFactory)
{
    private static readonly IReadOnlyDictionary<string, string> SortableColumns = new Dictionary<string, string>
    {
        ["occurredAt"] = "ae.OccurredAt",
        ["eventTypeName"] = "aet.EventTypeName",
        ["performedByName"] = "au.DisplayName",
        ["entityName"] = "ae.EntityName"
    };

    // D-124 Phase 3: shared between GetEventsAsync and GetFilteredCountAsync
    // so the filtered-count query mirrors the list query's own FROM/JOIN/WHERE
    // exactly -- the only real difference is paging/ORDER BY, which a COUNT
    // doesn't need.
    private const string FilterFromSql = """
        FROM web.audit_event ae
        JOIN web.dim_audit_event_type aet ON aet.AuditEventTypeKey = ae.AuditEventTypeKey
        LEFT JOIN web.app_user au          ON au.UserKey = ae.PerformedByUserKey
        WHERE (@EventTypeName IS NULL OR aet.EventTypeName = @EventTypeName)
          AND (@EntityName IS NULL OR ae.EntityName = @EntityName)
          AND (@EntityKey IS NULL OR ae.EntityKey = @EntityKey)
          AND (@PerformedByUserKey IS NULL OR ae.PerformedByUserKey = @PerformedByUserKey)
          AND (@FromDate IS NULL OR ae.OccurredAt >= @FromDate)
          AND (@ToDate IS NULL OR ae.OccurredAt < DATEADD(DAY, 1, @ToDate))
        """;

    /// <summary>D-42: adds multi-column sort on top of the existing stacked filters (event type/entity/user/date range). D-124 Phase 3: page/pageSize add SQL Server OFFSET/FETCH paging after the ORDER BY.</summary>
    public Task<IReadOnlyList<AuditEventSummary>> GetEventsAsync(
        string? eventTypeName, string? entityName, int? performedByUserKey, DateTime? fromDate, DateTime? toDate,
        IReadOnlyList<(string Field, bool Descending)>? sortBy = null,
        int? page = null,
        int? pageSize = null,
        string? entityKey = null)
    {
        var (normalizedPage, normalizedPageSize) = PagingParams.Normalize(page, pageSize);
        return QueryEventsAsync(eventTypeName, entityName, performedByUserKey, fromDate, toDate, sortBy,
            PagingParams.Offset(normalizedPage, normalizedPageSize), normalizedPageSize, entityKey);
    }

    /// <summary>D-231: the export's rows -- the same filters and sort as the viewer, every page, at most maxRows.</summary>
    public Task<IReadOnlyList<AuditEventSummary>> GetExportRowsAsync(
        string? eventTypeName, string? entityName, int? performedByUserKey, DateTime? fromDate, DateTime? toDate,
        IReadOnlyList<(string Field, bool Descending)>? sortBy, int maxRows, string? entityKey = null) =>
        QueryEventsAsync(eventTypeName, entityName, performedByUserKey, fromDate, toDate, sortBy, 0, maxRows, entityKey);

    private async Task<IReadOnlyList<AuditEventSummary>> QueryEventsAsync(
        string? eventTypeName, string? entityName, int? performedByUserKey, DateTime? fromDate, DateTime? toDate,
        IReadOnlyList<(string Field, bool Descending)>? sortBy, int offset, int fetch, string? entityKey)
    {
        using var connection = connectionFactory.Create();

        var sql = $"""
            SELECT
                ae.AuditEventKey,
                aet.EventTypeName,
                ae.OccurredAt,
                au.DisplayName AS PerformedByName,
                ae.EntityName,
                ae.EntityKey,
                ae.SourceIpAddress,
                ae.Detail,
                ae.Reason
            {FilterFromSql}
            ORDER BY {BuildOrderByClause(sortBy)}
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY
            """;

        var rows = await connection.QueryAsync<AuditEventSummary>(sql, new
        {
            EventTypeName = eventTypeName,
            EntityName = entityName,
            EntityKey = string.IsNullOrWhiteSpace(entityKey) ? null : entityKey.Trim(),
            PerformedByUserKey = performedByUserKey,
            FromDate = fromDate,
            ToDate = toDate,
            Offset = offset,
            PageSize = fetch
        });
        return rows.AsList();
    }

    /// <summary>D-121: the grand total row count with no filter applied -- backs the X-Total-Count response header on GetEventsAsync's own endpoint.</summary>
    /// <summary>
    /// UI review W11-1: the people who appear in the log as having done something, whose name contains <paramref name="search"/>
    /// (at most 10), for the viewer's By choice.
    /// </summary>
    public async Task<IReadOnlyList<AuditPerformer>> GetPerformersAsync(string? search)
    {
        using var connection = connectionFactory.Create();
        var text = (search ?? "").Trim().Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");
        return (await connection.QueryAsync<AuditPerformer>("""
            SELECT TOP (10) u.UserKey, u.DisplayName
            FROM web.app_user u
            WHERE u.DisplayName LIKE '%' + @Search + '%'
              AND EXISTS (SELECT 1 FROM web.audit_event ae WHERE ae.PerformedByUserKey = u.UserKey)
            ORDER BY u.DisplayName, u.UserKey
            """, new { Search = text })).AsList();
    }

    /// <summary>UI review W11-1: the event type names, for the viewer's Event Type choice.</summary>
    public async Task<IReadOnlyList<string>> GetEventTypeNamesAsync()
    {
        using var connection = connectionFactory.Create();
        return (await connection.QueryAsync<string>("SELECT EventTypeName FROM web.dim_audit_event_type ORDER BY EventTypeName")).AsList();
    }

    public async Task<int> GetTotalCountAsync()
    {
        using var connection = connectionFactory.Create();
        return await connection.QuerySingleAsync<int>("SELECT COUNT(*) FROM web.audit_event");
    }

    /// <summary>D-124 Phase 3: how many rows match the current filter (ignoring paging) -- backs the new X-Filtered-Count header, distinct from GetTotalCountAsync's unfiltered grand total.</summary>
    public async Task<int> GetFilteredCountAsync(string? eventTypeName, string? entityName, int? performedByUserKey, DateTime? fromDate, DateTime? toDate, string? entityKey = null)
    {
        using var connection = connectionFactory.Create();
        var sql = $"SELECT COUNT(*) {FilterFromSql}";
        return await connection.QuerySingleAsync<int>(sql, new
        {
            EventTypeName = eventTypeName,
            EntityName = entityName,
            EntityKey = string.IsNullOrWhiteSpace(entityKey) ? null : entityKey.Trim(),
            PerformedByUserKey = performedByUserKey,
            FromDate = fromDate,
            ToDate = toDate
        });
    }

    private static string BuildOrderByClause(IReadOnlyList<(string Field, bool Descending)>? sortBy)
    {
        if (sortBy is not { Count: > 0 })
        {
            return "ae.OccurredAt DESC";
        }

        var clauses = sortBy
            .Where(s => SortableColumns.ContainsKey(s.Field))
            .Select(s => $"{SortableColumns[s.Field]} {(s.Descending ? "DESC" : "ASC")}")
            .ToList();

        return clauses.Count > 0 ? string.Join(", ", clauses) : "ae.OccurredAt DESC";
    }

    public async Task<IReadOnlyList<AuditFieldChangeSummary>> GetFieldChangesAsync(long auditEventKey)
    {
        using var connection = connectionFactory.Create();

        const string sql = """
            SELECT FieldName, OldValue, NewValue
            FROM web.audit_field_change
            WHERE AuditEventKey = @AuditEventKey
            ORDER BY AuditFieldChangeKey
            """;

        var rows = await connection.QueryAsync<AuditFieldChangeSummary>(sql, new { AuditEventKey = auditEventKey });
        return rows.AsList();
    }
}

/// <summary>UI review W11-1: one person in the audit log's By choice.</summary>
public sealed class AuditPerformer
{
    public int UserKey { get; init; }
    public required string DisplayName { get; init; }
}
