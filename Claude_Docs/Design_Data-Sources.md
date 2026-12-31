# BlueTrack: Data Sources

> **Stage: Design.** How Admin > Data Sources works: scheduled CSV data feeds over the existing imports, the CyberArk sources' settings, and accounts from other systems. Requested 2026-10-08, designed 2026-10-09 (the scheduled-feeds approach, which the user preferred over per-system SQL staging and import code), built in four phases 2026-10-09 to 2026-10-13 (D-181, D-211, D-212; see "Phasing" for what was built and where it differs from the design text). Formerly `Planning_Data-Sources.md`.

## Why

- The two CyberArk sources' settings (Privilege Cloud export folder, Self-Hosted EVD database, which sources exist) are baked into the SQL Agent job when the installer creates it (D-146, D-176). Changing them means re-running the installer or editing the job in SSMS.
- Other systems (CSV exports of groups, accounts, servers and applications) can only be loaded by hand, one upload at a time, on the Bulk Actions pages.
- Nobody can see from the app whether last night's import worked, or start one.

## Decided so far

| Question | Answer | When |
|---|---|---|
| Approach | **Scheduled feeds over the existing imports** (this document), not new SQL staging and import code per system. | 2026-10-09 |
| Other systems' format and content | **CSV files** of **groups, accounts, servers and applications.** | 2026-10-08 |
| Accounts from other systems | **Added to Account Progress as Discovered**, with the **source they came from tracked**. | 2026-10-09 |
| Sources per type | At most one per type. | 2026-10-08 |
| Run now | Yes, with a **warning and confirmation during business hours** (default 07:00 to 18:00, Monday to Friday, server local time; configurable). | 2026-10-08 |
| History retention | **15 days, configurable.** | 2026-10-08 |
| Permission | A new **`ManageDataSources`** permission, granted to the bootstrap Admin role. | 2026-10-08 |
| Account identity in another system | **Username + address**, within that system. | 2026-10-09 |
| A feed account later onboarded into CyberArk | **Linked** to the CyberArk account, and its progress **moves from Discovered to Onboarded** (to Vault). | 2026-10-09 |
| A linked pair in lists and reports | **Only the CyberArk account is shown**; the linked feed account is hidden, with a **filter** to show linked feed accounts when wanted. | 2026-10-09 |
| How strictly to match | **Exact match** (username + address) to link. Possible matches found by a looser comparison, including **DNS forward and reverse lookups** of the addresses, go to a **remediation report** for a person to act on; they are never linked automatically. | 2026-10-09 |
| Run now for the CyberArk sources | **No.** They keep running on the nightly SQL Agent job only. | 2026-10-09 |
| When feeds run | **After** the CyberArk Import+Load job. | 2026-10-09 |
| Start building? | Phases 1-2 built 2026-10-09; phases 3-4 started 2026-10-13. | 2026-10-13 |
| CyberArk file names (phase 3) | **All seven editable** on the page, with `{date}` tokens (D-211). | 2026-10-13 |
| Installer vs. page (phase 3) | The installer writes the settings **only when none exist**; afterwards the page owns them and the installer warns if they differ (D-211). | 2026-10-13 |
| CyberArk Test (phase 3) | EVD database exists; folder and today's files as the App Pool sees them, noting SQL Server reads them as its own account (D-211). | 2026-10-13 |
| Skip group rows (D-237) | Per-feed, off by default: an account inventory feed skips rows whose `UserName` starts and ends with `*` and contains `group` (any case); an earlier import of such a row is marked deleted. | 2026-10-15 |
| Feed account identity (phase 4) | `SourceAccountId` = lowercase trimmed `username@address` (D-212), at most 400 characters (D-236). | 2026-10-13 |
| Auto-advance (phase 4) | Only `PRIVCLOUD`/`SELFHOSTED` accounts auto-advance (D-212). Since D-283 this is the seeded Progress Rule's Source condition, which an admin can change. | 2026-10-13 |
| Recording a link (phase 4) | `FieldEdit` audit event with a field change, by the Data Feeds system user (D-212). | 2026-10-13 |
| Remediation report permission (phase 4) | `ConfirmReconciliation` (D-212). | 2026-10-13 |
| Account CSV columns (phase 4) | Required `UserName`, `Address`; optional `AccountName` (default `username@address`), `PlatformName`, `OwnerName`, `Notes` (D-212). | 2026-10-13 |

