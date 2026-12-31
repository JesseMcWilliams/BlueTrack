using BlueTrack.Api.Models;

namespace BlueTrack.Api.Reports;

/// <summary>D-220: a report as an export knows it -- its key (the audit EntityKey), file-name stem and title (the sheet name and audit text).</summary>
public sealed record ReportExportInfo(string Key, string FileStem, string Title);

/// <summary>
/// D-220: every exportable report and its columns, defined explicitly (no
/// reflection over the DTOs): the same headers, in the same order, as the
/// report's grid on its page (App/Web/src/views/reports). Where the grid
/// combines several fields in one cell, so does the export, in the same
/// words. Action columns (Link, Accept, ...) aren't exported. Change a grid
/// and its columns here together.
/// </summary>
public static class ReportExports
{
    public static readonly ReportExportInfo OverdueAtRisk = new("overdue-at-risk", "OverdueAtRisk", "Overdue / At-Risk");
    public static readonly ReportExportInfo StageStatusSummary = new("stage-status-summary", "StageStatusSummary", "Stage/Status Summary");
    public static readonly ReportExportInfo ReconciliationReview = new("reconciliation-review-queue", "ReconciliationReview", "Reconciliation Review");
    public static readonly ReportExportInfo PossibleMatches = new("possible-matches", "PossibleAccountMatches", "Possible Account Matches");
    public static readonly ReportExportInfo UnresolvedEntitlementMembers = new("unresolved-entitlement-members", "UnresolvedEntitlementMembers", "Unresolved Entitlement Members");
    public static readonly ReportExportInfo RiskScore = new("risk-score", "RiskScore", "Risk Score");
    public static readonly ReportExportInfo RiskExceptionSod = new("risk-exception-sod", "RiskExceptionSoD", "Risk Exception SoD");
    public static readonly ReportExportInfo DiscoveredAccounts = new("discovered-accounts", "DiscoveredAccounts", "Discovered Accounts");
    public static readonly ReportExportInfo DecomSafes = new("decom-safes", "SafesFlaggedForDeletion", "Safes Flagged for Deletion");
    public static readonly ReportExportInfo DecomAccounts = new("decom-accounts", "AccountsFlaggedForDeletion", "Accounts Flagged for Deletion");
    public static readonly ReportExportInfo KpiSummary = new("kpi-summary", "KpiSummary", "KPI Summary");
    public static readonly ReportExportInfo KpiBreakdown = new("kpi-breakdown", "KpiBreakdown", "KPI Breakdown");   // D-438
    public static readonly ReportExportInfo Trends = new("trends", "Trends", "Trends");
    public static readonly ReportExportInfo AuditLog = new("audit-log", "AuditLog", "Audit Log");
    public static readonly ReportExportInfo CpmHealth = new("cpm-health", "CpmHealth", "CPM Health");   // D-288
    public static readonly ReportExportInfo AccountUse = new("account-use", "LogonAndReconcileAccounts", "Logon and Reconcile Accounts");   // D-390
    public static readonly ReportExportInfo PendingAccounts = new("pending-accounts", "PendingAccounts", "Pending Accounts");   // D-391
    public static readonly ReportExportInfo DatabaseUsage = new("database-usage", "DatabaseUsage", "Database Usage");   // D-392
    public static readonly ReportExportInfo Accounts = new("accounts", "Accounts", "Accounts");   // D-318
    public static readonly ReportExportInfo SafeAdministrators = new("safe-administrators", "SafeAdministrators", "Safe Administrators");   // D-335
    public static readonly ReportExportInfo SafeAdministratorsByPerson = new("safe-administrators-by-person", "SafeAdministratorsByPerson", "Safe Administrators by person");   // D-335
    public static readonly ReportExportInfo DnaHardCodedCredentials = new("dna-hard-coded-credentials", "DnaHardCodedCredentials", "DNA Hard-Coded Credentials");   // D-345
    public static readonly ReportExportInfo CyberArkApplications = new("cyberark-applications", "CyberArkApplications", "CyberArk Applications");   // D-419
    public static readonly ReportExportInfo CyberArkApplicationSafes = new("cyberark-application-safes", "CyberArkApplicationSafes", "CyberArk Application Safes");   // D-419
    public static readonly ReportExportInfo SafeAccess = new("safe-access", "SafeAccess", "Safe Access");   // D-419
    public static readonly ReportExportInfo DnaAccounts = new("dna-accounts", "DnaAccounts", "DNA Accounts");   // D-419
    public static readonly ReportExportInfo Targets = new("targets", "Targets", "Targets");   // D-420
    public static readonly ReportExportInfo AccessGroups = new("access-groups", "AccessGroups", "Access Groups");   // D-420
    public static readonly ReportExportInfo RiskExceptions = new("risk-exceptions", "RiskExceptions", "Risk Exceptions");   // D-420
    public static readonly ReportExportInfo Applications = new("applications", "Applications", "Applications");   // D-420
    public static readonly ReportExportInfo SafeList = new("safe-list", "Safes", "Safes");   // D-423

