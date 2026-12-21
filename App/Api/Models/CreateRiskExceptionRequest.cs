namespace BlueTrack.Api.Models;

/// <summary>
/// Body for POST /api/risk-exceptions. Exactly one of AccountKey/
/// ApplicationKey must be set (D-18/Q-25) -- enforced in
/// RiskExceptionsController, not the database, consistent with how this
/// project avoids triggers/CHECK constraints for business rules elsewhere.
/// </summary>
public sealed class CreateRiskExceptionRequest
{
    public long? AccountKey { get; init; }
    public int? ApplicationKey { get; init; }
    public required string Justification { get; init; }
    public required DateTime ReviewDate { get; init; }
    public string? ExternalTicketReference { get; init; }

    /// <summary>
    /// D-426: asked for from an account's edit page: when the exception needs approval, the account is set to Risk
    /// Accepted / Excluded and linked to it on the final approval. Ignored for an application-scoped exception, and
    /// when no approval is needed (the page links the Active exception itself).
    /// </summary>
    public bool ApplyToAccount { get; init; }
}

/// <summary>D-426: PUT /api/risk-exceptions/{key}: a Pending (or, when allowed, Rejected) exception's own fields; what it covers stays fixed.</summary>
public sealed class EditRiskExceptionRequest
{
    public required string Justification { get; init; }
    public required DateTime ReviewDate { get; init; }
    public string? ExternalTicketReference { get; init; }
}

/// <summary>D-426: approve (comment optional) or reject (comment required).</summary>
public sealed class RiskExceptionDecisionRequest
{
    public string? Comment { get; init; }
}

/// <summary>D-426: bulk approve (comment optional) or reject (comment required) of the selected exceptions.</summary>
public sealed class BulkRiskExceptionDecisionRequest
{
    public required IReadOnlyList<int> Keys { get; init; }
    public string? Comment { get; init; }
}

/// <summary>D-426: what an approval did: the exception's status after it, and, on the final approval of an exception asked for from an account, whether the account was set.</summary>
public sealed class RiskExceptionApprovalResult
{
    public required string StatusName { get; init; }
    public int ApprovalCount { get; init; }
    public int ApprovalsRequired { get; init; }
    public bool? AppliedToAccount { get; init; }
    public string? ApplyError { get; init; }
}

/// <summary>D-426: the approval settings the pages need (GET /api/risk-exceptions/approval-settings).</summary>
public sealed class RiskExceptionApprovalSettings
{
    public int ApprovalsRequired { get; init; }
    public bool RejectedCanResubmit { get; init; }
}
