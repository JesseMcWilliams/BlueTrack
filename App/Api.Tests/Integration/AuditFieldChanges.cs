using Dapper;
using Microsoft.Data.SqlClient;

namespace BlueTrack.Api.Tests.Integration;

/// <summary>Reads what the audit log recorded for one field of one record, for tests of an edit's audit.</summary>
public static class AuditFieldChanges
{
    /// <summary>The newest change to the field on the record, as (old, new); null when there is none.</summary>
    public static async Task<(string? OldValue, string? NewValue)?> LatestAsync(string entityName, string entityKey, string fieldName)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var row = await connection.QueryFirstOrDefaultAsync<(string? OldValue, string? NewValue)?>("""
            SELECT TOP (1) fc.OldValue, fc.NewValue
            FROM web.audit_field_change fc
            JOIN web.audit_event e ON e.AuditEventKey = fc.AuditEventKey
            WHERE e.EntityName = @entityName AND e.EntityKey = @entityKey AND fc.FieldName = @fieldName
            ORDER BY fc.AuditFieldChangeKey DESC
            """, new { entityName, entityKey, fieldName });
        return row;
    }
}
