namespace BlueTrack.Api.Models;

/// <summary>
/// D-390: Reports > Logon and Reconcile Accounts -- one row per account that current accounts use as their logon or
/// reconcile account. AccountKey is null for one BlueTrack doesn't track (PVWA names it, but its Safe isn't read).
/// </summary>
public sealed class AccountUseReportRow
{
    public long? AccountKey { get; init; }
    /// <summary>PVWA's "Safe\Name" for the account, as the accounts that use it give it.</summary>
    public required string CyberArkName { get; init; }
    public string? UserName { get; init; }
    public string? Address { get; init; }
    public int? SafeKey { get; init; }
    public string? SafeName { get; init; }
    public string? SourceSystemName { get; init; }
    public bool HasPage { get; init; }
    /// <summary>Deleted in BlueTrack or in CyberArk, while other accounts still name it.</summary>
    public bool IsDeleted { get; init; }
    public int LogonUses { get; init; }
    public int ReconcileUses { get; init; }
    /// <summary>The Safes of the accounts that use it, by name, comma-separated.</summary>
    public string? UsingSafes { get; init; }
    public string? CPMStatus { get; init; }
    public DateTime? CpmFailureSince { get; init; }
    public DateTime? LastVerifiedDate { get; init; }
    public DateTime? LastReconciledDate { get; init; }
    public DateTime? LastCPMModifiedDate { get; init; }
}
