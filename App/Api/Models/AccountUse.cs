namespace BlueTrack.Api.Models;

/// <summary>D-390: an account that uses another as its logon or reconcile account (dbo.vw_account_use).</summary>
public sealed class AccountUse
{
    /// <summary>Logon or Reconcile.</summary>
    public required string UseType { get; init; }
    public long AccountKey { get; init; }
    public required string AccountName { get; init; }
    public string? UserName { get; init; }
    public string? Address { get; init; }
    public int? SafeKey { get; init; }
    public string? SafeName { get; init; }
    /// <summary>Whether the account has a page to link to (a fact_account_progress row).</summary>
    public bool HasPage { get; init; }
}
