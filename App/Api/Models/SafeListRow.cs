namespace BlueTrack.Api.Models;

/// <summary>
/// D-423: one row of the Safes list (GET /api/safe-list): a Safe with its Application, how many active accounts
/// it holds and the highest risk score among them, its CPM, how many direct members it has (not counting
/// CyberArk's built-in users) and its Safe Access Policy result.
/// </summary>
public sealed class SafeListRow
{
    public int SafeKey { get; init; }
    public required string SafeName { get; init; }
    public string? Source { get; init; }
    public int? ApplicationKey { get; init; }
    public string? ApplicationCode { get; init; }
    public string? ApplicationName { get; init; }
    public int AccountCount { get; init; }
    public int? HighestRiskScore { get; init; }
    public string? HighestRiskBandName { get; init; }
    public string? ManagingCPM { get; init; }
    public int MemberCount { get; init; }
    public string? PolicyName { get; init; }

    /// <summary>Compliant, Failing, NoPolicy (checked, no policy applies) or NotChecked (no check has run for it yet).</summary>
    public required string PolicyResult { get; init; }
}