    // The pages show every date as yyyy-MM-dd (formatDate), so the exports do too.
    private static DateOnly? Day(DateTime? value) => value is { } v ? DateOnly.FromDateTime(v) : null;
    private static string YesNo(bool value) => value ? "Yes" : "No";
    private static string? YesNo(bool? value) => value is { } v ? YesNo(v) : null;

    /// <summary>D-390: "Logon (2); Reconcile (5)", as the Accounts list's Used as column; null when neither.</summary>
    public static string? UsedAs(int logon, int reconcile)
    {
        var parts = new List<string>();
        if (logon > 0) parts.Add($"Logon ({logon})");
        if (reconcile > 0) parts.Add($"Reconcile ({reconcile})");
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    public static readonly IReadOnlyList<ExportColumn<AccountProgressSummary>> OverdueAtRiskColumns =
    [
        new("Account", r => r.AccountName),
        new("Stage", r => r.StageName),
        new("Status", r => r.StatusName),
        new("Risk Level", r => r.RiskLevelName),
        new("Owner", r => r.OwnerName),
        new("Target Remediation Date", r => Day(r.TargetRemediationDate))
    ];

    /// <summary>
    /// D-231: the Audit Log Viewer's grid (AuditLogViewer.vue), its five columns in
    /// order. Unlike the reports, Occurred At keeps the time (an audit row needs it):
    /// the stored UTC value, to the second, as the grid shows it (UTC, unconverted);
    /// the header says so. Reason and the field changes appear only in the grid's
    /// click-to-expand row, so they aren't exported.
    /// </summary>
    public static readonly IReadOnlyList<ExportColumn<AuditEventSummary>> AuditLogColumns =
    [
        new("Occurred At (UTC)", r => r.OccurredAt.AddTicks(-(r.OccurredAt.Ticks % TimeSpan.TicksPerSecond))),
        new("Event Type", r => r.EventTypeName),
        new("By", r => r.PerformedByName),
        new("Entity", r => string.Join(" ", new[] { r.EntityName, r.EntityKey }.Where(v => !string.IsNullOrEmpty(v)))),
        new("Detail", r => r.Detail)
    ];

    public static readonly IReadOnlyList<ExportColumn<ReconciliationReviewItem>> ReconciliationReviewColumns =
    [
        new("Self-Hosted Account", r => $"{r.SelfHostedAccountName} ({r.SelfHostedUserName}@{r.SelfHostedAddress})"),
        new("Privilege Cloud Account", r => $"{r.PrivCloudAccountName} ({r.PrivCloudUserName}@{r.PrivCloudAddress})"),
        new("Match Method", r => r.MatchMethod),
        new("Confidence", r => r.MatchConfidence),
        new("Matched Date", r => Day(r.MatchedDate)),
        new("Notes", r => r.Notes)
    ];

    // PossibleAccountMatches.vue's methodLabels.
    private static readonly IReadOnlyDictionary<string, string> MatchMethodLabels = new Dictionary<string, string>
    {
        ["FeedShortName"] = "Same host name",
        ["FeedDnsForward"] = "Same IP address (DNS)",
        ["FeedDnsReverse"] = "Reverse DNS"
    };

    public static readonly IReadOnlyList<ExportColumn<PossibleMatchRow>> PossibleMatchesColumns =
    [
        new("Other system's account", r => $"{r.FeedUserName} on {r.FeedAddress} ({r.FeedSourceName})"),
        new("CyberArk account", r => $"{r.CyberArkAccountName} ({r.CyberArkUserName} on {r.CyberArkAddress}, {r.CyberArkSourceName})"),
        new("Why", r =>
        {
            var label = MatchMethodLabels.TryGetValue(r.MatchMethod, out var l) ? l : r.MatchMethod;
            return string.IsNullOrWhiteSpace(r.Reason) ? label : $"{label}: {r.Reason}";
        }),
        new("Found", r => Day(r.MatchedDate))
    ];

    public static readonly IReadOnlyList<ExportColumn<UnresolvedEntitlementMember>> UnresolvedEntitlementMembersColumns =
    [
        new("Safe", r => r.SafeName),
        new("Member Type", r => r.MemberType),
        new("Name", r => r.MemberName),
        new("Member ID", r => r.UnresolvedMemberId),
        new("Resolution", r => ResolutionText(r)),
        new("Membership Expiration", r => Day(r.MembershipExpirationDate)),
        new("Snapshot Date", r => Day(r.SnapshotDate))
    ];

    /// <summary>D-232: the page's Resolution column, in words.</summary>
    public static string ResolutionText(UnresolvedEntitlementMember r) => r.ResolutionMethod switch
    {
        null => "Unresolved",
        EntitlementResolutionMethods.ById => $"By ID: {r.ResolvedToName}",
        EntitlementResolutionMethods.ByName => $"Matched by name: {r.ResolvedToName}",
        EntitlementResolutionMethods.Manual => $"Linked by {r.ResolvedByName}: {r.ResolvedToName}",
        EntitlementResolutionMethods.External => $"External / cloud role (by {r.ResolvedByName})" + (string.IsNullOrEmpty(r.ResolutionNote) ? "" : $": {r.ResolutionNote}"),
        var other => other
    };

    /// <summary>
    /// D-318: the Accounts export. Its headers are the ones the Accounts import reads back (AccountProgressImportService):
    /// "Account Key" finds the account, the identity columns are only for reading, and the rest are the editable fields.
    /// </summary>
    public static readonly IReadOnlyList<ExportColumn<AccountProgressExportRow>> AccountsColumns =
    [
        new("Account Key", r => r.AccountKey),
        new("Username", r => r.UserName),
        new("Address", r => r.Address),
        new("Account Name", r => r.AccountName),
        new("Safe", r => r.SafeName),
        // D-382: read only, like the identity columns; the import ignores them.
        new("CPM Status", r => r.CPMStatus),
        new("Managed by the CPM", r => r.AutoManaged is { } managed ? YesNo(managed) : null),
        new("Used As", r => UsedAs(r.UsedAsLogonCount, r.UsedAsReconcileCount)),   // D-390, read only
        new("Stage", r => r.StageName),
        new("Status", r => r.StatusName),
        new("Risk Level", r => r.RiskLevelName),
        new("Account Type", r => r.AccountTypeName),
        new("Source of Record", r => r.SORName),
        new("Application", r => r.ApplicationName),
        new("Owner", r => r.OwnerName),
        new("Business Unit", r => r.BusinessUnit),
        new("Target Remediation Date", r => Day(r.TargetRemediationDate)),
        new("Actual Completion Date", r => Day(r.ActualCompletionDate)),
        new("Notes", r => r.Notes),
        new("Risk Score Override", r => r.OverrideRiskScore),   // D-323
        new("Override Reason", r => r.OverrideReason)
    ];

    public static readonly IReadOnlyList<ExportColumn<RiskScoreReportRow>> RiskScoreColumns =
    [
        new("Account", r => r.AccountName),
        new("Computed", r => r.ComputedRiskScore),
        new("Override", r => r.OverrideRiskScore),
        new("Effective", r => r.EffectiveRiskScore),
        new("Risk Band", r => r.RiskScoreBandName),
        new("Stale?", r => YesNo(r.IsRiskScoreStale)),
        new("Last Calculated", r => Day(r.RiskScoreCalculatedDate))
    ];

    public static readonly IReadOnlyList<ExportColumn<RiskExceptionSodViolation>> RiskExceptionSodColumns =
    [
        new("Exception ID", r => r.ExceptionID),
        new("Account", r => r.AccountName),
        new("User", r => r.UserDisplayName),
        new("Linked On", r => Day(r.OccurredAt))
    ];

    public static readonly IReadOnlyList<ExportColumn<DiscoveredAccount>> DiscoveredAccountsColumns =
    [
        new("Account", r => r.SamAccountName
            + (string.IsNullOrEmpty(r.DisplayName) ? "" : $" ({r.DisplayName})")
            + (r.IsEnabled ? "" : " [disabled]")),
        new("Domain", r => r.DomainName),
        new("Account Class", r => r.AccountClass),
        new("Owner", r => r.OwnerSamAccountName is null ? null
            : r.OwnerSamAccountName + (string.IsNullOrEmpty(r.OwnerDisplayName) ? "" : $" ({r.OwnerDisplayName})")),
        new("Matched By", r => DiscoveredAccountMatchedBy(r)),
        new("Risk Score", r => r.ComputedRiskScore),
        new("Risk Band", r => r.RiskScoreBandName),
        new("Found By", r => r.FoundBy),                          // D-385
        new("Discovery OU", r => r.ScopeDistinguishedName),       // D-385
        new("Created in AD", r => Day(r.WhenCreated)),            // D-385
        new("First Discovered", r => Day(r.DiscoveredDate)),
        new("Last Seen", r => Day(r.LastSeenDate))
    ];

    /// <summary>D-233: the Matched by cell, in the page's words: how the class was set, then how the owner was found.</summary>
    public static string? DiscoveredAccountMatchedBy(DiscoveredAccount r)
    {
        var classPart = r.ClassSource switch
        {
            "Manual" => "Manual",
            "Scope" => r.ScopeDistinguishedName is null ? "Discovery OU" : $"Discovery OU: {r.ScopeDistinguishedName}",   // D-385
            "Default" => "No rule matched (default)",
            "Rule" when r.ClassRuleType is not null => r.ClassRuleType switch
            {
                "OU" => $"OU rule: distinguished name {OperatorWords(r.ClassRuleOperator)} \"{r.ClassRuleValue}\"",
                _ => $"{r.ClassRuleType} rule: {r.ClassRuleAttributeName} {OperatorWords(r.ClassRuleOperator)}"
                    + (r.ClassRuleOperator == "IsSet" ? "" : $" \"{r.ClassRuleValue}\"")
            },
            "Rule" => "Rule (since removed)",
            _ => null
        };
        var ownerPart = r.OwnerSource switch
        {
            "Name" => "owner by name",
            "EmployeeId" => "owner by employee ID",
            "Manual" => "owner set manually",
            "Ambiguous" => "owner ambiguous (shared employee ID)",
            _ => null
        };
        return classPart is null ? ownerPart : ownerPart is null ? classPart : $"{classPart}; {ownerPart}";
    }

    private static string? OperatorWords(string? op) => op switch
    {
        "Equals" => "equals",
        "Contains" => "contains",
        "StartsWith" => "starts with",
        "EndsWith" => "ends with",
        "IsSet" => "is set",
        "Pattern" => "matches",
        _ => op
    };

    public static readonly IReadOnlyList<ExportColumn<DecomSafeRow>> DecomSafesColumns =
    [
        new("Safe", r => r.SafeName),
        new("Source", r => r.SourceSystemName),
        new("Application", r => r.ApplicationName),
        new("Accounts not yet deleted", r => r.ActiveAccountCount),
        new("Deleted accounts", r => r.DeletedAccountCount)
    ];

    /// <summary>D-345: as DnaHardCodedCredentials.vue's grid, with the columns it shows under each one. The credential text is DNA's, masked.</summary>
    public static readonly IReadOnlyList<ExportColumn<Dna.DnaHardCoded>> DnaHardCodedCredentialsColumns =
    [
        new("Machine", r => r.MachineName),
        new("Machine type", r => r.MachineType),
        new("OS version", r => r.OsVersion),
        new("Application server", r => r.ApplicationServer),
        new("Application", r => r.ApplicationName),
        new("Site", r => r.SiteName),
        new("Account", r => r.AccountName),
        new("File", r => r.HardCodedInFile),
        new("Where in the file (masked)", r => r.CredentialLocation),
        new("Password length", r => r.PasswordLength),
        new("Target system", r => r.TargetSystemAddress),
        new("Target type", r => r.TargetSystemType),
        new("Details", r => r.Details),
        new("Scan date", r => Day(r.ScannedAt)),
        new("Workbook", r => r.SourceFile)
    ];

    /// <summary>D-419: as CyberArkApplications.vue's grid. Each cell's second line follows in parentheses.</summary>
    public static readonly IReadOnlyList<ExportColumn<CyberArkApplicationSummary>> CyberArkApplicationsColumns =
    [
        new("AppID", r => string.IsNullOrEmpty(r.Location) ? r.AppId : $"{r.AppId} ({r.Location})"),
        new("Description", r => r.Description),
        new("Business owner", r => string.IsNullOrEmpty(r.BusinessOwnerEmail) ? r.BusinessOwnerName : $"{r.BusinessOwnerName} ({r.BusinessOwnerEmail})".TrimStart()),
        new("Status", r => ApplicationStatus(r)),
        new("Allowed hours", r => AllowedHours(r.AccessPermittedFrom, r.AccessPermittedTo)),
        new("Authentication", r => r.Authentications.Count == 0 ? "None read" : string.Join("; ", r.Authentications.Select(AuthMethod))),
        new("Accounts it can retrieve", r => r.AccountCount),
        new("Safes", r => r.SafeCount),
        new("Highest risk score", r => r.HighestRiskScore),
        new("Application risk score", r => r.ApplicationRiskScore),
        new("Percent after its methods", r => r.ApplicationRiskScore is null ? null : r.RiskFactorPercent)
    ];

    /// <summary>D-419: as CyberArkApplicationDetail.vue's Safes grid.</summary>
    public static readonly IReadOnlyList<ExportColumn<CyberArkApplicationSafe>> CyberArkApplicationSafesColumns =
    [
        new("Safe", r => r.SafeName),
        new("Accounts", r => r.AccountCount),
        new("Highest risk score", r => r.HighestRiskScore),
        new("How", r => r.AccessPaths)
    ];

    /// <summary>D-419: as SafeAccessReport.vue's grid; "Accounts reviewed" is split into its two numbers.</summary>
    public static readonly IReadOnlyList<ExportColumn<SafeAccessReportRow>> SafeAccessColumns =
    [
        new("Safe", r => r.SafeName),
        new("Source", r => r.Source),
        new("Policy", r => r.PolicyName),
        new("Result", r => r.IsCompliant switch { true => "Passed", false => "Failed", null => "No policy" }),
        new("What failed", r => r.Problems.Count == 0 ? null : string.Join("; ", r.Problems)),
        new("Accounts reviewed", r => r.ReviewedCount),
        new("Accounts", r => r.AccountCount)
    ];

    /// <summary>D-419: as DnaAccounts.vue's grid; restricted columns arrive already blanked (DnaColumns.Blank).</summary>
    public static readonly IReadOnlyList<ExportColumn<Dna.DnaAccount>> DnaAccountsColumns =
    [
        new("Finding", r => r.SheetCode),
        new("Machine", r => JoinNonEmpty(" / ", r.MachineName, r.InstanceName, r.DatabaseName)),
        new("Machine type and OS", r => JoinNonEmpty(" · ", r.MachineType, r.OsVersion)),
        new("Account", r => r.AccountName),
        new("Display name", r => r.DisplayName == r.AccountName ? null : r.DisplayName),
        new("Description", r => r.AccountDescription),
        new("Unresolved SID", r => r.IsUnresolvedSid ? "Yes" : null),
        new("Category", r => r.AccountCategory),
        new("Group", r => FirstNonEmpty(r.PrivilegedDomainGroup, r.AccountGroup, r.Roles)),
        new("State", r => r.AccountState),
        new("Password age (days)", r => r.PasswordAgeDays),
        new("Last login", r => Day(r.LastLoginDate)),
        new("In BlueTrack", r => r.TrackedAccountKey is null ? "No" : r.TrackedAccountName),
        new("Tracked by", r => r.TrackedBy),
        new("Scan date", r => Day(r.ScannedAt)),
        new("Workbook", r => r.SourceFile)
    ];

    /// <summary>
    /// D-420: Targets as the Target Inventory import reads them (its template's columns, one per identifier type, in the
    /// template's order), so the file can be changed and imported back; then columns only for reading, which the import
    /// ignores. An identifier column holds the target's first value of that type; All identifiers lists every one.
    /// </summary>
    public static ReportTable TargetsTable(IReadOnlyList<TargetSummary> rows, IReadOnlyList<string> identifierTypes)
    {
        string[] fixedHeaders = ["TargetType", "TargetName", "RiskScore", "Description", "DiscoverySource", "Domain", "Tags"];
        string[] readOnly = ["Domain shown", "Application", "Linked to", "Accounts", "All identifiers", "Modified"];
        var headers = fixedHeaders.Concat(identifierTypes).Concat(readOnly).ToList();
        var data = rows.Select(r => new object?[] { r.TargetTypeCode, r.TargetName, r.RiskScore, r.Description, r.DiscoverySource, r.DomainName, Tags(r.Tags) }
            .Concat(identifierTypes.Select(type => (object?)r.Identifiers.FirstOrDefault(i => string.Equals(i.IdentifierType, type, StringComparison.OrdinalIgnoreCase))?.IdentifierValue))
            .Concat(new object?[]
            {
                r.Domain, r.ApplicationName, r.LinkedToTargetName, r.AccountCount,
                r.Identifiers.Count == 0 ? null : string.Join("; ", r.Identifiers.Select(i => $"{i.IdentifierType}: {i.IdentifierValue}")),
                Day(r.ModifiedDate)
            })
            .ToArray()).ToList();
        return new ReportTable(headers, data);
    }

    /// <summary>D-420: Access Groups as the Access Group Inventory import reads them, then columns only for reading.</summary>
    /// <summary>D-423: the Safes list's columns, as on the page.</summary>
    public static readonly IReadOnlyList<ExportColumn<SafeListRow>> SafeListColumns =
    [
        new("Safe", r => r.SafeName),
        new("Source", r => r.Source),
        new("Application", r => r.ApplicationCode is null ? null : $"{r.ApplicationCode} - {r.ApplicationName}"),
        new("Accounts", r => r.AccountCount),
        new("Highest risk score", r => r.HighestRiskScore),
        new("Risk band", r => r.HighestRiskBandName),
        new("CPM", r => r.ManagingCPM),
        new("Members", r => r.MemberCount),
        new("Safe Access Policy", r => r.PolicyName),
        new("Policy result", r => r.PolicyResult switch { "NoPolicy" => "No policy applies", "NotChecked" => "Not checked", var v => v }),
    ];

    public static readonly IReadOnlyList<ExportColumn<AccessGroupSummary>> AccessGroupsColumns =
    [
        new("GroupName", r => r.GroupName),
        new("GroupIdentifier", r => r.GroupIdentifier),
        new("GroupScope", r => r.GroupScope),
        new("BaseRiskScore", r => r.BaseRiskScore),
        new("Description", r => r.Description),
        new("Tags", r => Tags(r.Tags)),
        new("Computed risk score", r => r.ComputedRiskScore),
        new("Found on target", r => r.FoundOnTargetName),
        new("Source of record", r => r.SorTypeName),
        new("Source of record address", r => r.SorAddress),
        new("Discovery source", r => r.DiscoverySource),
        new("Modified", r => Day(r.ModifiedDate))
    ];

    /// <summary>D-420: Applications as the Applications import reads them, then what uses each (only for reading).</summary>
    public static readonly IReadOnlyList<ExportColumn<ApplicationDetail>> ApplicationsColumns =
    [
        new("ApplicationCode", r => r.ApplicationCode),
        new("ApplicationName", r => r.ApplicationName),
        new("Description", r => r.Description),
        new("OwnerName", r => r.OwnerName),
        new("OwnerEmail", r => r.OwnerEmail),
        new("TechnicalName", r => r.TechnicalName),
        new("TechnicalEmail", r => r.TechnicalEmail),
        new("Notes", r => r.Notes),
        new("Safes", r => r.SafeCount),
        new("Accounts", r => r.AccountCount),
        new("Targets", r => r.TargetCount),
        new("Risk exceptions", r => r.ExceptionCount)
    ];

    /// <summary>
    /// D-420: as RiskExceptionsList.vue's grid, with the justification, ticket and source. Not the import's columns: that
    /// import brings in exceptions approved in another tool, and refuses one it has already imported.
    /// </summary>
    public static readonly IReadOnlyList<ExportColumn<RiskExceptionSummary>> RiskExceptionsColumns =
    [
        new("Exception ID", r => r.ExceptionID),
        new("Scope", r => r.ScopeType),
        new("Applies to", r => r.ScopeName),
        new("Justification", r => r.Justification),
        new("Requested by", r => r.RequestedByName),   // D-426
        new("Approvals", r => r.ApprovalsRequired == 0 ? null : $"{r.ApprovalCount} of {r.ApprovalsRequired}"),   // D-426
        new("Approved by", r => r.ApprovedByName),
        new("Approval date", r => r.ApprovalDate is { } d ? DateOnly.FromDateTime(d) : (DateOnly?)null),
        new("Review date", r => DateOnly.FromDateTime(r.ReviewDate)),
        new("Status", r => r.StatusName),
        new("Ticket", r => r.ExternalTicketReference),
        new("Source tool", r => r.SourceTool),
        new("Source ID", r => r.SourceExceptionId),
        new("Source URL", r => r.SourceUrl)
    ];

    private static string? Tags(IReadOnlyList<string> tags) => tags.Count == 0 ? null : string.Join(", ", tags);

    // D-419: the same words as cyberArkApplicationFormat.js and the page's status cell.
    private static string ApplicationStatus(CyberArkApplicationSummary r)
    {
        var status = r.IsDeletedInSource ? "Deleted in CyberArk" : r.Disabled == true ? "Disabled" : "Enabled";
        if (string.IsNullOrEmpty(r.ExpirationDate)) return status;
        var expires = DateTime.TryParse(r.ExpirationDate, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)
            ? date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            : r.ExpirationDate;
        return $"{status} (expires {expires})";
    }

    private static string? AllowedHours(int? from, int? to) =>
        from is null || to is null ? null : from == 0 && to == 24 ? "Any time" : $"{from}:00 to {to}:00";

    private static string AuthMethod(CyberArkApplicationAuthentication a)
    {
        var value = a.AuthValue ?? JoinNonEmpty("; ", a.Subject, a.Issuer, a.SubjectAlternativeName);
        return string.IsNullOrEmpty(value) ? a.AuthType : $"{a.AuthType}: {value}";
    }

    private static string? JoinNonEmpty(string separator, params string?[] values)
    {
        var parts = values.Where(v => !string.IsNullOrEmpty(v)).ToList();
        return parts.Count == 0 ? null : string.Join(separator, parts);
    }

    private static string? FirstNonEmpty(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrEmpty(v));

    /// <summary>D-335: as SafeAdministrators.vue's By Safe grid.</summary>
    public static readonly IReadOnlyList<ExportColumn<SafeAdministratorRow>> SafeAdministratorsColumns =
    [
        new("Safe", r => r.SafeName),
        new("Source", r => r.SourceSystemName),
        new("Person", r => r.PersonName),
        new("Name", r => r.DisplayName),
        new("Enabled", r => YesNo(r.IsEnabled)),
        new("Manage Safe", r => YesNo(r.ManageSafe)),
        new("Manage Safe Members", r => YesNo(r.ManageSafeMembers)),
        new("Full rights", r => YesNo(r.FullRights)),
        new("How", r => r.AccessPaths),
        new("Built-in", r => YesNo(r.IsBuiltIn))
    ];

    /// <summary>D-335: as SafeAdministrators.vue's By person grid.</summary>
    public static readonly IReadOnlyList<ExportColumn<SafeAdministratorPerson>> SafeAdministratorsByPersonColumns =
    [
        new("Person", r => r.PersonName),
        new("Name", r => r.DisplayName),
        new("Enabled", r => YesNo(r.IsEnabled)),
        new("Safes", r => r.Safes),
        new("Manage Safe", r => r.ManageSafeSafes),
        new("Manage Safe Members", r => r.ManageSafeMembersSafes),
        new("Full rights", r => r.FullRightsSafes),
        new("Built-in", r => YesNo(r.IsBuiltIn))
    ];

    /// <summary>D-390: as AccountUseReport.vue's grid.</summary>
    public static readonly IReadOnlyList<ExportColumn<AccountUseReportRow>> AccountUseColumns =
    [
        new("Account", r => r.CyberArkName),
        new("Username", r => r.UserName),
        new("Address", r => r.Address),
        new("Safe", r => r.SafeName),
        new("Source", r => r.SourceSystemName),
        new("In BlueTrack", r => r.AccountKey is null ? "No" : r.IsDeleted ? "Deleted" : "Yes"),
        new("Logon account for", r => r.LogonUses),
        new("Reconcile account for", r => r.ReconcileUses),
        new("Used in Safes", r => r.UsingSafes),
        new("CPM Status", r => r.CPMStatus),
        new("Failing since", r => Day(r.CpmFailureSince)),
        new("Last verified", r => Day(r.LastVerifiedDate)),
        new("Last reconciled", r => Day(r.LastReconciledDate)),
        new("Last changed", r => Day(r.LastCPMModifiedDate))
    ];

    /// <summary>D-391: as PendingAccounts.vue's grid, with the fields it shows under each cell as columns of their own.</summary>
    public static readonly IReadOnlyList<ExportColumn<PendingAccounts.PendingAccount>> PendingAccountColumns =
    [
        new("Platform type", r => r.PlatformType),
        new("Account type", r => r.AccountType),
        new("Address", r => r.Address),
        new("Domain", r => r.Domain),
        new("Username", r => r.UserName),
        new("Display name", r => r.UserDisplayName),
        new("Privileged", r => YesNo(r.IsPrivileged)),
        new("Privileged because", r => r.PrivilegedCriteria),
        new("Enabled", r => YesNo(r.IsEnabled)),
        new("Groups", r => r.OsGroups),
        new("OS", r => r.OsVersion),
        new("Organizational unit", r => r.OrganizationalUnit),
        new("SID", r => r.Sid),
        new("Last logon", r => Day(r.LastLogonAt)),
        new("Password set", r => Day(r.PasswordLastSetAt)),
        new("Password never expires", r => YesNo(r.PasswordNeverExpires)),
        new("Discovered", r => Day(r.DiscoveredAt)),
        new("Dependencies", r => r.DependencyCount),
        new("In BlueTrack", r => r.TrackedAccountName),
        new("BlueTrack source", r => r.TrackedSource),
        new("Tracked by", r => r.TrackedBy)
    ];

    /// <summary>D-392: Admin > Database Usage's tables, in bytes so a spreadsheet can add them up.</summary>
    public static readonly IReadOnlyList<ExportColumn<Models.DatabaseTableUsage>> DatabaseUsageColumns =
    [
        new("Table", r => $"{r.SchemaName}.{r.TableName}"),
        new("Area", r => r.Area),
        new("Rows", r => r.RowCount),
        new("Size (bytes)", r => r.ReservedBytes),
        new("Data (bytes)", r => r.DataBytes),
        new("Indexes (bytes)", r => r.IndexBytes),
        new("Unused (bytes)", r => r.UnusedBytes)
    ];

    /// <summary>D-288: as CpmHealth.vue's grid.</summary>
    public static readonly IReadOnlyList<ExportColumn<CpmHealthRow>> CpmHealthColumns =
    [
        new("Account", r => r.AccountName),
        new("Username", r => r.UserName),
        new("Address", r => r.Address),
        new("Safe", r => r.SafeName),
        new("Platform", r => r.PlatformId),
        new("Source", r => r.SourceSystemName),
        new("Failing since", r => Day(r.CpmFailureSince)),
        new("Last CPM action", r => r.LastCPMAction is null ? null : $"{r.LastCPMAction} ({r.LastCPMActionResult})"),
        new("Last verified", r => Day(r.LastVerifiedDate)),
        new("Last changed", r => Day(r.LastCPMModifiedDate)),
        new("Managed by the CPM", r => r.AutoManaged is { } m ? YesNo(m) + (string.IsNullOrEmpty(r.ManualReason) ? "" : $" ({r.ManualReason})") : null),
        new("Owner", r => r.OwnerName),
        new("Stage", r => r.StageName),
        new("Status", r => r.StatusName)
    ];

    public static readonly IReadOnlyList<ExportColumn<DecomAccountRow>> DecomAccountsColumns =
    [
        new("Username", r => string.IsNullOrEmpty(r.UserName) ? $"{r.AccountName} (no username)" : r.UserName),
        new("Address", r => r.Address),
        new("Account Name", r => r.AccountName),
        new("Safe", r => r.SafeName),
        new("Source", r => r.SourceSystemName),
        new("Flagged by", r => string.Join(", ", new[] { r.InFlaggedSafe ? "Safe flagged" : null, r.NameFlagged ? "Name flagged" : null }.OfType<string>())),
        new("Note", r => (r.IsDeleted ? "Deleted" : "Not deleted yet.") + (string.IsNullOrEmpty(r.OtherSafes) ? "" : $" Also in: {r.OtherSafes}"))
    ];

    /// <summary>
    /// The Stage/Status grid is a pivot: one row per stage (in stage order), a
    /// column per status (in the order the rows list them), then Total --
    /// StageStatusFunnelSummary.vue's statuses/stages/countFor/stageTotal.
    /// </summary>
    public static ReportTable StageStatusTable(IReadOnlyList<StageStatusFunnelRow> rows)
    {
        var statuses = rows.Select(r => r.StatusName).Distinct().ToList();
        var stages = rows.GroupBy(r => r.StageOrder).OrderBy(g => g.Key).Select(g => g.First().StageName).ToList();
        var headers = new List<string> { "Stage" };
        headers.AddRange(statuses);
        headers.Add("Total");

        var table = stages.Select(stage =>
        {
            var cells = new List<object?> { stage };
            cells.AddRange(statuses.Select(status =>
                (object?)(rows.FirstOrDefault(r => r.StageName == stage && r.StatusName == status)?.AccountCount ?? 0)));
            cells.Add(rows.Where(r => r.StageName == stage).Sum(r => r.AccountCount));
            return cells.ToArray();
        }).ToList();
        return new ReportTable(headers, table);
    }

    /// <summary>KpiSummary.vue's ratios (D-326: five, from everything discovered): KPI, Count ("n / d", as shown), Percentage (one decimal; "N/A" with no denominator).</summary>
    public static ReportTable KpiTable(KpiSummary s)
    {
        (string Label, int Numerator, int Denominator)[] kpis =
        [
            ("All Accounts vs. Everything Discovered", s.TotalAccounts, s.DiscoveredAccounts),   // D-326
            ("Accounts In Scope vs. All Accounts", s.InScopeAccounts, s.TotalAccounts),
            ("Accounts Onboarded vs. Accounts In Scope", s.OnboardedAccounts, s.InScopeAccounts),
            ("Accounts Managed vs. Onboarded", s.ManagedAccounts, s.OnboardedAccounts),
            ("Accounts Managed vs. Compliance (% of Managed that are Compliant)", s.CompliantAccounts, s.ManagedAccounts)
        ];
        static object Percent(int numerator, int denominator) =>
            denominator == 0 ? "N/A" : Math.Round((double)numerator / denominator * 100, 1, MidpointRounding.AwayFromZero);

        // D-438 (step 14b): with a comparison, the earlier snapshot's count and percentage, and the change in each.
        // Everything discovered isn't in the snapshot, so its row has no earlier values.
        if (s.Comparison is { } c)
        {
            var day = c.SnapshotDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            (int Numerator, int Denominator)?[] earlier =
            [
                null,
                (c.InScopeAccounts, c.TotalAccounts),
                (c.OnboardedAccounts, c.InScopeAccounts),
                (c.ManagedAccounts, c.OnboardedAccounts),
                (c.CompliantAccounts, c.ManagedAccounts)
            ];
            return new ReportTable(["KPI", "Count", "Percentage", $"Count on {day}", $"Percentage on {day}", "Change in count", "Change in percentage points"],
                kpis.Select((k, i) =>
                {
                    var e = earlier[i];
                    var now = Percent(k.Numerator, k.Denominator);
                    var then = e is { } v ? Percent(v.Numerator, v.Denominator) : null;
                    return new object?[]
                    {
                        k.Label,
                        $"{k.Numerator} / {k.Denominator}",
                        now,
                        e is { } a ? $"{a.Numerator} / {a.Denominator}" : null,
                        then,
                        e is { } b ? k.Numerator - b.Numerator : null,
                        now is double n && then is double p ? Math.Round(n - p, 1, MidpointRounding.AwayFromZero) : null
                    };
                }).ToList());
        }

        return new ReportTable(["KPI", "Count", "Percentage"], kpis.Select(k => new object?[]
        {
            k.Label,
            $"{k.Numerator} / {k.Denominator}",
            Percent(k.Numerator, k.Denominator)
        }).ToList());
    }

    /// <summary>
    /// D-438 (step 14b): KpiSummary.vue's breakdown: one row per Application or business unit ("(No Application)" /
    /// "(No business unit)" for the rest), its counts and % Compliant (Compliant of In Scope, as Trends' % complete).
    /// </summary>
    public static ReportTable KpiBreakdownTable(string by, IReadOnlyList<KpiBreakdownRow> rows)
    {
        var byApplication = by == Data.ReportsRepository.ByApplication;
        return new ReportTable(
            [byApplication ? "Application" : "Business Unit", "All Accounts", "In Scope", "Onboarded", "Managed", "Compliant", "Archived", "% Compliant"],
            rows.Select(r => new object?[]
            {
                r.Key is null ? (byApplication ? "(No Application)" : "(No business unit)") : r.Name ?? r.Key,
                r.TotalAccounts, r.InScopeAccounts, r.OnboardedAccounts, r.ManagedAccounts, r.CompliantAccounts, r.ArchivedAccounts,
                r.InScopeAccounts == 0 ? "N/A" : Math.Round((double)r.CompliantAccounts / r.InScopeAccounts * 100, 1, MidpointRounding.AwayFromZero)
            }).ToList());
    }

    /// <summary>
    /// D-221: one row per period, all three charts' series side by side: Period and
    /// Snapshot Date, the accounts at each stage, Total / In Scope / Compliant /
    /// % Complete (blank with nothing in scope), then the accounts at each risk level
    /// and "Not set". The same table as the page's "Show data tables", in one sheet.
    /// </summary>
    public static ReportTable TrendsTable(TrendsReport report)
    {
        var headers = new List<string> { "Period", "Snapshot Date" };
        headers.AddRange(report.Stages.Select(s => $"Stage: {s.Name}"));
        headers.AddRange(["Total Accounts", "In Scope", "Compliant", "% Complete"]);
        headers.AddRange(report.RiskLevels.Select(r => $"Risk: {r.Name}"));
        headers.AddRange(["Planned by target date", "Overdue"]);   // D-336, last so the earlier columns keep their places

        var rows = report.Periods.Select(p =>
        {
            var cells = new List<object?> { p.PeriodStart, p.SnapshotDate };
            cells.AddRange(p.StageCounts.Select(c => (object?)c));
            cells.AddRange([p.TotalAccounts, p.InScopeAccounts, p.CompliantAccounts, p.PercentComplete]);
            cells.AddRange(p.RiskCounts.Select(c => (object?)c));
            cells.AddRange([p.PlannedAccounts, p.OverdueAccounts]);
            return cells.ToArray();
        }).ToList();
        return new ReportTable(headers, rows);
    }
}
