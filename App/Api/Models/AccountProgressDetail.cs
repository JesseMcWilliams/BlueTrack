namespace BlueTrack.Api.Models;

/// <summary>
/// The full editable fact_account_progress row shape for the Account
/// Progress edit form. AccountName/ExceptionKey are read-only context, not
/// directly editable here -- ExceptionKey is set by the Risk Exception
/// workflow, not hand-typed (see Design_Risk-Exception-Tracking.md).
/// </summary>
public sealed class AccountProgressDetail
{
    public long ProgressKey { get; init; }
    public long AccountKey { get; init; }
    public required string AccountName { get; init; }

    /// <summary>D-133/D-134: shown alongside AccountName on the edit screen -- fact_account.UserName/Address, read-only context same as AccountName (not part of the editable fact_account_progress field set).</summary>
    public string? UserName { get; init; }
    public string? Address { get; init; }

    public int CurrentStageKey { get; init; }
    public int CurrentStatusKey { get; init; }
    public int? RiskLevelKey { get; init; }
    public int? AccountTypeKey { get; init; }
    public int? SORKey { get; init; }
    /// <summary>D-238: the account's own Application (in addition to its Safe's).</summary>
    public int? ApplicationKey { get; init; }
    public string? OwnerName { get; init; }
    /// <summary>D-436: the owner, when it is a directory person (web.directory_person).</summary>
    public int? OwnerPersonKey { get; init; }
    public string? OwnerPersonDisplayName { get; init; }
    public string? OwnerPersonUpn { get; init; }
    public string? OwnerPersonEmail { get; init; }
    /// <summary>D-436: Active, Disabled or NotFound for a directory owner; NotInDirectory for owner text alone; null for no owner.</summary>
    public string? OwnerDirectoryState { get; init; }
    public string? BusinessUnit { get; init; }
    public DateTime? TargetRemediationDate { get; init; }
    public DateTime? ActualCompletionDate { get; init; }
    public string? Notes { get; init; }
    public DateTime LastUpdated { get; init; }
    public int? ExceptionKey { get; init; }

    // D-127: moved here from the Account Progress list's own inline "Edit
    // Override" (removed) -- ComputedRiskScore/RiskScoreBandName are always
    // read-only (system-calculated); OverrideRiskScore is the one editable
    // value here, via the existing PUT .../risk-score-override endpoint
    // (unchanged). EffectiveRiskScore = COALESCE(OverrideRiskScore,
    // ComputedRiskScore), same as everywhere else this triad appears.
    public int? ComputedRiskScore { get; init; }
    public int? OverrideRiskScore { get; init; }
    public int? EffectiveRiskScore { get; init; }
    public string? RiskScoreBandName { get; init; }

    // D-185: deleted in CyberArk (IsDeletedInSource) or in BlueTrack (who,
    // when, why -- web.account_deletion). IsDeleted is either.
    public bool IsDeleted { get; init; }
    public bool IsDeletedInSource { get; init; }
    public string? DeletedByName { get; init; }
    public DateTime? DeletedAt { get; init; }
    public string? DeletionReason { get; init; }

    // D-186: flagged for deletion -- in a safe matching the safe pattern
    // (DecomSafeName), or its own name matches the account pattern.
    // DecomOtherSafes: other safes holding the same account (username + address).
    public bool? DecomInFlaggedSafe { get; init; }
    public bool? DecomNameFlagged { get; init; }
    public string? DecomSafeName { get; init; }
    public string? DecomOtherSafes { get; init; }

    /// <summary>D-186: its safe matches the ignored-safe pattern -- shown as "Not imported (ignored safe)" rather than "Deleted in CyberArk".</summary>
    public bool IsInIgnoredSafe { get; init; }

    /// <summary>D-277: Self-Hosted Direct only (null otherwise): when CyberArk created the account, and its last CPM action (Verify, Change or Reconcile), that action's result (Success or Failure) and time. UTC.</summary>
    public DateTime? CreatedTime { get; init; }
    public string? LastCPMAction { get; init; }
    public string? LastCPMActionResult { get; init; }
    public DateTime? LastCPMActionTime { get; init; }

    /// <summary>D-280: Self-Hosted Direct only (null otherwise), from PVWA's classic account details. A linked account reads Safe\Name (Safe\Folder\Name outside Root); its key is set when that account has a page here.</summary>
    public string? DeviceType { get; init; }

    /// <summary>D-288: CPM health, both sources: CPM status (lowercase success/failure), since when it fails (UTC), whether the CPM manages it and why not, its last verify, reconcile and change dates, and whether its platform requires PSM (Self-Hosted Direct only).</summary>
    public string? CPMStatus { get; init; }
    public DateTime? CpmFailureSince { get; init; }
    public bool? AutoManaged { get; init; }
    public string? ManualReason { get; init; }
    public DateTime? LastVerifiedDate { get; init; }
    public DateTime? LastReconciledDate { get; init; }
    public DateTime? LastCPMModifiedDate { get; init; }
    public bool? RequirePsm { get; init; }

