namespace BlueTrack.Api.Models;

/// <summary>
/// D-281/D-282: GET /api/account-progress/{accountKey}/safe-access -- who can reach the account's Safe
/// (dbo.vw_safe_access_people) and which CyberArk Applications can retrieve it (dbo.vw_cyberark_application_account_access).
/// AdReadAt: when the Safe's groups were last read from AD (null when none was).
/// </summary>
public sealed class AccountSafeAccess
{
    public required IReadOnlyList<SafeAccessPerson> People { get; init; }
    /// <summary>D-339: the groups that are members of the Safe; a person reached through one has its GroupKey.</summary>
    public IReadOnlyList<SafeAccessGroup> Groups { get; init; } = [];
    public required IReadOnlyList<AccountCyberArkApplication> Applications { get; init; }
    public DateTime? AdReadAt { get; init; }
}

/// <summary>One person and one way they reach the Safe: Direct, Via Vault group: X, or Via AD group: X (DomainName and SamAccountName set).</summary>
public sealed class SafeAccessPerson
{
    public required string PersonName { get; init; }
    public string? DisplayName { get; init; }
    public string? DomainName { get; init; }
    public string? SamAccountName { get; init; }
    public bool IsEnabled { get; init; }
    public required string AccessPath { get; init; }
    public bool CanUse { get; init; }
    public bool CanRetrieve { get; init; }
    public bool CanList { get; init; }
    /// <summary>D-339: the Vault or AD group the person comes through; null for a direct member.</summary>
    public int? GroupKey { get; init; }
    /// <summary>
    /// D-360: where the person's user is defined: Vault (a Vault user: CyberArk or Internal) or LDAP (an LDAP user: LDAP or
    /// External, or a person reached through an AD group); another value as the source reported it; null when not known.
    /// </summary>
    public string? UserSource { get; init; }
}

/// <summary>
/// D-339: a group that is a member of the Safe, with the rights its membership gives. AdReadStatus is how its AD members
/// were last read (Found, NotFound, Failed), or null when it was never looked up in AD (a Vault group).
/// </summary>
public sealed class SafeAccessGroup
{
    public int GroupKey { get; init; }
    public required string GroupName { get; init; }
    public bool CanUse { get; init; }
    public bool CanRetrieve { get; init; }
    public bool CanList { get; init; }
    public string? AdReadStatus { get; init; }
    public string? AdReadMessage { get; init; }
    public string? AdDomainName { get; init; }
}

public sealed class AccountCyberArkApplication
{
    public int CyberArkApplicationKey { get; init; }
    public required string AppId { get; init; }
    public string? Description { get; init; }
    public bool? Disabled { get; init; }
    public required string AccessPath { get; init; }
}

/// <summary>D-282: one row of Reports > CyberArk Applications, with its authentication methods and how many accounts it can retrieve.</summary>
public sealed class CyberArkApplicationSummary
{
    public int CyberArkApplicationKey { get; init; }
    public required string AppId { get; init; }
    public string? Description { get; init; }
    public string? Location { get; init; }
    public bool? Disabled { get; init; }
    public string? ExpirationDate { get; init; }
    public int? AccessPermittedFrom { get; init; }
    public int? AccessPermittedTo { get; init; }
    public bool? AllowExtendedAuthenticationRestrictions { get; init; }
    public string? BusinessOwnerName { get; init; }
    public string? BusinessOwnerEmail { get; init; }
    public string? BusinessOwnerPhone { get; init; }
    public bool IsDeletedInSource { get; init; }
    public int AccountCount { get; init; }
    public int SafeCount { get; init; }
    /// <summary>D-412: the highest risk score (override or computed) among the accounts it can retrieve; null when none is scored.</summary>
    public int? HighestRiskScore { get; init; }
    /// <summary>D-413: what its authentication methods leave of HighestRiskScore, in percent (Admin > Risk Score > Defaults).</summary>
    public int RiskFactorPercent { get; set; } = 100;
    /// <summary>D-413: HighestRiskScore times RiskFactorPercent; null when HighestRiskScore is.</summary>
    public int? ApplicationRiskScore { get; set; }
    public IReadOnlyList<CyberArkApplicationAuthentication> Authentications { get; set; } = [];
}

/// <summary>D-412: one application with the Safes it can retrieve from.</summary>
public sealed class CyberArkApplicationDetail
{
    public required CyberArkApplicationSummary Application { get; init; }
    public IReadOnlyList<CyberArkApplicationSafe> Safes { get; init; } = [];
}

/// <summary>D-412: a Safe an application can retrieve from: its accounts (not deleted), their highest risk score, and how
/// the application reaches it (Direct, Via Vault group: X), joined with "; ".</summary>
public sealed class CyberArkApplicationSafe
{
    public int SafeKey { get; init; }
    public required string SafeName { get; init; }
    public int AccountCount { get; init; }
    public int? HighestRiskScore { get; init; }
    public string AccessPaths { get; set; } = "";
}

/// <summary>D-282: AuthValue is null for a hash and any type whose value isn't kept.</summary>
public sealed class CyberArkApplicationAuthentication
{
    public int CyberArkApplicationKey { get; init; }
    public required string AuthType { get; init; }
    public string? AuthValue { get; init; }
    public string? Comment { get; init; }
    public bool? IsFolder { get; init; }
    public bool? AllowInternalScripts { get; init; }
    public string? Subject { get; init; }
    public string? Issuer { get; init; }
    public string? SubjectAlternativeName { get; init; }
}
