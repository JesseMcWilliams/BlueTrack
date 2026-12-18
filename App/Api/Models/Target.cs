namespace BlueTrack.Api.Models;

/// <summary>web.dim_target (Design_Risk-Scoring.md, D-101-105) -- any final destination an account's access leads to.</summary>
public sealed class TargetSummary
{
    public int TargetKey { get; init; }
    public required int TargetTypeKey { get; init; }
    public required string TargetTypeCode { get; init; }
    public required string TargetTypeDisplayName { get; init; }
    public required string TargetName { get; init; }
    public Guid InternalGuid { get; init; }
    public int? ApplicationKey { get; init; }
    public string? ApplicationName { get; init; }
    public required int RiskScore { get; init; }
    public string? Description { get; init; }
    public string? DiscoverySource { get; init; }
    public DateTime ModifiedDate { get; init; }
    public required IReadOnlyList<TargetIdentifier> Identifiers { get; init; }
    /// <summary>D-229: the primary target this one is linked to, if it is.</summary>
    public int? LinkedToTargetKey { get; init; }
    public string? LinkedToTargetName { get; init; }
    /// <summary>D-408: the domain set by hand (null when not set).</summary>
    public string? DomainName { get; init; }
    /// <summary>D-408: the domain shown: <see cref="DomainName"/>, else read from the FQDN identifier (after its first dot).</summary>
    public string? Domain { get; init; }
    /// <summary>D-407: its accounts (not deleted), with those of the targets linked to it; what the Accounts list shows for ?target=.</summary>
    public int AccountCount { get; init; }
    /// <summary>D-409: its tags, alphabetically (filled by the controller from TagRepository).</summary>
    public IReadOnlyList<string> Tags { get; set; } = [];
    /// <summary>D-229: the targets linked to this one (filled on the single-target GET only).</summary>
    public IReadOnlyList<LinkedTargetSummary> LinkedTargets { get; init; } = [];
}

/// <summary>D-229: a target linked to a primary target.</summary>
public sealed class LinkedTargetSummary
{
    public int TargetKey { get; init; }
    public required string TargetName { get; init; }
    public required string TargetTypeDisplayName { get; init; }
    public string? DiscoverySource { get; init; }
    public DateTime LinkedDate { get; init; }
}

/// <summary>D-225: one typeahead result -- enough to tell targets apart: name, type and a few identifiers (the matching ones first).</summary>
public sealed class TargetSearchResult
{
    public int TargetKey { get; init; }
    public required string TargetName { get; init; }
    public required string TargetTypeDisplayName { get; init; }
    public required IReadOnlyList<TargetIdentifier> Identifiers { get; init; }
}

public sealed class TargetIdentifier
{
    public required string IdentifierType { get; init; }
    public required string IdentifierValue { get; init; }
}

public sealed class SaveTargetRequest
{
    public required int TargetTypeKey { get; init; }
    public required string TargetName { get; init; }
    public int? ApplicationKey { get; init; }
    public required int RiskScore { get; init; }
    public string? Description { get; init; }
    public string? DiscoverySource { get; init; }
    /// <summary>D-408: the domain set by hand; null or blank reads it from the FQDN. Normalised by <see cref="TargetDomains.Normalize"/>.</summary>
    public string? DomainName { get; init; }
    /// <summary>D-409: its tags; null leaves them as they are (bulk edit and older callers send none).</summary>
    public IReadOnlyList<string?>? Tags { get; init; }
    public required IReadOnlyList<SaveTargetIdentifierRequest> Identifiers { get; init; }
}

public sealed class SaveTargetIdentifierRequest
{
    public required string IdentifierType { get; init; }
    public required string IdentifierValue { get; init; }
}

public sealed class TargetIdentifierTypeSummary
{
    public required string IdentifierType { get; init; }
    public int MatchPriority { get; init; }
    public bool RequiresReview { get; init; }
}

/// <summary>D-124 Phase 2: web.dim_target_type -- the controlled list of what kind of destination a Target represents (code + a separate DisplayName, e.g. 'LdapDirectory' / 'LDAP Directory').</summary>
public sealed class TargetTypeSummary
{
    public int TargetTypeKey { get; init; }
    public required string TypeCode { get; init; }
    public required string DisplayName { get; init; }
}

/// <summary>D-408: a Target's domain as typed: trimmed, lower case, without a leading or trailing dot; blank is none.</summary>
public static class TargetDomains
{
    public const int MaxLength = 255;

    public static (string? Error, string? Domain) Normalize(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain)) return (null, null);
        var value = domain.Trim().Trim('.').ToLowerInvariant();
        if (value.Length == 0) return (null, null);
        if (value.Length > MaxLength) return ($"The domain can't be longer than {MaxLength} characters.", null);
        if (value.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_')) || value.Contains(".."))
            return ("The domain can have only letters, digits, hyphens, underscores and dots, such as corp.example.com.", null);
        return (null, value);
    }
}