    /// <summary>D-283: the Progress Rule that last moved this account to the next stage, and when (UTC); null when none did (or the rule was deleted, for the name).</summary>
    public string? LastAdvancedByRuleName { get; init; }
    public DateTime? LastAdvancedAt { get; init; }

    /// <summary>D-298: the archive rule that set the status to Archived, and when (UTC); null when a person set it (or the rule was deleted, for the name).</summary>
    public string? ArchivedByRuleName { get; init; }
    public DateTime? ArchivedAt { get; init; }

    /// <summary>D-299: the account's folder in its Safe (Self-Hosted Direct; Root at the top).</summary>
    public string? Folder { get; init; }

    /// <summary>The account comes from Self-Hosted, so it has a folder in the Vault (shown as not read until a pull reads its details).</summary>
    public bool IsSelfHosted { get; init; }

    /// <summary>D-308: the account's Safe, linked to its page (null for a feed account with no Safe).</summary>
    public int? SafeKey { get; init; }
    public string? SafeName { get; init; }

    /// <summary>D-388: the Safe's ID in CyberArk (dim_safe.SafeNumber, both sources).</summary>
    public int? SafeId { get; init; }

    /// <summary>
    /// D-388: the account's ID in CyberArk, SafeNumber_FileId (fact_account.SourceAccountId). Null for an account in no
    /// Safe, whose SourceAccountId is a SID, a feed's ID or a DNA identity rather than a CyberArk ID.
    /// </summary>
    public string? AccountId { get; init; }
    public string? CreationMethod { get; init; }
    public string? LinkedLogonAccount { get; init; }
    public long? LinkedLogonAccountKey { get; init; }
    public string? LinkedReconcileAccount { get; init; }
    public long? LinkedReconcileAccountKey { get; init; }

    /// <summary>D-390: the current accounts that use this one as their logon or reconcile account (dbo.vw_account_use).</summary>
    public IReadOnlyList<AccountUse> UsedBy { get; set; } = [];

    /// <summary>D-277: its Safe is a CyberArk internal Self-Hosted one (dbo.vw_selfhosted_internal_safe), which PVWA never returns, so after the switch to Direct "Deleted in CyberArk" says why.</summary>
    public bool IsInInternalSafe { get; init; }
}

/// <summary>
/// Body for PUT /api/account-progress/{accountKey}. Reason is required only
/// when regressing CurrentStageKey to a lower StageOrder (D-51) -- the API
/// enforces this, the field isn't blanket-required. ExceptionKey is
/// required only when CurrentStatusKey resolves to "Risk Accepted /
/// Excluded" (Design_Risk-Exception-Tracking.md workflow step 2) -- ignored
/// (and the stored value cleared) for every other status.
/// </summary>
public sealed class SaveAccountProgressRequest
{
    public int CurrentStageKey { get; init; }
    public int CurrentStatusKey { get; init; }
    public int? RiskLevelKey { get; init; }
    public int? AccountTypeKey { get; init; }
    public int? SORKey { get; init; }
    /// <summary>D-238: null clears the account's own Application.</summary>
    public int? ApplicationKey { get; init; }
    public string? OwnerName { get; init; }
    /// <summary>
    /// D-436: a directory person picked as the owner (from POST api/directory/people/select); OwnerName is then
    /// stored as their name. Null keeps the current link while OwnerName is unchanged, and drops it when it changes.
    /// </summary>
    public int? OwnerPersonKey { get; init; }
    public string? BusinessUnit { get; init; }
    public DateTime? TargetRemediationDate { get; init; }
    public DateTime? ActualCompletionDate { get; init; }
    public string? Notes { get; init; }
    public string? Reason { get; init; }
    public int? ExceptionKey { get; init; }
}

/// <summary>D-185: delete or undelete accounts in BlueTrack; a reason is always required.</summary>
public sealed class AccountDeletionRequest
{
    public required IReadOnlyList<long> AccountKeys { get; init; }
    public required string Reason { get; init; }
}

public sealed class AccountDeletionResult
{
    public int Requested { get; init; }
    public int Changed { get; init; }
    public required IReadOnlyList<BulkEditSkippedAccount> Skipped { get; init; }
}

/// <summary>D-185: one row of an account's delete/undelete history.</summary>
public sealed class AccountDeletionHistoryEntry
{
    public required string Action { get; init; }
    public required string Reason { get; init; }
    public string? PerformedByName { get; init; }
    public DateTime PerformedAt { get; init; }
    public string? BatchId { get; init; }
}
