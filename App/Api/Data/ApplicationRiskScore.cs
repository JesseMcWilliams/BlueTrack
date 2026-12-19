using BlueTrack.Api.Models;

namespace BlueTrack.Api.Data;

/// <summary>
/// D-413: a CyberArk Application's risk score: the highest risk score among the accounts it can retrieve, times a factor
/// that each kind of authentication method it has lowers by its discount (Admin > Risk Score > Defaults), never below
/// the floor. Both certificate types are one kind; a path counts half when every path it has is a folder. A method kind
/// with no discount row (one CyberArk adds later) lowers nothing.
/// </summary>
public static class ApplicationRiskScore
{
    public static string? MethodKind(string? authType) => authType?.Trim().ToLowerInvariant() switch
    {
        "machineaddress" => "machineAddress",
        "osuser" => "osUser",
        "path" => "path",
        "hash" => "hash",
        "certificateserialnumber" or "certificateattr" => "certificate",
        _ => null
    };

    /// <summary>The factor in percent (floor to 100).</summary>
    public static int FactorPercent(IEnumerable<CyberArkApplicationAuthentication> authentications,
        IReadOnlyDictionary<string, int> discounts, int floorPercent)
    {
        var total = 0.0;
        foreach (var kind in authentications.Select(a => (Kind: MethodKind(a.AuthType), a.IsFolder)).Where(x => x.Kind is not null).GroupBy(x => x.Kind!))
        {
            if (!discounts.TryGetValue(kind.Key, out var discount)) continue;
            total += kind.Key == "path" && kind.All(x => x.IsFolder == true) ? discount / 2.0 : discount;
        }
        var factor = (int)Math.Round(100 - total, MidpointRounding.AwayFromZero);
        return Math.Clamp(Math.Max(factor, floorPercent), 0, 100);
    }

    public static int? Score(int? highestRiskScore, int factorPercent) =>
        highestRiskScore is { } highest ? (int)Math.Round(highest * factorPercent / 100.0, MidpointRounding.AwayFromZero) : null;
}