Superseded by the approach change: per-system staging tables and import procedures, `usp_Import_Configured` as the runner for other systems, and **Run now** through `SQLAgentOperatorRole`. With no Run now for the CyberArk sources (2026-10-09), no `msdb` grant is needed at all.

## What already exists to build on

- **Account → Application assignments** (D-239) is a CSV import on Application ↔ Safe Mapping > Bulk Actions only; there is no scheduled feed type for it yet (backlog).
- **CSV import pipelines** (Bulk Actions pages), each validating row by row and returning counts plus per-row errors: target inventory (servers), access group inventory (groups), access group → target, account → access group membership, account → target links (D-119; each can use a **D-105 mapping profile** to map a system's own column names), applications and safe → application assignments (D-180).
- **In-app scheduling:** `NotificationCheckBackgroundService` and `AdAccountDiscoveryBackgroundService` already run inside the API on a timer, each with its own DI scope per run.
- **Source tracking for accounts:** `fact_account.SourceSystemKey` → `dim_source_system` (`PRIVCLOUD`, `SELFHOSTED`, `DISCOVERY`), and Account Progress has a **Discovered** stage. The nightly CyberArk load only soft-deletes missing accounts **within its own source** (`02_BlueTrack_Baseline_EtlLoads.sql`), so accounts under another source are left alone.

## Proposed design

### 1. Feeds

A new table, `web.data_feed`, one row per scheduled CSV feed:

| Column | Purpose |
|---|---|
| `DataFeedKey` | Identity. |
| `DisplayName` | Admin-chosen, e.g. "Linux server inventory". |
| `FeedType` | Which existing import it runs: `TargetInventory`, `AccessGroupInventory`, `AccessGroupTargetMap`, `AccountAccessGroupMembership`, `AccountTargetMap`, `Applications`, `SafeAssignments`, plus the new `AccountInventory` (5) and `AccountAssignments` (D-241: the Account assignments CSV import, D-239, on a schedule; columns `UserName`, `Address`, `Application`, optional `Source`). |
| `SourceSystemKey` | The system the data comes from (`dim_source_system`). Required for `AccountInventory`, so each account records where it came from. |
| `FolderPath`, `FileNamePattern` | Where the file is; the name may contain `{yyyy-MM-dd}` for today's date. Read by the **app pool's account** (see 7). |
| `MappingProfileKey` | Optional D-105 mapping profile, for feed types that support one. |
| `IsEnabled`, `DisplayOrder`, created/modified by and date | As on other admin tables; every change audit-logged. |

Adding a new CSV system becomes configuration: a `dim_source_system` row (added on the page), a mapping profile if its columns differ from the template, and a feed. No new SQL, staging tables or load code.

### 2. One import service per pipeline, shared by upload and feed

The import logic moves out of `RiskScoringImportController` and `ApplicationMappingImportController` into services that take a stream of CSV rows and return the existing result shape. The Bulk Actions uploads and the scheduled feeds then run **the same code** and behave identically. This refactor comes first and changes no behavior; the existing contract tests prove it.

### 3. Running feeds: nightly and Run now

- A `DataFeedBackgroundService`, following the AD Discovery pattern, runs every enabled feed once a night **after the CyberArk Import+Load job** (decided 2026-10-09), in `DisplayOrder`, each one isolated so one failure doesn't stop the rest. Its start time is a Global Application Configuration setting, defaulting to 04:00: after the 02:00 Import+Load job and the 03:00 audit-log purge. (A load that overruns past 04:00 would overlap; reading the job's state from `msdb` would avoid that, but needs a grant this design otherwise avoids, so a configurable time is the starting point.)
- **A schedule per feed (D-435, script 101).** A feed may have its own run times (`web.data_feed.ScheduleTimes`, `HH:mm` server local time, comma-separated, at most 24) and days (`ScheduleDays`, `Mon,Wed`; NULL = every day; all seven are stored as NULL). A feed without times runs at `DataFeedRunTime`, on its days. The service wakes each minute and runs the enabled feeds whose time passed since its last wake (`FeedSchedule.FeedFellDue`, `DataFeedBackgroundService.DueFeedKeys`) together, in `DisplayOrder`, as one scheduled run. It waits for that run (and for a Run now holding the gate), so a time that passes meanwhile falls in the next window: the feed is queued, never skipped (the user, 2026-12-21). Times inside business hours are allowed; the edit page only warns. The run-history and DNA purges stay at `DataFeedRunTime`, once a day. The list shows each feed's schedule and next run, and the page header the soonest next run of any enabled feed. A feed disabled after it fell due is not run.
- **Run now** (one feed, or all) calls the same service from the page. It applies to feeds only; the CyberArk sources run only on their nightly job (decided 2026-10-09). During business hours it warns and asks for confirmation. Only one run at a time; a second request is refused while one is running.
- A missing file is that feed's error for the run, reported in its status; it doesn't touch existing data.

