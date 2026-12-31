# Database

`App/Migrator` runs the scripts at the top level of this folder through
DbUp, in file-name order, recording each one in `dbo.SchemaVersions`. It
never reads the subfolders: `Manual/` holds scripts run by hand, and `Test/`
holds test-only seeds that CI applies to `BlueTrackTest` in a second run.

Every Migrator script uses DbUp's `$DatabaseName$` token for the target
database name, never a literal (D-89): the name comes from the
`Initial Catalog` of the connection string the Migrator is given. The
manual scripts that run through `sqlcmd` use its `$(DatabaseName)` variable
instead.

## Build order

| # | File | Purpose |
|---|---|---|
| 01 | `01_BlueTrack_Baseline_CoreSchema.sql` | The `dbo` schema: every dimension, staging, fact and bridge table for the CyberArk-mirroring/ETL side, with its reference rows. |
| 02 | `02_BlueTrack_Baseline_EtlLoads.sql` | The dbo load procedures (`usp_Load_*`), the name-pattern functions (`fn_MatchesNamePattern`, `fn_RegexSupported`, D-186), account reconciliation, `dim_date`, and the reporting and Power BI views. |
| 03 | `03_BlueTrack_Baseline_SourceImport.sql` | Operational: the `usp_Import_*` procedures that fill the `stg_*` tables from real exports, and `usp_Import_All` (source selection, D-176). |
| 04 | `04_BlueTrack_Baseline_WebSchema.sql` | The `web` schema (D-64): authentication, authorization, risk exceptions, audit, settings, secrets store, session cache, preferences, credentials/LDAP, notifications, risk scoring, AD account discovery, data feeds and account deletion, with confirmed reference rows; plus the two dbo columns that point into it. |
| 05 | `05_BlueTrack_Baseline_WebSeed.sql` | Starting data: identity providers (WindowsIntegrated on; DevFakeAuth, OIDC and SAML off), the bootstrap Admin role with every permission mapped to `BUILTIN\Administrators` (S-1-5-32-544), the default roles, Account Progress field metadata, and the data feeds' system user. |
| 06 | `06_BlueTrack_Baseline_WebLogic.sql` | Risk scoring procedures and functions, the audit-log purge procedure, the decommissioning views, Targets and links from account addresses (D-123, D-193), and **`usp_RunFullLoad`**, the nightly orchestrator. |

