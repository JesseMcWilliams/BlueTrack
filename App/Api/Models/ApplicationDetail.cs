namespace BlueTrack.Api.Models;

/// <summary>Full web.dim_application row for the Application ↔ Safe Mapping admin page.</summary>
public sealed class ApplicationDetail
{
    public int ApplicationKey { get; init; }
    public Guid ApplicationGUID { get; init; }
    public required string ApplicationCode { get; init; }
    public required string ApplicationName { get; init; }
    public string? Description { get; init; }
    public string? OwnerName { get; init; }
    public string? OwnerEmail { get; init; }
    public string? TechnicalName { get; init; }
    public string? TechnicalEmail { get; init; }
    public string? Notes { get; init; }

    /// <summary>D-436: the owner and technical contact, when each is a directory person; their state is Active, Disabled or NotFound, NotInDirectory for text alone, null when empty.</summary>
    public int? OwnerPersonKey { get; init; }
    public string? OwnerDirectoryState { get; init; }
    public int? TechnicalPersonKey { get; init; }
    public string? TechnicalDirectoryState { get; init; }

    /// <summary>UI review W8-5: what still uses this application, so the page can show it and the delete can refuse.</summary>
    public int SafeCount { get; init; }
    public int AccountCount { get; init; }
    public int TargetCount { get; init; }
    public int ExceptionCount { get; init; }
}

public sealed class SaveApplicationRequest
{
    public required string ApplicationCode { get; init; }
    public required string ApplicationName { get; init; }
    public string? Description { get; init; }
    public string? OwnerName { get; init; }
    public string? OwnerEmail { get; init; }
    public string? TechnicalName { get; init; }
    public string? TechnicalEmail { get; init; }
    public string? Notes { get; init; }
    /// <summary>
    /// D-436: a directory person picked as the owner / technical contact; their name and email are then stored as
    /// the text. Null keeps the current link while the name and email are unchanged, and drops it when either changes.
    /// </summary>
    public int? OwnerPersonKey { get; init; }
    public int? TechnicalPersonKey { get; init; }
}

/// <summary>One dbo.dim_safe row, for assigning it to an Application.</summary>
public sealed class SafeSummary
{
    public int SafeKey { get; init; }
    public required string SafeName { get; init; }
    public int? ApplicationKey { get; init; }
    public string? ApplicationName { get; init; }
}
