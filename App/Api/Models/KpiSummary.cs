namespace BlueTrack.Api.Models;

/// <summary>
/// Blueprint progress KPI rollup: how many accounts are in scope (not
/// excluded by an active Risk Accepted / Excluded exception, and not
/// Archived, D-298), and of those, how many have reached each further stage.
/// Onboarded/Managed/Compliant are each a subset of the tier above it
/// (Compliant &lt;= Managed &lt;= Onboarded &lt;= InScope &lt;= Total), so
/// ratios can be computed directly from these five counts without
/// re-querying. ArchivedAccounts is part of Total - InScope.
/// </summary>
public sealed class KpiSummary
{
    public int TotalAccounts { get; init; }
    public int InScopeAccounts { get; init; }
    public int OnboardedAccounts { get; init; }
    public int ManagedAccounts { get; init; }
    public int CompliantAccounts { get; init; }
    public int ArchivedAccounts { get; init; }

    /// <summary>
    /// D-326: everything discovered: every tracked account (TotalAccounts), plus the AD-discovered candidates that aren't
    /// tracked (not accepted and with no possible tracked match) and the DNA accounts no tracked account matched (each
    /// counted once). The funnel's first step, above All Accounts.
    /// </summary>
    public int DiscoveredAccounts => TotalAccounts + UntrackedAdCandidates + UntrackedDnaAccounts;
    public int UntrackedAdCandidates { get; init; }
    public int UntrackedDnaAccounts { get; init; }

    /// <summary>D-438 (step 14b): the same counts from an earlier snapshot, when asked for and one exists.</summary>
    public KpiComparison? Comparison { get; set; }
}

/// <summary>
/// D-438 (step 14b): the KPI counts in the latest nightly snapshot (fact_account_progress_history) on or before
/// <see cref="Days"/> days ago, with the dashboard filters applied through today's Application, Safe, business unit and
/// owner (the snapshot keeps only stage, status and risk level, as Trends, D-221). The snapshot already left out the
/// accounts deleted or linked that day.
/// </summary>
public sealed class KpiComparison
{
    public int Days { get; init; }
    public DateOnly SnapshotDate { get; init; }
    public int TotalAccounts { get; init; }
    public int InScopeAccounts { get; init; }
    public int OnboardedAccounts { get; init; }
    public int ManagedAccounts { get; init; }
    public int CompliantAccounts { get; init; }
    public int ArchivedAccounts { get; init; }
}

/// <summary>
/// D-438 (step 14b): the KPI counts for one Application or business unit. An account is under its own Application,
/// or its Safe's when it has none, so each account is counted once; <see cref="Key"/> is null for the accounts with no
/// Application (or business unit).
/// </summary>
public sealed class KpiBreakdownRow
{
    public string? Key { get; init; }
    public string? Name { get; init; }
    public int TotalAccounts { get; init; }
    public int InScopeAccounts { get; init; }
    public int OnboardedAccounts { get; init; }
    public int ManagedAccounts { get; init; }
    public int CompliantAccounts { get; init; }
    public int ArchivedAccounts { get; init; }
}