| 07 | `07_BlueTrack_ScheduledBackups.sql` | D-200: `web.app_config.ScheduledBackupTime` / `ScheduledBackupRetentionDays` and the `web.backup_run` history table. |
| 08 | `08_BlueTrack_LockTimeoutDefault.sql` | D-201: `LockTimeoutMinutes` defaults to 30 (new installs only; an install where someone has signed in keeps its value). |
| 09 | `09_BlueTrack_DefaultSignInProvider.sql` | D-205: `web.app_config.DefaultSignInProvider`, the explicit default sign-in method (set to the old implied default on first run). |
| 10 | `10_BlueTrack_AnalystRiskReport.sql` | D-208: the Analyst role gets `ViewRiskReport` (the Risk Score report), on existing installs too. |
| 11 | `11_BlueTrack_ConnectionTestAudit.sql` | D-210: the `ConnectionTest` audit event type, logged by the Secrets Store and Credentials Test buttons. |
| 12 | `12_BlueTrack_CyberArkSourceConfig.sql` | D-211: `web.cyberark_source_config` (the CyberArk sources' settings, edited on Admin > Data Sources), `fn_ExpandDateTokens` and `usp_Import_Configured`, the nightly job's Import step. |
| 13 | `13_BlueTrack_AccountInventoryFeed.sql` | D-212: `web.data_feed.SourceSystemKey` and the `AccountInventory` feed type; auto-advance now only for CyberArk (`PRIVCLOUD`/`SELFHOSTED`) accounts. |
| 14 | `14_BlueTrack_FeedAccountLinking.sql` | D-212: `vw_linked_feed_account` and `usp_Link_FeedAccounts` (a feed account CyberArk also has is linked, moved to Onboarded to Vault and audit-logged); the migration views ignore feed links. |
| 15 | `15_BlueTrack_ReportingViewsSkipLinkedFeedAccounts.sql` | D-214: `vw_export_account_progress`, `vw_powerbi_accounts` and the daily progress snapshot skip linked feed accounts, so they count an account once, as the app does. |
| 16 | `16_BlueTrack_BreakGlassAccounts.sql` | D-216: `web.break_glass_account`, and the `BreakGlassLogon` audit event and notification types. |
| 17 | `17_BlueTrack_ReportExport.sql` | D-220: `web.app_config.ExportMaxRows` (report export row limit, default 100000) and the `ReportExport` audit event type. |
| 18 | `18_BlueTrack_TrendsHistoryIndex.sql` | D-221: an index on `fact_account_progress_history (SnapshotDateKey)`, covering the Trends report's columns, so a date range reads only those days. |
| 19 | `19_BlueTrack_MoreNotifications.sql` | D-222: `dbo.etl_run_log` (one row per Import and Load run; `usp_Import_Configured` and `usp_RunFullLoad` redefined to write it -- later changes to them must keep it), `dim_notification_type.IsEnabled`, `notification_log.DedupKey`, the digest schedule columns on `notification_config`, and the `NightlyImportFailed`, `OverdueRiskExceptions` and `WeeklySummary` types. |
| 20 | `20_BlueTrack_SmtpOAuth2.sql` | D-223: OAuth2 (XOAUTH2) SMTP sign-in. `notification_config` gains `OAuthTenantId`, `OAuthClientId`, `OAuthClientCredentialType`, `OAuthTokenUrl`, `OAuthScope`, `OAuthAudience`, `OAuthClientAuthStyle` and `OAuthUsername` (none secret) and a check on `AuthMethod` (an unknown value becomes `None` first); `credential.ProtectedPassword` widens to `NVARCHAR(MAX)` for key files. |
| 21 | `21_BlueTrack_SnapshotAndSiteUrl.sql` | D-224: the daily snapshot leaves `usp_RunFullLoad`'s transaction. `usp_RunDailySnapshot` (logged in `etl_run_log` as `Snapshot`, which the step check now allows) and `usp_RunNightlyImportLoad` (Import, Load if the Import succeeded, then the snapshot whatever happened; the nightly job's one step) are new; `usp_RunFullLoad` gains `@TakeSnapshot` (default 1, so a run by hand or an old job still snapshots). `app_config.SiteUrl` (the address emails link to). |
| 22 | `22_BlueTrack_PcImportByHeader.sql` | D-228: the seven Privilege Cloud imports read columns by header name (`usp_Import_PC_ReadCsvByHeader`), so a changed export layout no longer fails with Msg 7301; a missing required column fails naming the file and column. `web.cyberark_import_column` lists each file's columns (read by the import and the Data Sources Test). New `Enabled`, `Suspended`, `Location` on `stg_pc_users`/`dim_user` and `Directory` on `stg_pc_groups`/`dim_group`; `usp_Load_DimUser`/`usp_Load_DimGroup` redefined. |
| 23 | `23_BlueTrack_TargetLinking.sql` | D-229: linked targets. `web.target_link` and `web.vw_linked_target`; `target_match_review` stores the imported row (`TargetName`, `TargetTypeKey`, `RiskScore`, `Description`, `DiscoverySource`, `ResolvedTargetKey`, the `NameMatchKey`/`SourceMatchKey` match keys) and gets the `Linked` resolution and a filtered unique index on pending rows (pending duplicates deleted, oldest kept); `web.target_match_review_identifier` holds the row's identifiers. `ufn_ReachableRiskValues` and `ufn_ReachableRiskValues_ForAccessGroupSet` redefined so a linked target counts as its primary -- later changes to them must keep that. |
| 24 | `24_BlueTrack_EntitlementMemberResolution.sql` | D-232: `fact_safe_entitlement.MemberName` and `ResolutionMethod` (checks replaced so a resolved row can keep `UnresolvedMemberId`), `web.entitlement_member_resolution` (manual resolutions), `usp_Resolve_EntitlementMembers` (manual, then ID, then unique exact name), `usp_Apply_EntitlementMemberResolution`, the `EntitlementMemberResolution` audit event type; `usp_Load_FactSafeEntitlement` and `vw_unresolved_entitlement_members` redefined -- later changes to the load must keep the resolution order. |
| 25 | `25_BlueTrack_AccountClassification.sql` | D-233: account classification on Discovered Accounts. `web.account_classification_config` (one row, off by default), `web.account_classification_rule` (Attribute / Name / OU rules; none seeded); `web.discovered_account` gains the attributes discovery reads (`UserPrincipalName`, `EmployeeId`, `EmployeeNumber`, `DirectoryAttributes` JSON), the result (`AccountClass`, `ClassSource`, `ClassRuleKey`, `OwnerSamAccountName`, `OwnerDisplayName`, `OwnerSource`) and the manual override (`ClassOverride`, `OwnerOverrideSamAccountName`, `OverrideBy`, `OverrideDate`); `web.ad_owner_lookup` (owners read from AD only as owners); the `AccountClassification` audit event type. |
| 26 | `26_BlueTrack_SiemForwarding.sql` | D-234: SIEM forwarding. `web.audit_event.WriteVersion` (ROWVERSION, unique index; the forwarder's watermark, read only below `MIN_ACTIVE_ROWVERSION()` so a late-committing row is never skipped); `web.siem_forwarding_config` (one row, off by default), `web.siem_event_type_setting` (forwarded and CEF severity per audit event type, seeded for every existing type), `web.siem_forwarding_state` (watermark, last send/error, the single-sender lease); `usp_PurgeAuditLog` redefined to keep rows not yet forwarded while forwarding is on -- later changes to it must keep that. |
| 27 | `27_BlueTrack_AccountIdentityLength.sql` | D-236: `fact_account.SourceAccountId` widened from NVARCHAR(100) to NVARCHAR(400) (the unique key `UQ_fact_account` is dropped and re-added around it), so a feed account's `username@address` can be up to 400 characters. |
| 28 | `28_BlueTrack_FeedSkipGroupRows.sql` | D-237: `web.data_feed.SkipGroupRows` (BIT, default 0): an account inventory feed with it on skips rows whose `UserName` is a group. |
| 29 | `29_BlueTrack_AccountApplication.sql` | D-238: `fact_account_progress.ApplicationKey` (an account's own Application; FK, index), the Application dropdown on the Account Progress edit form (`account_progress_field_metadata`), and `web.vw_account_application_exception` rebuilt to cover an account through its own application and its Safe's. |
| 30 | `30_BlueTrack_AccountAssignmentsFeed.sql` | D-241: the `AccountAssignments` value in `web.data_feed`'s FeedType CHECK constraint (a scheduled Account → application assignments import). |
| 31 | `31_BlueTrack_ApiAccess.sql` | D-243: `web.api_key` (hash only), `web.api_signing_key`, `app_config.ApiKeyDefaultLifetimeDays` (90), the hidden `ApiAccess` identity provider and its system user, the `ManageApiKeys` permission (Admin), and four audit event types. |
| 32 | `32_BlueTrack_ApiKeyExpiryAndRateLimit.sql` | D-243 (phase 3b): the `ApiKeyExpiring` notification type (off) and `app_config.ApiRateLimitPerMinute` (600). |
| 33 | `33_BlueTrack_ApiClientMapping.sql` | D-243 (phase 2): `web.api_client_mapping` (an identity provider token's client or group to a role) and the `ApiClientMappingChanged` audit event type. |
| 34 | `34_BlueTrack_ApiKeyOwnerAndEdit.sql` | D-243 (phase 4): `api_key.OwnerEmail` and `RateLimitPerMinute`, `app_config.ApiKeyReminderLeadDays` (7), the `ApiKeyExpiring` description (owner emails) and the `ApiKeyExpired` notification type (off). |
| 35 | `35_BlueTrack_ApiKeyExpiredRetention.sql` | D-243 (phase 5): `app_config.ApiKeyExpiredRetentionDays` (365; 0 keeps expired API keys for ever), used by the automatic deletion of expired keys. |
| 36 | `36_BlueTrack_SelfHostedPlatformsAndProperties.sql` | D-244: `usp_Load_DimPlatform` adds a Self-Hosted platform per distinct PolicyID; `usp_Load_FactAccount` fills the Self-Hosted `PlatformKey`, `PlatformLogonDomain` (LogonDomain) and `AutoManaged`/`ManualReason` (CPMDisabled); drops `dbo.stg_discovered_accounts`. |
| 37 | `37_BlueTrack_ManualTargetLinks.sql` | D-245: `target_link.LinkMethod` may also be `'Manual'` (two existing targets linked from Edit Target). |
| 38 | `38_BlueTrack_SelfHostedDirect.sql` | D-248: Self-Hosted Direct. `web.cyberark_source_config` gets `SelfHostedSource` (`Evd`/`Direct`), `PvwaBaseUrl`, `PvwaCredentialKey`, `PvwaLogonMethod`, `DirectPullTime` and `DirectMaxChangePercent`; new `dbo.cyberark_direct_pull` (pull log) and `dbo.stg_sh_platforms`; `usp_Clear_Staging_SelfHosted`, `usp_Load_DimPlatform`, `usp_Import_All` (`@SelfHostedStaged`) and `usp_Import_Configured` (checks the latest pull when the source is Direct) are replaced. |
| 39 | `39_BlueTrack_DirectPullNotification.sql` | D-250: notification type `SelfHostedPullFailed` (a Self-Hosted Direct pull that failed, was rejected, or has not finished after 2 hours), added disabled. |
| 40 | `40_BlueTrack_DecomSafeApplicationKey.sql` | D-267: `web.vw_decom_safe` also returns `ApplicationKey`, so the Safes Flagged for Deletion report can link the application name to its edit page. |
| 41 | `41_BlueTrack_SelfHostedDirectStaging.sql` | D-270: the `stg_shd_*` tables, which hold a Self-Hosted Direct pull in REST's own shape (CPM status, last reconcile, CPM activity, platform policy, every account property, predefined Safe members, user details). Written alongside `stg_sh_*`; nothing reads them yet. |
| 42 | `42_BlueTrack_SelfHostedShadowPull.sql` | D-271: the shadow pull and its comparison with the EVD. `web.cyberark_source_config` gets `ShadowPullEnabled` and `ShadowPullTime`; `dbo.cyberark_direct_pull` gets `IsShadow`; new `web.shd_comparison_mark`, `dbo.shd_comparison_run` and `dbo.shd_comparison_difference`, the view `dbo.vw_shd_comparison` and the procedures `usp_Compare_SelfHostedShadow` and `usp_Apply_ShadowComparisonMarks`; `usp_Import_Configured`'s Direct gate ignores shadow pulls. |
| 43 | `43_BlueTrack_ShadowComparisonRules.sql` | D-272: the shadow comparison's automatic marks (internal Safes, PVWA gateway members) and the rows it leaves out (directory mappings, dependent accounts). `dbo.shd_comparison_difference` gets `AutoMarkCategory` and `MarkAuto`; recreates `dbo.vw_shd_comparison`, `usp_Compare_SelfHostedShadow` and `usp_Apply_ShadowComparisonMarks`. |
| 44 | `44_BlueTrack_DirectPullTimeLimit.sql` | D-273: `web.cyberark_source_config.DirectPullTimeLimitMinutes` (default 45), the Self-Hosted Direct pull time limit. |
| 45 | `45_BlueTrack_SelfHostedDirectLoad.sql` | D-277: the Load reads `stg_shd_*` when the Self-Hosted staging came from a Direct pull (`dbo.fn_SelfHostedStagedByDirect`). New `fact_account` columns `CreatedTime`, `LastCPMAction`, `LastCPMActionResult`, `LastCPMActionTime`; `cyberark_direct_pull.BaselineSafeCount`/`BaselineAccountCount`; Self-Hosted `dim_location` keyed by path (existing rows moved over); `permission_alias` rows for the REST names; view `dbo.vw_selfhosted_internal_safe`; recreates `usp_Load_DimLocation`, `usp_Load_DimSafe`, `usp_Load_DimUser`, `usp_Load_DimGroup`, `usp_Load_FactAccount` (Privilege Cloud's `CPMStatus` lowercased) and `usp_Load_FactSafeEntitlement`. |
| 46 | `46_BlueTrack_PowerBiCpmActionColumns.sql` | D-277: `vw_powerbi_accounts` adds `CreatedTime`, `LastCPMAction`, `LastCPMActionResult` and `LastCPMActionTime` at the end. |
| 47 | `47_BlueTrack_RemoveEvdSource.sql` | D-278: the EVD source and the shadow pull are removed. Refuses, in its first batch and changing nothing, a site whose Self-Hosted source is still the EVD. Drops `usp_Import_SelfHosted_EVD`, `vw_shd_comparison`, `usp_Compare_SelfHostedShadow`, `usp_Apply_ShadowComparisonMarks`, `web.cyberark_source_config.EvdDatabaseName`/`ShadowPullEnabled`/`ShadowPullTime` and `dbo.cyberark_direct_pull.IsShadow` (shadow pulls deleted first); `SelfHostedSource` can only be `Direct`; recreates `usp_Import_All` (no `@EVDDatabaseName`/`@ImportSelfHosted`) and `usp_Import_Configured`. Keeps `shd_comparison_run`/`_difference` and `web.shd_comparison_mark`. |
| 48 | `48_BlueTrack_SelfHostedDirectExtras.sql` | D-280 to D-282, Self-Hosted Direct beyond REST. D-280: `dbo.cyberark_direct_account_detail` (the classic account details cache), `stg_shd_account_details`, `fact_account` `DeviceType`, `CreationMethod`, `LinkedLogonAccount(Key)`, `LinkedReconcileAccount(Key)`, `usp_Load_FactAccountClassicDetail`, `vw_powerbi_accounts` with the four text columns at the end. D-282: `stg_shd_applications`, `stg_shd_application_authentications`, `dim_cyberark_application(_authentication)`, `usp_Load_DimCyberArkApplication`, `vw_cyberark_application_account_access`. D-281: `usp_Load_GroupMembership` loads Self-Hosted Vault group members; `stg_shd_ad_group_reads`/`_members`, `ad_group_member`, `ad_group_read`, `usp_Apply_AdGroupMembers` (also run by the API's standalone AD read when Self-Hosted is off), `usp_Load_AdGroupMembers`, `vw_safe_access_people`. Recreates `usp_RunFullLoad` with the three new steps. |
| 49 | `49_BlueTrack_ProgressRulesAndStages.sql` | D-283 to D-287. D-284: `dim_blueprint_stage.IsStartStage` and `Milestone` (marked from the seeded names), `fn_StartStageKey`, `fn_MilestoneStageKey/Order`; recreates `usp_Load_FactAccountProgress` and `usp_Link_FeedAccounts` to use them. D-283: `web.progress_rule`, `web.progress_rule_condition`, `fact_account_progress.LastAdvancedByRuleKey/At`, `fn_ProgressAccountFields`, `fn_ProgressConditionMatches`, `usp_Preview_ProgressRule`, and `usp_Load_AccountProgressAutoAdvance` now applies the rules (the old fixed rule is seeded as the first). The `ManageProgressRules` permission (Admin), the ProgressRuleChanged and BlueprintStageChanged audit types, the 'BlueTrack sign-in (system)' user (D-285), and the SignInRejected and SamlCertificateExpiring notification types (off). |
| 50 | `50_BlueTrack_CpmHealth.sql` | D-288: `fact_account.CpmFailureSince`, `dim_platform.RequirePsm`, `usp_Load_CpmHealth`, `vw_cpm_health`; `fn_ProgressAccountFields` adds RequiresPsm; recreates `usp_RunFullLoad` with the CPM step; the CpmHealth notification type (off). |
| 51 | `51_BlueTrack_SeedFieldPermissions.sql` | D-291: default `RequiredPermission` on six Account Progress fields (Account Type, Source of Record, Application, Blueprint Stage, Actual Completion Date, Risk Level), only where none is set. |
| 52 | `52_BlueTrack_RememberLastSignIn.sql` | D-292: `web.app_config.RememberLastSignInMethod` (off). |
| 53 | `53_BlueTrack_FormatCulture.sql` | D-294: `web.app_config.FormatCulture` (`en-US`), the number and date format of emails and run summaries. |
| 54 | `54_BlueTrack_AuditChain.sql` | D-295: `web.audit_chain`, `web.audit_chain_key`, `web.audit_chain_state`, `web.audit_chain_purged`; the AuditChainVerified audit event type and the AuditChainBroken notification type (off); recreates `usp_PurgeAuditLog` (only sealed events, records what it deleted). |
| 55 | `55_BlueTrack_AnalystFieldAccess.sql` | D-296: Blueprint Stage, Account Type and Application need no permission beyond EditAccountProgress again (clears script 51's value only where it is unchanged). |
| 56 | `56_BlueTrack_ArchivedStatusAndFolder.sql` | D-298: the Archived status; `fact_account_progress.ArchivedByRuleKey/ArchivedAt/ArchiveRuleExempt`; `web.progress_rule.RuleAction` (MoveStage, Archive; stages nullable for Archive); `fn_ArchiveRuleMatch`; recreates `fn_ProgressAccountFields` (adds Folder, CpmDisabledReason), `usp_Load_AccountProgressAutoAdvance` and `usp_Preview_ProgressRule`. D-299: `Folder` on the classic-detail cache, `stg_shd_account_details` and `fact_account` (every cached detail read once more); `web.cyberark_source_config.DetailRefreshEnabled/Days/MaxAccounts`; recreates `usp_Load_FactAccountClassicDetail`. |
| 57 | `57_BlueTrack_SafeAccessPolicies.sql` | D-300: `web.safe_role(_permission)`, `web.safe_access_policy(_rule)`, `dbo.safe_access_result`, `dbo.safe_access_problem`, `fn_SafeAccessLike`, `usp_Check_SafeAccessPolicies`; recreates `usp_RunFullLoad` (Safe entitlements and the check before the Progress Rules) and `fn_ProgressAccountFields` (SafeAccessCompliant, ComplianceReviewed). D-301: `web.account_compliance_review`. ManageSafeAccessPolicies (Admin), ReviewAccountCompliance (Admin, Approver); audit types SafeAccessPolicyChanged, AccountComplianceReviewed; a disabled example policy and role. |
| 58 | `58_BlueTrack_PullNowLoad.sql` | D-302: `cyberark_direct_pull.LoadRequestedAt/LoadStartError`: a Pull now that succeeds starts the Import and Load SQL Agent job, and records it (the grant it needs is `Manual/08`). |
| 59 | `59_BlueTrack_AdDiscoveryRuns.sql` | D-317: `app_config.AdDiscoveryRunTime` and `web.ad_discovery_run`: AD Account Discovery runs at a set time and records each run (Admin > Data Sources). |
| 60 | `60_BlueTrack_BuiltInSafes.sql` | D-319: `vw_selfhosted_internal_safe` lists more of CyberArk's built-in Safes (AccountsFeedDiscoveryLogs and others its documentation names). |
| 61 | `61_BlueTrack_PvwaFailover.sql` | D-320: `cyberark_source_config.PvwaFallbackUrls`: other PVWA addresses for Self-Hosted Direct to fail over to. |
| 62 | `62_BlueTrack_LdapDataSource.sql` | D-324: `ldap_config.UseAsDataSource`: which LDAP domains AD Account Discovery reads (default 1). |
| 63 | `63_BlueTrack_DnaAccounts.sql` | D-325: `web.dna_import`, `web.dna_account`, audit event `DnaImported`: DNA account-list workbooks as a data source. |
| 64 | `64_BlueTrack_BuiltInSafesOption.sql` | D-327: `cyberark_source_config.IncludeBuiltInSafes`: also read CyberArk's internal Safes (off). |
| 65 | `65_BlueTrack_LdapIntegrationFlag.sql` | D-328: `ldap_config.UseForIntegration`: an LDAP domain can be a discovery place only (default 1). |
| 66 | `66_BlueTrack_AdNestedGroupPath.sql` | D-333: `ad_group_member.NestedPath` (and its staging column): the nested groups between a Safe's AD group and the user; `usp_Apply_AdGroupMembers` and `vw_safe_access_people` copied from 48 with it. |
| 67 | `67_BlueTrack_ApplicationOwnerReviewEmails.sql` | D-334: `notification_config.OwnerIncludeAccountExceptions` and `OwnerReminderDays` (0 to 90): the options of the application owners' review emails. |
| 68 | `68_BlueTrack_RunProgress.sql` | D-337: where a pull or load is while it runs: `cyberark_direct_pull_step` (a pull's steps, saved every few seconds), `etl_run_log.SessionId`, `etl_run_step` (each Load procedure; `usp_RunFullLoad` now logs them, and keeps them after a rollback), and `usp_Get_EtlSessionActivity` (a running step's session waits and blocker; signed by `Manual/10`). |
| 69 | `69_BlueTrack_ProgressRuleIgnoreCase.sql` | D-338: `fn_ProgressConditionMatches` compares a Progress Rule condition's text with `COLLATE Latin1_General_CI_AS`, so rules ignore case on a case-sensitive server or database. |
| 70 | `70_BlueTrack_DnaFeedTrackRetention.sql` | D-341 to D-344: the newer DNA format's columns on `web.dna_account`; the `DNA` source system; feed type `DnaReport`; `app_config.DnaRetentionDays`; `web.dna_column_setting`; `web.dna_track_rule` and its conditions; `dna_account.TrackedBy`; D-347 `dna_account.IsUnresolvedSid`; D-345 `web.dna_hard_coded_credential` and `dna_import.HardCodedCount`; permission ViewDnaSensitiveColumns (Admin); audit types DnaPurged, DnaAccountsTracked, DnaSettingsChanged, DnaTrackRuleChanged. |
| 71 | `71_BlueTrack_RunStallAlerts.sql` | D-348: `web.app_config.RunStallMinutes` (5-1440, default 30), `cyberark_direct_pull.LastProgressAt`, notification type RunStalled (off), audit types ImportLoadCancelled and ImportLoadSettingsChanged. |
| 72 | `72_BlueTrack_RiskDefaultsAndFindings.sql` | D-349: default scores in `web.app_config`; `web.risk_finding_type` and `web.risk_finding` with `web.usp_DeriveRiskFindings` (DNA hard-coded secrets, Pass-the-Hash, non-compliant); `ufn_ReachableRiskValues` and `_ForAccessGroupSet` return findings; `usp_RecalculateRiskScores` derives them first; `usp_DeriveTargetsFromAccountAddress` uses the default; audit type RiskDefaultsChanged. |
| 73 | `73_BlueTrack_SafeAccessMovePermissions.sql` | D-356: `fn_SafeAccessGranted` and `fn_SafeRolePermissions`; `usp_Check_SafeAccessPolicies` treats Self-Hosted's MoveAccountsFrom plus MoveAccountsInto as Privilege Cloud's MoveAccountsAndFolders. |
| 74 | `74_BlueTrack_ProgressRuleLog.sql` | D-359: `web.app_config.ProgressRuleLogDays` (1-3650, default 90); `web.progress_rule_run` and `web.progress_rule_application` (no foreign keys: written with OUTPUT INTO); `usp_Load_AccountProgressAutoAdvance` logs each run and change and purges past the retention. |
| 75 | `75_BlueTrack_ApiRunLog.sql` | D-361: `web.api_run`, one row per start of the API (machine, process ID, version, clean stop), for Admin > Deployment's **API starts**; the API deletes rows over 180 days old when it starts. |
| 76 | `76_BlueTrack_PullSchedulerCheck.sql` | D-362: `web.api_run.PullSchedulerCheckedAt`, when this run's pull scheduler last woke (every minute), for Admin > Data Sources. |
| 77 | `77_BlueTrack_PullMissedNotification.sql` | D-363: notification type `SelfHostedPullMissed` (off): the nightly pull time passed with no pull. |
| 78 | `78_BlueTrack_ImportPullAgeReason.sql` | D-364: `usp_Import_Configured`'s "pull more than 20 hours old" error says no pull has started since, whether the API's pull scheduler is checking now, and where to look. |
| 79 | `79_BlueTrack_StagingAccountIdIndex.sql` | D-368: index on `dbo.stg_shd_accounts (AccountId)`, for the account-detail cache prune after each pull and the Load's joins. |
| 80 | `80_BlueTrack_ObjectPropertiesIndex.sql` | D-369: index on `dbo.stg_sh_objectproperties (CAOPSafeId, CAOPFileId)` including name and value, for `usp_Load_FactAccount`'s Self-Hosted pivot. |
| 81 | `81_BlueTrack_RiskFindingsPrivilegedLookup.sql` | D-370: `web.usp_DeriveRiskFindings` as in 72, with the privileged-DNA lookup worked out once into an indexed temporary table. |
| 82 | `82_BlueTrack_DataProtectionKeys.sql` | D-381: `web.data_protection_key`, the API's Data Protection key ring (the keys behind the sign-in cookie), each key encrypted with DPAPI for the server, so a restart no longer signs users out. |
| 83 | `83_BlueTrack_AdDiscoveryScopes.sql` | D-385: `web.ad_discovery_scope` (OUs AD Account Discovery searches or leaves out, per domain, with a base risk score and a class); `FoundBy`, `ScopeKey` and `WhenCreated` on `web.discovered_account`; the Service class in both class check constraints; an optional `@ExtraRiskValue` on `usp_CalculateRiskScoreForAccessGroupSet` and its two algorithms; notification type `AdDiscoveryNewOuAccount` (off) and audit event type `AdDiscoveryScopeChanged`. |
| 84 | `84_BlueTrack_AdDiscoveryComputers.sql` | D-386: `FindUsers` and `FindComputers` on `web.ad_discovery_scope` (an Include scope finds at least one); `TargetsFound` and `TargetsCreated` on `web.ad_discovery_run`. |
| 85 | `85_BlueTrack_AdDiscoveryGroups.sql` | D-387: `FindGroups` on `web.ad_discovery_scope`; `AdScopeKey`, `AdLastFoundAt` and `AdMissingSince` on `web.dim_access_group`; `GroupsFound`, `GroupsCreated` and `GroupsMissing` on `web.ad_discovery_run`. |
| 86 | `86_BlueTrack_AccountUse.sql` | D-390: `dbo.vw_account_use` (each current account's logon and reconcile account) and indexes on `fact_account.LinkedLogonAccountKey` and `LinkedReconcileAccountKey`. |
| 87 | `87_BlueTrack_PendingAccounts.sql` | D-391: CyberArk's Pending Accounts list as a source: `web.cyberark_source_config.ReadPendingAccounts`, `web.pending_account` (the list as the Self-Hosted pull last read it), source system `PENDING`, audit event `PendingAccountsTracked`. |
| 88 | `88_BlueTrack_DataPurge.sql` | D-393: removing old data: `web.app_config.DeletedAccountRetentionDays`, `HistoryRetentionDays` and `RunLogRetentionDays` (0 = keep for ever, else 30-3650), `dbo.fact_account.DeletedInSourceAt` (stamped now for accounts already deleted), `web.data_purge_run`, audit event `DataPurged`. |
| 89 | `89_BlueTrack_TargetDomain.sql` | D-408: `web.dim_target.DomainName`, a Target's domain set by hand; without it the domain is read from the Target's FQDN identifier. |
| 90 | `90_BlueTrack_Tags.sql` | D-409: tags on Targets and Access Groups: `web.tag` (shared names) and `web.target_tag`, `web.access_group_tag` (cascade on delete). |
| 91 | `91_BlueTrack_VaultGroupNestedPath.sql` | D-411: `bridge_group_membership.NestedPath` (the directory groups between a Self-Hosted Vault group and its member), filled by `usp_Load_GroupMembership`, and shown by `vw_safe_access_people` and `vw_cyberark_application_account_access` ("Via Vault group: X > Y"). |
| 92 | `92_BlueTrack_ApplicationRiskScore.sql` | D-413: `web.app_auth_method_discount` (each kind of application authentication method and how much it lowers a CyberArk Application's risk score) and `web.app_config.ApplicationRiskFloorPercent`. |
| 93 | `93_BlueTrack_ExceptionApprovals.sql` | D-426: Risk Exception approvals. `web.app_config.ExceptionApprovalsRequired` (0 to 3, default 1) and `RejectedExceptionsCanResubmit`; statuses Pending and Rejected; `web.risk_exception` gains `RequestedBy`, `RequestedAt`, `ApprovalsRequired`, `ApplyToAccountOnApproval` and the rejection columns (`ApprovalDate` becomes NULL-able, `CK_risk_exception_Approver` accepts a requester); `web.risk_exception_approval` (one row per approval, cascade delete); permission `RequestExceptions` (Admin and every role with `EditAccountProgress`); audit events ExceptionRequested, ExceptionRejected, ExceptionEdited. |
| 94 | `94_BlueTrack_ExceptionExpiry.sql` | D-427: Risk Exception reminders and expiry. `web.app_config.ExceptionReminderDays` (default `30,7,1`), `ExceptionExpiryAction` (`NotifyOnly` or `Reject`), `ExceptionExpiryGraceDays` (7, 0 to 90) and `ExceptionExpiryAccountStatusKey` (In Progress); the 'BlueTrack Risk Exceptions (system)' user; notification type `RiskExceptionReminders` (off); the Expired status retired (its rows become Rejected, reason Expiration). |
| 95 | `95_BlueTrack_ApiKeyPermissions.sql` | D-428: per-key API permissions. `web.api_key.LimitPermissions` (0 = the role's permissions, every existing key) and `web.api_key_permission` (the permissions chosen for a key; cascade delete with the key or the permission). |
| 96 | `96_BlueTrack_SafeScoping.sql` | D-429: scoping by Safe membership. `web.app_role.SeesAllData` (upgrade: every role 1; new install: Admin, Auditor, Approver 1), the Auditor's data permissions, `web.user_scope_identity`, `web.user_safe_scope`, `web.usp_Refresh_UserSafeScope`, and the row-level security policy `web.SafeScopePolicy` with its predicate functions. Test seed `Test/08` turns every role's SeesAllData on. |
| 97 | `97_BlueTrack_MoreNotifications.sql` | D-430: eight notification types, all off (DataFeedFailed, BackupFailed, AdDiscoveryFailed, RiskExceptionRequested, RiskExceptionDecided, RiskExceptionEdited, RemediationOverdue, SafeAccessPolicyFailing; the two "to approvers" types get target role Approver) and `web.safe_access_failure_notified`. |
| 98 | `98_BlueTrack_RecipientApplications.sql` | D-431: `web.notification_recipient_application` (RecipientKey, ApplicationKey; both cascade on delete). A recipient with rows gets only its Applications' emails. |
| 99 | `99_BlueTrack_NotificationWebhooks.sql` | D-432: `web.notification_webhook` (name, format Json/Teams/Slack, the credential holding the URL, active, last post) and `web.notification_webhook_type`. |
| 100 | `100_BlueTrack_Monitoring.sql` | D-434: `web.app_config.HealthEndpointEnabled` (on), `VerifyScheduledBackups` (off) and `ScheduledBackupTimeSetAt`, and the `BackupMissing` notification type (off). The first three-digit script: the Migrator runs it after 99 (D-433). |
| 102 | `102_BlueTrack_DirectoryOwners.sql` | D-436: `web.directory_person` (AD people as owners: SID, names, email, Active/Disabled/NotFound), `fact_account_progress.OwnerPersonKey`, `web.dim_application.OwnerPersonKey` and `TechnicalPersonKey`, and the `DirectoryOwnersMatched` audit type. |
| 109 | `109_BlueTrack_ScheduledReportRetryBackoff.sql` | D-445: `web.report_subscription.RetryCount`, for the back-off between retries of a scheduled report the mail server refused (5 minutes, doubling, six retries). |
| 110 | `110_BlueTrack_DnaMerge.sql` | D-446: DNA imports merge by system: `web.dna_import` gets the scan date, mode, accounts left out and whether it had a hard-coded credentials sheet; `web.data_feed.DnaReplaceAll`; `web.data_feed_file`, the workbooks a DNA feed has imported. |
| 108 | `108_BlueTrack_ScheduledReports.sql` | D-444: scheduled report delivery: `web.report_subscription` (an export with its filters, a format, a daily, weekly or monthly schedule and recipients), `web.user_rights_snapshot` (each user's rights as of their latest use, which a run uses), app_config `ScheduledReportMaxAttachmentMb` and `ScheduledReportRecipientDomains`, and the permission ScheduleReports (Admin, Analyst). |
| 107 | `107_BlueTrack_ProgramGoals.sql` | D-443: `web.program_goal` (a target share of the accounts in scope by a date: % Compliant, at or past a stage, or a status; overall, one Application or one business unit) and the permission ManageGoals (Admin, Analyst). |
| 106 | `106_BlueTrack_RecordHistory.sql` | D-442: indexes for a record's History: `IX_audit_event_Entity` on `web.audit_event` (EntityName, EntityKey, OccurredAt) and `IX_fact_account_progress_history_Account` (AccountKey, SnapshotDateKey). |
| 105 | `105_BlueTrack_ListColumns.sql` | D-441: widens `web.user_preference.PreferenceValue` to 2,000 characters, for a list's chosen columns (`Columns.<list>`). |
| 104 | `104_BlueTrack_SavedViews.sql` | D-440: `web.saved_view` and `web.saved_view_default` (saved views of the main lists and each user's default); permission `ShareViews` (Admin, Analyst); audit event `SharedView`. |
| 103 | `103_BlueTrack_OwnerEmails.sql` | D-437: `web.dim_notification_type.EmailAccountOwners` (off) and `web.notification_config.ApplicationContactEmails` (`Owner`, `Technical` or `Both`; `Owner`). |
| 101 | `101_BlueTrack_FeedSchedules.sql` | D-435: `web.data_feed.ScheduleTimes` and `ScheduleDays`, a feed's own run times and days (NULL: `DataFeedRunTime`, every day). |

## The baseline (D-195)

Before the first release, the numbered scripts `01`–`51` were consolidated
into the six baseline scripts above. They build exactly what the old
scripts built, schema and seed data alike, but in final form: later
columns and constraints are part of each `CREATE TABLE`, each procedure,
view and function appears once (its last version), and data fixes that did
nothing on a new database are gone. Proof: a database built from each set
compared with `Deploy/Compare-BlueTrackSchema.ps1 -IncludeData` shows no
differences. The old scripts are in git history, at the tag
`pre-sql-baseline`.

The baseline scripts run only against an empty database. DbUp records
scripts by file name only, so on a database built from the old scripts it
would treat the baseline as new and run it, wiping the data. `App/Migrator`
prevents that: if the journal shows the old scripts up to
`51_BlueTrack_TargetsFromCyberArkAddress.sql`, it records the six baseline
scripts as applied without running them. A database built from the old
scripts but not up to `51` is refused; upgrade it first from the
`pre-sql-baseline` tag, then again from the current code.

## Adding a script

1. Name it `NN_BlueTrack_<Topic>.sql`, with `NN` the next number (`111` is next). The Migrator runs scripts by that number, so `100` runs after `99` (D-433); don't pad numbers with extra zeros, because the journal (`dbo.SchemaVersions`) knows each script by its exact file name.
2. Start with a header comment: the file name, `RUN THIS AFTER 01-NN.`, what
   it changes and why (with the `D-n` decision), and whether it's safe to
   re-run.
3. Make it safe to re-run, because it will run against databases holding
   real data: guard every schema change (`IF COL_LENGTH(...) IS NULL`,
   `IF OBJECT_ID(...) IS NULL`, `IF NOT EXISTS (SELECT 1 FROM sys...)`), use
   `CREATE OR ALTER` for procedures, views and functions, and guard seed
   rows with `NOT EXISTS`. Never drop and recreate a table that holds data.
4. Begin with `USE $DatabaseName$;` and `GO`.
5. Never edit a script that has already run anywhere, including the
   baseline: change things with a new script.
6. A new permission needs its own grant to the Admin role, since 05's
   "every permission" grant ran only once.
7. To apply it by hand instead of through the Migrator, use `sqlcmd -I`
   (QUOTED_IDENTIFIER on); see `Claude_Docs/Reference_Lessons-Learned.md`.
8. Row-level security (D-429): `web.SafeScopePolicy` is schema-bound to
   `dbo.dim_safe.SafeKey`, `dbo.fact_account.SafeKey`,
   `dbo.fact_safe_entitlement.SafeKey`, `dbo.fact_account_progress.AccountKey`
   and `web.risk_exception.AccountKey` / `ApplicationKey`. A script that alters
   or drops one of those columns, or a table holding one, must
   `DROP SECURITY POLICY web.SafeScopePolicy` first and create it again after,
   exactly as in script 96.

## Building a new environment

1. Optional: run `Manual/01_BlueTrack_CreateDatabase.sql` against `master`. The
   Migrator also creates the database if it's missing.
2. `dotnet run --project App/Migrator -- "<connection string>" "Database"`.
3. Test database only: `dotnet run --project App/Migrator -- "<connection string>" "Database/Test"`.
4. Load real data: `EXEC usp_Import_All ...;` (with `@SelfHostedStaged = 1` after a Self-Hosted Direct pull) then `EXEC usp_RunFullLoad;`.
5. Run the manual scripts that apply (below). `Deploy/Install-BlueTrack.ps1`
   runs step 2 and can also install the nightly job and the App Pool's grants.

## Manual scripts (`Manual/`)

Numbered in the order they're run; run only the ones that apply.

| File | When and how |
|---|---|
| `01_BlueTrack_CreateDatabase.sql` | Optional, before the first Migrator run. Connects to `master`, which DbUp can't. Replace `$DatabaseName$` by hand first. |
| `02_BlueTrack_GrantAppServiceAccountAccess.sql` | Gives the App Pool's Windows account its database permissions (D-30, D-171). The installer's `Db.AppPoolAccess` step runs a filled-in copy; by hand, replace `__TARGET_ACCOUNT__` first. |
| `03_BlueTrack_GrantBackupStatusReaderRole.sql` | When the Deployment page's backup-status check should work: lets the app's account read `msdb` backup history (D-107). Replace `__TARGET_ACCOUNT__`, or download a filled-in copy from the Group / Role Mapping page. |
| `04_BlueTrack_ScheduleImportLoadJob.sql` | Real environments, once Import and Load have each been run by hand and work: creates the nightly 2:00 AM Import + Load SQL Agent job in `msdb` (one step since D-224: `EXEC usp_RunNightlyImportLoad;`, which also takes the daily snapshot when the Import or Load fails; re-run it after script 21 to get that). `sqlcmd -S <server> -C -v DatabaseName="BlueTrack" -i Database/Manual/04_BlueTrack_ScheduleImportLoadJob.sql`, on a copy with its four `__TOKENS__` replaced. The job reads its source settings from `web.cyberark_source_config` (Admin > Data Sources); the script writes that row only when none exists (D-211). The installer's nightly-job option runs a filled-in copy. Re-running it updates an existing job in place, keeping its history, schedule and enabled state (D-375). |
| `05_BlueTrack_ScheduleAuditLogPurgeJob.sql` | Real environments, once `RetentionDays` is set on Global Application Configuration: the 3:00 AM job calling `usp_PurgeAuditLog`. Same `sqlcmd` form. Re-running it updates an existing job in place (D-375). |
| `06_BlueTrack_DevFakeAuthUserMapping.sql` | Development only: maps your Windows username to Admin through DevFakeAuth. Replace `@DevFakeAuthUsername` first. |
| `07_BlueTrack_SqlServerAudit.sql` | Real environments (D-295): SQL Server Audit of UPDATE/DELETE on the audit log's tables, to the Windows Security log. `sqlcmd -S <server> -C -v DatabaseName="BlueTrack" -i Database/Manual/07_BlueTrack_SqlServerAudit.sql`, after Windows allows it (see its header); the installer's `Db.SqlServerAudit` step does both. Safe to re-run. |
| `08_BlueTrack_GrantAppAgentJobStart.sql` | D-302: adds the App Pool's account to msdb's `SQLAgentOperatorRole`, so Pull now can start the Import and Load job. Run by the installer's `Db.AppPoolAccess` step after `02`; by hand, replace `__TARGET_ACCOUNT__` first. `sqlcmd -S <server> -C -i 08_BlueTrack_GrantAppAgentJobStart.sql` |
| `09_BlueTrack_PowerBiReaderRole.sql` | D-321: the `BlueTrack_PowerBI_Reader` role, which may read only the Power BI views and tables, and a Windows account or group in it. Run by the installer's `Db.PowerBiAccess` step (`-PowerBiReaderAccount`). |
| `10_BlueTrack_SignSessionActivity.sql` | D-337: signs `dbo.usp_Get_EtlSessionActivity` (script 68) with a certificate whose login in `master` holds VIEW SERVER STATE, so the app sees what a running load waits on without that permission itself. Needs a sysadmin. The installer's `Db.SessionActivity` step runs it on every install (a later ALTER drops the signature); by hand: `sqlcmd -S <server> -C -I -v DatabaseName="BlueTrack" -i Database/Manual/10_BlueTrack_SignSessionActivity.sql`. |

The SQL Agent and backup-status scripts can't run through DbUp: they
`USE msdb;` and never switch back, so DbUp's journal write after them
would fail against `msdb`.

## Drift check

To find what a live database has that the scripts don't (or the reverse),
build a reference database from this folder on the same SQL Server and
compare:

```powershell
dotnet run --project App/Migrator -- "Server=<server>;Database=BlueTrackReference;Integrated Security=true;TrustServerCertificate=true" "Database"
.\Deploy\Compare-BlueTrackSchema.ps1 -SqlServerInstance <server> -ReferenceDatabase BlueTrackReference -DifferenceDatabase BlueTrack -IgnoreComments
```

Drop `BlueTrackReference` afterwards. `-IgnoreComments` hides comment-only
differences in procedures and views (a script's comment edited after the
database was built). Without `-IncludeData`, data is not compared.

## See also

- `User_Docs/Admin_DeploymentRunbook.md`: standing up or rebuilding an environment.
- `Import_Load_Process_Guide.docx`: the Import/Load cadence and the nightly job.
- `Claude_Docs/Design_Decision-Register.md`: every `D-n` referenced in the scripts.
- `Claude_Docs/Reference_Lessons-Learned.md`: incidents encoded in these
  scripts (the BULK INSERT `ROWTERMINATOR` fix, the `$DatabaseName$` rule,
  `sqlcmd -I`).
