namespace BlueTrack.Api.Auth;

/// <summary>
/// Mirrors the confirmed permission catalog in web.app_permission
/// (D-05, D-61). The catalog itself lives in the database, not here --
/// these are just typed handles onto it so an [Authorize(Policy = ...)]
/// attribute can't typo a permission name.
/// </summary>
public static class Permissions
{
    public const string ViewDashboard = "ViewDashboard";
    public const string EditAccountProgress = "EditAccountProgress";
    public const string ApproveExceptions = "ApproveExceptions";
    public const string ManageIdentityProviders = "ManageIdentityProviders";
    public const string ManageGroupRoleMapping = "ManageGroupRoleMapping";
    public const string CuratePlatformMapping = "CuratePlatformMapping";
    public const string ConfirmReconciliation = "ConfirmReconciliation";
    public const string ReloadRights = "ReloadRights";
    public const string ManageRolesAndPermissions = "ManageRolesAndPermissions";
    public const string CurateApplicationMapping = "CurateApplicationMapping";
    public const string ManageSecretsStore = "ManageSecretsStore";
    public const string ManageFieldMetadata = "ManageFieldMetadata";
    public const string ViewAuditLog = "ViewAuditLog";
    public const string ManageApplicationConfiguration = "ManageApplicationConfiguration";
    public const string ViewDeploymentInfo = "ViewDeploymentInfo";
    public const string ManageNotifications = "ManageNotifications";
    public const string ManageCredentials = "ManageCredentials";
    public const string TriggerBackup = "TriggerBackup";
    public const string ManageTargets = "ManageTargets";
    public const string ManageAccessGroups = "ManageAccessGroups";
    public const string ViewRiskReport = "ViewRiskReport";
    public const string ManageRiskScoreBands = "ManageRiskScoreBands";
    public const string ViewRiskExceptionSodReport = "ViewRiskExceptionSodReport";
    public const string ViewDiscoveredAccounts = "ViewDiscoveredAccounts";
    public const string ManageDiscoveredAccounts = "ManageDiscoveredAccounts";
    public const string ManageDataSources = "ManageDataSources";
    public const string DeleteAccounts = "DeleteAccounts";
    public const string ManageApiKeys = "ManageApiKeys";   // D-243
    public const string ManageProgressRules = "ManageProgressRules";   // D-283/D-284
    public const string ManageSafeAccessPolicies = "ManageSafeAccessPolicies";   // D-300
    public const string ReviewAccountCompliance = "ReviewAccountCompliance";   // D-301
    public const string ViewDnaSensitiveColumns = "ViewDnaSensitiveColumns";   // D-344
    public const string RequestExceptions = "RequestExceptions";   // D-426
    public const string ShareViews = "ShareViews";   // D-440
    public const string ManageGoals = "ManageGoals";   // D-443
    public const string ScheduleReports = "ScheduleReports";   // D-444

    public static readonly IReadOnlyList<string> All =
    [
        ViewDashboard, EditAccountProgress, ApproveExceptions, ManageIdentityProviders,
        ManageGroupRoleMapping, CuratePlatformMapping, ConfirmReconciliation, ReloadRights,
        ManageRolesAndPermissions, CurateApplicationMapping, ManageSecretsStore,
        ManageFieldMetadata, ViewAuditLog, ManageApplicationConfiguration, ViewDeploymentInfo,
        ManageNotifications, ManageCredentials, TriggerBackup,
        ManageTargets, ManageAccessGroups, ViewRiskReport, ManageRiskScoreBands, ViewRiskExceptionSodReport,
        ViewDiscoveredAccounts, ManageDiscoveredAccounts, ManageDataSources, DeleteAccounts, ManageApiKeys, ManageProgressRules,
        ManageSafeAccessPolicies, ReviewAccountCompliance, ViewDnaSensitiveColumns, RequestExceptions, ShareViews, ManageGoals, ScheduleReports
    ];
}