### 4. Status and history

`web.data_feed_run`: one row per feed per run (start, end, triggered by "schedule" or a user, outcome, the import's counts and row errors as JSON). The page shows each feed's last run and a short history. `DataFeedRunRetentionDays` (Global Application Configuration, default 15) is applied at the start of each run.

### 5. Accounts from other systems (new `AccountInventory` feed type)

- Each row becomes a `fact_account` row under the feed's `SourceSystemKey`, with a `fact_account_progress` row at the **Discovered** stage, so it appears in Account Progress with its source visible.
- **Identity: username + address** within the feed's source (decided 2026-10-09). A row matching an existing account of the same source updates it; no match creates one. Accounts of that source missing from the file are marked deleted, like the CyberArk load does within its own source. The CSV needs at least `UserName` and `Address`; a row missing either is a row error.
- **When the same account appears in CyberArk** (decided 2026-10-09): the feed account is **linked** to the CyberArk account and its progress **moves from Discovered to Onboarded to Vault**. Proposed mechanics:
  - Matching is by username + address against CyberArk accounts (Privilege Cloud and Self-Hosted), run after each feed import and after each nightly CyberArk load, so an account onboarded later is caught.
  - The link is recorded in the existing `account_reconciliation` table (`LegacyAccountKey` = the feed account, `CurrentAccountKey` = the CyberArk account, a new `MatchMethod` such as `FeedUserNameAddress`), the same table `usp_Load_AccountReconciliation` uses for Self-Hosted ↔ Privilege Cloud.
  - The feed account's `fact_account_progress` stage moves to **Onboarded to Vault**, recorded in progress history like any stage change.
  - Only an **exact** match links (username and address equal, ignoring case and surrounding spaces).
  - **Display** (decided 2026-10-09): once linked, the feed account is hidden from Account Progress and the reports, so only the CyberArk account shows and the account is counted once. A filter ("Show linked feed accounts") brings the hidden rows back into view.
- **Possible-match remediation report** (decided 2026-10-09): a new report lists feed accounts that may be the same as a CyberArk account but weren't linked, because the match wasn't exact. Candidates come from a looser comparison: the same username with addresses that agree once normalized (short name versus FQDN, case), or that resolve to the same host by **DNS forward lookup** (name to IP) or **reverse lookup** (IP to name). Each row shows both accounts and why they were paired. Acting on a row, to link the pair or dismiss it, is recorded through `account_reconciliation`'s `IsConfirmed`/`RejectedFlag`. DNS lookups run on the app server as the app pool's account, during each feed run, with results cached for the run so one address isn't resolved repeatedly.
- Must stay excluded from the CyberArk auto-advance rules, as `DISCOVERY` accounts are (`02_BlueTrack_Baseline_EtlLoads.sql`); the link above is the only thing that advances them.

### 6. The CyberArk sources

Stay on the existing SQL import and nightly Agent job (D-176), which already works. The change: their settings (enabled, Privilege Cloud folder and file names, EVD database) move into a table edited on the same page, and the job's Import step becomes `EXEC usp_Import_Configured;`, which reads it, so no setting is baked into the job. The installer writes these rows from its answers and recreates the job. Since D-222 (script 19), `usp_Import_Configured` and `usp_RunFullLoad` each record their run in `dbo.etl_run_log` (Started, then Succeeded or Failed with the error), which the `NightlyImportFailed` notification reads (`Design_Notifications.md`).

**Daily snapshot even on a failed night (D-224, script 21).** The snapshot behind Reports > Trends (`usp_Load_FactAccountProgressHistory`, D-221) no longer runs inside `usp_RunFullLoad`'s transaction, so a failed Import or Load no longer leaves a gap. The job now has one step, `EXEC usp_RunNightlyImportLoad;`: the Import, then the Load only if the Import succeeded (as before), then `usp_RunDailySnapshot` whatever happened, then the Import or Load error is re-raised so the job still reports the failure. On a failed night the snapshot records the current, unchanged state. `usp_RunDailySnapshot` keeps the same-day DELETE-then-INSERT (a second run replaces the first), does it in its own transaction, and records the run in `dbo.etl_run_log` as `Snapshot`, so `NightlyImportFailed` mails a failed snapshot too. `usp_RunFullLoad` gains `@TakeSnapshot` (default 1): run by hand, or by a job created before D-224 (two steps, Import then Load), it still snapshots after the load, succeeded or failed; the wrapper passes 0. **Upgrade:** after the Migrator applies script 21, re-run the installer's `-Step Db.NightlyJob` (a full redeploy, e.g. through `Update-BlueTrack.ps1`, already includes it); until then the old job keeps working but takes no snapshot on a night the Import fails.

**Columns read by header name (D-228, script 22).** The seven Privilege Cloud imports (`usp_Import_PC_*`) no longer expect a fixed column layout. Each creates its `#landing` table and calls `usp_Import_PC_ReadCsvByHeader`, which:

1. reads only the header line (`BULK INSERT` into one `NVARCHAR(MAX)` column with `LASTROW = 1`; a UTF-8 byte order mark and the line end are dropped) and splits it (quoted names allowed, `""` is a quote);
2. fails if a **required** column is missing: `<Kind> file '<name>' is missing the required column(s): A, B. Its header has: ...`. The calling procedure logs this in `import_log`, and `usp_Import_Configured` logs it in `etl_run_log`, so `NightlyImportFailed` mails it;
3. BULK INSERTs the data rows (`FORMAT = 'CSV'`, `FIRSTROW = 2`, CRLF, UTF-8, as before) into a temp table with as many columns as the header, then copies the columns it knows into `#landing` by name (case-insensitive). It ignores unknown columns and leaves known columns the file lacks as NULL.

BULK INSERT's own errors are re-raised with a plain message naming the file: 7301 (a header row SQL Server splits differently, such as a space before a quote) and 7330 (a data row with more or fewer fields than the header). The import needs no new SQL Server feature or permission.

**The column list** is `web.cyberark_import_column` (`FileKind`: Platforms, Users, Groups, GroupMembers, Safes, Accounts, Entitlements; `ColumnName`; `IsRequired`; `ColumnOrder`), seeded by script 22. The import and the page's **Test** both read it, so they always agree. A column is required if staging needs it (its NOT NULL keys) or the Load joins or filters on it: Accounts `PlatformID`, `Address`, `UserName`, `Deleted`; GroupMembers `MemberType`. Everything else is optional. An integration test checks that the list and the `stg_pc_*` columns match. To accept a new column, add it to the list, the staging table and the procedure's `#landing` in a new script.

**New columns (D-228):** Users' `Enabled` and `Suspended` (BIT: `true`/`yes`/`y`/`1` is 1, `false`/`no`/`n`/`0` is 0, anything else NULL) and `Location`, and Groups' `Directory`. They go into `stg_pc_users`/`dim_user` and `stg_pc_groups`/`dim_group` (`usp_Load_DimUser`, `usp_Load_DimGroup`). The app doesn't show them yet. Users' `Email` is optional, because the current export no longer has it.

**Where a pull or load is (D-337, script 68).** A Self-Hosted Direct pull records its steps (`PullProgress`: credential, logon, platforms, Safes, accounts, CPM activity, account details, Safe members, users, groups, applications, logoff, change check, AD groups, staging), each with its start, end and items read of how many, in `cyberark_direct_pull_step`, saved every 5 seconds and at the end. `GET direct/pulls` adds the newest pull's steps while it's Started and the server's time; `GET direct/pulls/{key}/steps` serves Pull details. A pull that stops (time limit, Cancel, app stop) leaves its last step open and names it in its message. The Load (`usp_RunFullLoad`) runs its 20 procedures from a list and logs each in `etl_run_step` inside its transaction (read `WITH (NOLOCK)`); after a failure it writes them again from a table variable (`RolledBack`, `Failed`). `etl_run_log.SessionId` keeps each step's session, and `usp_Get_EtlSessionActivity` (signed by `Manual/10`, installer step `Db.SessionActivity`) returns what a Started run's session is doing and who blocks it. The page's **Import and Load** section (`ImportLoadSection.vue`, `GET api/admin/etl-runs`, `ManageDataSources`) lists the last 12 runs, a Load's procedures on request, and each running run's procedure, wait and blocker, checking back every 5 seconds while one runs.

### 7. The page, permissions and file access

- **Admin > Data Sources**: CyberArk sources (settings, enabled; no Run now) and feeds (list, add, edit, enable/disable, **Test**, **Run now**, history), following the list/grid, breadcrumb and delete-confirm conventions.
- **Test** checks, as the app pool's account, that the folder and today's file exist and that the header row has the expected (or mapped) columns. For CyberArk, it checks the EVD database exists (`DB_ID`). It also reads the first line of each Privilege Cloud file and reports the required columns missing from `web.cyberark_import_column` ("The import would fail"). Otherwise it reports OK, and lists any optional columns that will import as empty (D-228). A file that is found but can't be opened is reported, not passed.
- `ManageDataSources` guards the page and its API.
- **File access:** feeds are read by the **app pool's account**: `IIS APPPOOL\<pool>` for a local folder, the computer account `DOMAIN\HOSTNAME$` for a network share, or the gMSA if the pool uses one. That account needs read access to each feed folder. (The CyberArk Privilege Cloud folder is still read by SQL Server's service account.)

