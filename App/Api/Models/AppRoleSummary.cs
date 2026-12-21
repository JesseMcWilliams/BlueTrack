namespace BlueTrack.Api.Models;

/// <summary>One role bundle (web.app_role + its web.role_permission set), for the Roles & Permissions admin page.</summary>
public sealed class AppRoleSummary
{
    public int AppRoleKey { get; init; }
    public required string RoleName { get; init; }
    public string? Description { get; init; }
    public required IReadOnlyList<string> PermissionNames { get; init; }

    /// <summary>D-116: additive to web.notification_recipient's flat list -- see Design_Notifications.md's updated Proposed Workflow.</summary>
    public string? NotificationEmail { get; init; }

    /// <summary>D-429: true = the role's users see every account; false = only the Safes they can list in the Vault.</summary>
    public bool SeesAllData { get; init; }
}

public sealed class PermissionCatalogItem
{
    public int PermissionKey { get; init; }
    public required string PermissionName { get; init; }
    public string? Description { get; init; }
}

public sealed class SaveRoleRequest
{
    public required string RoleName { get; init; }
    public string? Description { get; init; }
    public required IReadOnlyList<string> PermissionNames { get; init; }
    public string? NotificationEmail { get; init; }

    /// <summary>D-429: left out, a new role sees only its users' Safes and an edited role keeps its setting.</summary>
    public bool? SeesAllData { get; init; }
}
