namespace BlueTrack.Api.Models;

/// <summary>D-442: one change in a record's history: an audit event on the record or one of its parts, or (no
/// AuditEventKey, no PerformedBy) a change the nightly snapshot saw.</summary>
public sealed class RecordHistoryEntry
{
    public long? AuditEventKey { get; init; }
    public DateTime OccurredAt { get; init; }
    public required string EventType { get; init; }
    public string? PerformedBy { get; init; }
    public string? Detail { get; init; }
    public string? Reason { get; init; }
    /// <summary>Which part of the record changed: progress, account, riskScore, exception, reconciliation, safe,
    /// accountReview, application, safeMapping, target, accessGroup or snapshot.</summary>
    public required string Part { get; init; }
    /// <summary>The part's name, where there are several (an exception's ID, a Safe's or an account's name).</summary>
    public string? PartLabel { get; init; }
    public IReadOnlyList<RecordHistoryChange> Changes { get; set; } = [];
}

/// <summary>One field's change. OldName/NewName are the names behind a key field's values (a stage, status, risk
/// level, account type, source of record or Application), when they are known.</summary>
public sealed record RecordHistoryChange(string FieldName, string? OldValue, string? NewValue)
{
    public string? OldName { get; init; }
    public string? NewName { get; init; }
}

public sealed class RecordHistoryPage
{
    public required IReadOnlyList<RecordHistoryEntry> Entries { get; init; }
    public bool HasMore { get; init; }
}
