namespace BlueTrack.Api.Models;

/// <summary>
/// D-425: GET /api/admin/access-groups/{key}/relations -- what an access group reaches and who is in it: its targets
/// (web.access_group_target_map), its tracked accounts (web.account_access_group_map) and the AD accounts discovery
/// matched to it (web.discovered_account_access_group_map). Each list is the first <c>Limit</c> rows with its total.
/// </summary>
public sealed class AccessGroupRelations
{
    public int Limit { get; init; }
    public IReadOnlyList<AccessGroupTarget> Targets { get; init; } = [];
    public int TargetTotal { get; init; }
    public IReadOnlyList<AccessGroupAccount> Accounts { get; init; } = [];
    public int AccountTotal { get; init; }
    public IReadOnlyList<AccessGroupDiscoveredAccount> DiscoveredAccounts { get; init; } = [];
    public int DiscoveredAccountTotal { get; init; }
}

public sealed class AccessGroupTarget
{
    public int TargetKey { get; init; }
    public required string TargetName { get; init; }
    public string? TargetTypeName { get; init; }
}

public sealed class AccessGroupAccount
{
    public long AccountKey { get; init; }
    public required string AccountName { get; init; }
    public string? UserName { get; init; }
    public string? Address { get; init; }
    public int? SafeKey { get; init; }
    public string? SafeName { get; init; }
}

public sealed class AccessGroupDiscoveredAccount
{
    public int DiscoveredAccountKey { get; init; }
    public required string DomainName { get; init; }
    public required string SamAccountName { get; init; }
    public string? DisplayName { get; init; }
    /// <summary>The tracked account it became, when it was onboarded.</summary>
    public long? ResolvedAccountKey { get; init; }
}