## Phasing

1. **Shared import services** (2), no behavior change. **Built 2026-10-09:** `App/Api/Imports/RiskScoringImportService.cs` and `ApplicationMappingImportService.cs`; every existing test passed unchanged (xUnit 456, Vitest 137, Playwright 58). For phase 2: `ImportTargetInventoryAsync` records the user who ran it (`TargetMatchingService.MatchOrCreateAsync`), so a scheduled feed needs a user to attribute its changes to, for example a dedicated system account.
2. **Feeds** (1, 3, 4, 7) for the existing pipelines: registry, background runner, Run now, status and history, page. **Built 2026-10-09 (D-181):** script 43, `App/Api/DataFeeds/`, `DataFeedsController`, Admin > Data Sources (`DataSources.vue`, `DataFeedEdit.vue`), five settings on Global Application Configuration. Differences from the design above: `SourceSystemKey` waits for phase 4 (only `AccountInventory` needs it); retention is applied after the nightly run, not before; **Test** checks the import's *required* columns (`FeedColumns.cs`, under the mapping profile's names), not every template column.
3. **CyberArk settings on the page** (6): settings table, `usp_Import_Configured`, job and installer changes. **Built 2026-10-13 (D-211):** script 12, `CyberArkSourcesController`, `CyberArkSourceValidation`, the "CyberArk sources" section of Data Sources and `CyberArkSourcesEdit.vue`; `Database/Manual/04_*` and `Install-BlueTrackNightlyJob` seed the row from four tokens. Difference from the design above: the job is still recreated only by `Db.NightlyJob`, so an existing install must re-run that step before page edits take effect.
4. **Account inventory feed** (5): accounts as Discovered with their source, exact-match linking to CyberArk accounts, hiding linked feed accounts (with the filter), and the possible-match remediation report. Built in three parts:
   - **4a, built 2026-10-13 (D-212):** script 13 (`data_feed.SourceSystemKey`, the `AccountInventory` type, auto-advance for CyberArk accounts only), `AccountInventoryImportService` / `AccountInventoryRepository`, source systems added from the feed's page (`POST /api/admin/data-feeds/source-systems`; `PRIVCLOUD`, `SELFHOSTED` and `DISCOVERY` are reserved), one account inventory feed per source system. Differences from the design above: a file with no valid rows fails the run and changes nothing (so a broken file can't mark every account deleted); OwnerName and Notes are set only when an account is created; a PlatformName that matches no CyberArk platform imports the account without one and reports it.
   - **4b, built 2026-10-13 (D-212):** script 14 (`vw_linked_feed_account`, `usp_Link_FeedAccounts`; the migration status and review queue views ignore `Feed%` matches), called at the end of each AccountInventory import (decided 2026-10-13: not inside `usp_RunFullLoad`; feeds run after the nightly load, so newly onboarded accounts are caught the same night). A rejected pair is never re-linked; Privilege Cloud wins when both CyberArk sources match. Account Progress hides linked feed accounts (`linked=Show` brings them back, with a **Linked** mark to the CyberArk account) and marks feed accounts with their source; the overdue, funnel, KPI and Risk Score reports hide them too. The CSV export view, `vw_powerbi_accounts` and the daily progress snapshot skip them too since D-214 (script 15).
   - **4c, built 2026-10-13 (D-212):** `PossibleMatchFinder` (with `IHostResolver` / `DnsHostResolver`, 3-second lookups cached per run) runs after linking, on the source's still-unlinked accounts against CyberArk accounts with the same user name. Methods, tried in order: `FeedShortName` (same host name without the domain), `FeedDnsForward` (a shared IP address), `FeedDnsReverse` (an IP's reverse name matches). New pairs become unconfirmed `account_reconciliation` rows (`Needs Review`, the reason in `Notes`); no SQL script was needed. **Reports > Possible Account Matches** (`PossibleMatchesController`, `PossibleAccountMatches.vue`, `ConfirmReconciliation` for viewing and acting): **Link** confirms the pair, moves a Discovered feed account to Onboarded to Vault and audit-logs it like an exact match; **Dismiss** sets `RejectedFlag`, so the pair is never proposed or linked again. A pair stops being open when either account is deleted or the feed account is linked another way.
