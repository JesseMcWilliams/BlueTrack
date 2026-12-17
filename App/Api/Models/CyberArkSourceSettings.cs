namespace BlueTrack.Api.Models;

/// <summary>
/// D-211 (Data Sources phase 3): the web.cyberark_source_config row that
/// dbo.usp_Import_Configured reads each night -- which CyberArk sources are
/// imported, the Privilege Cloud export folder and file names, and the
/// Self-Hosted Direct (PVWA) settings. Also the body of a save or a Test. File names
/// may contain {format} date tokens; the defaults are the script's own.
/// </summary>
public sealed class CyberArkSourceSettings
{
    public bool ImportPrivilegeCloud { get; init; }
    public string? ExportFolderPath { get; init; }
    public string PlatformsFileName { get; init; } = "Export_PlatformsList.csv";
    public string UsersFileName { get; init; } = "Export_UsersList.csv";
    public string GroupsFileName { get; init; } = "Export_GroupsList.csv";
    public string GroupMembersFileName { get; init; } = "Export Local Group Members {yyyy-MM-dd}.csv";
    public string SafesFileName { get; init; } = "Export_SafesList.csv";
    public string AccountsFileName { get; init; } = "Export_AccountsList.csv";
    public string EntitlementsFileName { get; init; } = "Export Entitlements {yyyy-MM-dd}.csv";
    public bool ImportSelfHosted { get; init; }

    /// <summary>D-248: where Self-Hosted comes from. D-278: always "Direct" (PVWA's REST API); the EVD was removed.</summary>
    public string SelfHostedSource { get; init; } = "Direct";
    /// <summary>Direct: the PVWA address, https://host (the /PasswordVault part is optional).</summary>
    public string? PvwaBaseUrl { get; init; }
    /// <summary>
    /// D-320: Direct: more PVWA addresses, one per line, tried in order when the ones before can't be reached (never
    /// when one refuses the credential). Each https://host like PvwaBaseUrl.
    /// </summary>
    public string? PvwaFallbackUrls { get; init; }
    /// <summary>D-327: Direct: also read CyberArk's built-in (internal) Safes and their members, which REST's Safe list leaves out. Off by default.</summary>
    public bool IncludeBuiltInSafes { get; init; }
    /// <summary>D-391: Direct: also read CyberArk's Pending Accounts list (Get discovered accounts) into web.pending_account. Off by default.</summary>
    public bool ReadPendingAccounts { get; init; }
    /// <summary>Direct: the named credential (web.credential; a CyberArk CP or CCP one fetches it from the Vault at each pull).</summary>
    public int? PvwaCredentialKey { get; init; }
    /// <summary>Direct: "CyberArk" or "LDAP" authentication; both take a user name and password.</summary>
    public string PvwaLogonMethod { get; init; } = "CyberArk";
    /// <summary>Direct: when the API pulls each night, HH:mm server time. It must come before the Import job (default 02:00).</summary>
    public string DirectPullTime { get; init; } = "01:30";
    /// <summary>Direct: the most the Safe or account count may change since the last good pull, as a percent, before the pull is rejected.</summary>
    public int DirectMaxChangePercent { get; init; } = 20;
    /// <summary>D-273: a pull still running after this many minutes is stopped and logged as failed.</summary>
    public int DirectPullTimeLimitMinutes { get; init; } = 45;
    /// <summary>D-299: also re-read the classic account details (folder, device type, ...) of accounts read more than DetailRefreshDays ago.</summary>
    public bool DetailRefreshEnabled { get; init; }
    public int DetailRefreshDays { get; init; } = 7;
    /// <summary>D-299: the most accounts a pull re-reads that way, the oldest read first.</summary>
    public int DetailRefreshMaxAccounts { get; init; } = 1000;

    /// <summary>The seven Privilege Cloud files, with the labels the page and Test show.</summary>
    public IEnumerable<(string Field, string Label, string FileName)> Files() =>
    [
        (nameof(PlatformsFileName), "Platforms", PlatformsFileName),
        (nameof(UsersFileName), "Users", UsersFileName),
        (nameof(GroupsFileName), "Groups", GroupsFileName),
        (nameof(GroupMembersFileName), "Local group members", GroupMembersFileName),
        (nameof(SafesFileName), "Safes", SafesFileName),
        (nameof(AccountsFileName), "Accounts", AccountsFileName),
        (nameof(EntitlementsFileName), "Entitlements", EntitlementsFileName)
    ];
}

/// <summary>GET response: the saved settings, or the defaults with IsConfigured false when no row exists yet.</summary>
public sealed class CyberArkSourceSettingsResponse
{
    public bool IsConfigured { get; init; }
    /// <summary>The source options the page offers, per platform (D-248); an unavailable one is shown as planned.</summary>
    public IReadOnlyList<CyberArkSourceOption> Options { get; init; } = CyberArkSourceOption.All;
    public required CyberArkSourceSettings Settings { get; init; }
    public DateTime? ModifiedDate { get; init; }
    public string? ModifiedByName { get; init; }
}

public sealed class CyberArkSourceTestCheck
{
    public required string Item { get; init; }
    public bool Ok { get; init; }
    public required string Message { get; init; }
}

/// <summary>D-248: one way to get a platform's data into BlueTrack. Privilege Cloud Folder imports through SQL; the Direct ones are pulled by the API (D-278: the EVD was removed).</summary>
public sealed record CyberArkSourceOption(string Key, string Platform, string Label, bool Available)
{
    public static readonly IReadOnlyList<CyberArkSourceOption> All =
    [
        new("SelfHostedDirect", "SelfHosted", "Self-Hosted Direct (PVWA REST API)", true),
        new("PrivilegeCloudFolder", "PrivilegeCloud", "Privilege Cloud export folder", true),
        new("PrivilegeCloudDirect", "PrivilegeCloud", "Privilege Cloud Direct (planned)", false)
    ];
}