5. **Self-Hosted Direct** (D-248, script 38, built 2026-10-19): the Self-Hosted source is read straight from PVWA's REST API, with a pull log, Test, Run now and Cancel; see `Design_CyberArk-Direct-Integration.md`. The EVD was an option on the same page until D-278 (script 47) removed it; Direct is now the only Self-Hosted source.

## Open questions

None outstanding as of 2026-10-13 (phase 4's details settled in D-212).

**Updated 2026-11-04:** AD Account Discovery is a data source on Admin > Data Sources: a run time (default 04:30), Run now and a run log (`web.ad_discovery_run`, D-317). It reads only enabled LDAP domains with **Use as a data source** (D-324); a domain can be a discovery place only, unused by BlueTrack's own lookups (`UseForIntegration` off, D-328). D-385: each domain can also have **discovery scopes** (`web.ad_discovery_scope`): OUs whose users are read besides the group members (Include, with a base risk score and an optional class) or left out of those searches (Exclude); `web.discovered_account.FoundBy` says Group, OU or Both. D-386: a scope can find computers too (`FindComputers`); each enabled computer becomes or updates a Target (discovery source `AD discovery`), and the run log counts them (`TargetsFound`, `TargetsCreated`). D-387: and groups (`FindGroups`); each security group becomes or updates an Access Group before the members are read, and one a scope no longer finds is flagged (`dim_access_group.AdMissingSince`), never deleted. **DNA** account-list workbooks are uploaded there too: the finding sheets' accounts go to `web.dna_account` (merged by system since D-446, below; credential columns are never read), matched to tracked accounts, and listed on Reports > DNA Accounts (D-325).

**Updated 2026-11-05 (D-341 to D-344): DNA.** The reader takes both DNA formats (the account-list report's finding sheets, and the newer report's Windows, Unix, Domain and Database scans with their header under a summary block), never a hard-coded credentials sheet or a credential column. It reads the workbook forward, a row at a time, with the OpenXML SDK's reader, never the whole workbook in memory (D-353); the rows go to `SqlBulkCopy` through `ListDataReader` (no `DataTable` copy, D-355). Reports > DNA Accounts and DNA Hard-Coded Credentials sort and page the keys only, then read the page's columns, so SQL Server's memory grant fits the sort columns rather than every column's declared width (D-355). `DnaImportService` does an import for the upload and for a `DnaReport` data feed alike, then runs the DNA tracking rules. Reports > DNA Accounts sorts by column and, with ManageDiscoveredAccounts, tracks chosen accounts in BlueTrack (source DNA, first stage). Admin > Data Sources has Purge, Keep DNA data (days), the tracking rules, and the columns needing ViewDnaSensitiveColumns, which the API blanks for anyone else.

**Updated 2026-11-05 (D-345): hard-coded credentials.** The workbook's hard-coded credentials sheet goes into `web.dna_hard_coded_credential` with DNA's masked line from the file (masked again for any readable password-style value), for Reports > DNA Hard-Coded Credentials, which only ViewDnaSensitiveColumns opens (page and export).

**Updated 2026-11-05 (D-346): how a DNA row links to a BlueTrack account.** By Account Type: a local account on its user name and machine (full or short name); a domain account whose domain is given (not a SID) on its user name and that domain or its first part; groups and accounts without a domain don't link. Tracking makes one account per machine (D-342).

**Updated 2026-11-05 (D-347): unresolved SIDs.** A DNA account given only as a SID (its own: a trusted domain's account or a deleted one) is flagged (`IsUnresolvedSid`), filterable and testable by the tracking rules, and links only to a BlueTrack account kept under that SID.

**Updated 2026-12-31 (D-446, script 110): DNA imports merge by system.** Scans have different, overlapping scopes, so an import no longer replaces everything. `DnaRepository.StoreAsync` adds the workbook's rows and keeps, for each scan type and machine, the rows of the newest scan (`web.dna_import.ScannedAt`), whichever order the workbooks come in. **Replace** (an upload's choice, or `web.data_feed.DnaReplaceAll`) drops everything first. The scan date comes from the scan sheets' "Date:" line, never the Executive Summary (a template date is left there), else from the upload form or the feed file's modified time. A merging feed imports every matching file not in `web.data_feed_file` as it is now (path, modified time, size), oldest file first; the risk findings and tracking rules run once after the last. A purge doesn't clear `data_feed_file`, so purged data isn't loaded again by the next run. A machine with no accounts in a newer workbook looks unscanned: its rows stay until the retention period or a purge.

**Updated 2026-11-05 (D-348): stalls and Cancel load.** Import and Load has **Alert after (minutes)** (`RunStallMinutes`, 5-1440, default 30). `RunStallDetector` reports a pull with no progress for that long (`LastProgressAt`, set when its steps are saved), a Load procedure, Import or Snapshot running that long, and a run whose session ended; the RunStalled email and the Deployment page's **Pull and Load** health check use it. **Cancel load** stops the Import and Load SQL Agent job (`sp_stop_job`) and marks its runs Failed; a refusal from the Agent (such as the job not running) is shown as it came.

**Updated 2026-11-06 (D-350): linked accounts' folders.** The classic account search returns only its first match, so a shared logon or reconcile account (one other accounts link) is never returned. Its folder is taken from the link the other accounts hold (Safe, folder, object name); its device type and creation method stay blank.

**Updated 2026-11-06 (D-351): an Import's files.** Import and Load lists the export files an Import run imported (`dbo.import_log` rows started within the run: rows, time, result, error) and the Self-Hosted Direct pull it checked; a running Import names the file it is on.
