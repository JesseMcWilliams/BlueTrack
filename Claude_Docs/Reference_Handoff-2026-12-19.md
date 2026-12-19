# BlueTrack: Handoff, 2026-12-19

> **Stage: Reference (point-in-time snapshot).** Written on 2026-12-19 for whoever picks the project up next (a person or another Claude session). Supersedes `Archive_Reference_Handoff-2026-12-18.md`, which, with the earlier `Archive_Reference_Handoff-*.md` files, stays the record of what came before.

## 1. Where things stand

- **Released: v1.5.6** (2026-12-18, PR #376): D-375 to D-416. Signed tag `v1.5.6`, GitHub verified the signature; the GitHub release **BlueTrack v1.5.6** has its notes. The release tool's dependency check passed (no vulnerabilities, everything on its latest version, the twelve Microsoft 11.0.1 packages deferred, D-402). Release numbers go up by 0.0.1 only; the next is 1.5.7.
- **Unreleased on `main`:** D-417 (the installer's keep-alive check, PR #377) and the feature gaps plan's steps so far, D-419 to D-425 (PRs #379 to #385).
- **Dev site** runs **1.5.6** (built from `2ec338b`, deployed 2026-12-18 about 22:40 local; pre-deployment backup in `C:\Data\Backups`). Smoke test: all health checks healthy, the SPA served. **11 live checks pass.** #377 changed only the installer's check (the running keep-alive task already worked), so the site needs no redeploy for it. Notifications SMTP is not configured there.
- **Decision register:** last **D-425**; next **D-426**. **Database scripts:** last `92`; next `93`. Manual scripts: last `10`.
- **`main` is the only branch**, locally and on GitHub. On 2026-12-18 ten merged `2026-12-18-*` branches were still on GitHub (the earlier handoff said otherwise); all were checked as merged and deleted. Merge with `gh pr merge N --merge --delete-branch`.
- **Dependencies:** `Test-BlueTrackDependencies.ps1 -RequireLatest` passes (after #375). Tests: API 1,720, Vitest 1,099, E2E 116.

## 2. What happened on 2026-12-18 (evening) and 2026-12-19

| PR | Piece | Decisions |
|---|---|---|
| #374 | Handoff 2026-12-18: #372, #373 and the CI-watch slip. | |
| #375 | glob 15.0.9 and minimatch 11.0.19 (indirect, `App/Web`; the dependency check listed them). Development-only, so the Web SBOM is unchanged. | |
| #376 | **Release v1.5.6** (the release tool: version, release notes dated 2026-12-18, Published_Docs, SBOMs; the Web SBOM gained markdown-it 15.1.1 and its six dependencies, D-415). | |
| #377 | **Installer: the keep-alive check reads the task's last run through COM.** The 1.5.6 deploy warned "did not run within 2 minutes" though the task ran and returned 0: on this host (Windows Server 2019, build 17763) `Get-ScheduledTaskInfo` reports the minutes as the seconds (22:45:45 for a run logged at 22:45:01). `Get-BlueTrackTaskLastRun` uses the Task Scheduler COM API. Proven with `-Step Iis.KeepAlive`. Lesson added. | D-417 |
| #378 | **Feature gaps plan** (`Planning_Feature-Gaps.md`), the user's answers recorded, backlog cleaned up, this handoff. | D-418 |
| #379 | Plan step 1: export on CyberArk Applications (and an application's Safes), Safe Access and DNA Accounts. | D-419 |
| #380 | Plan step 1: export on Targets, Access Groups, Risk Exceptions and Applications; the first three in their import's columns, so a changed file imports back. `IN @Keys` lists are read in batches of 2,000 (SQL Server's 2,100-parameter limit). | D-420 |
| #381 | Plan step 2: the two exception worklists share `ExceptionWorklist.vue` on the exception list (Scope filter, sort, paging, export); new status value `Overdue`. | D-421 |
| #385 | Plan step 5, second part: an access group's targets and members; Previous and Next on a record opened from a list (`RecordPager.vue`, `listState.rememberOrder`); the analyst's flow in `Design_Application-Structure.md`. | D-425 |
| #384 | Plan step 5, first part: `RecordLink.vue`; record names link to their pages in 28 places (the router's own permission check decides). | D-424 |
| #383 | Plan step 4: the Safes list at `/safes` (top nav **Safes**): Application, accounts, highest risk, CPM, direct members, policy result; filter, sort, paging, export; this handoff's update. | D-423 |
| #382 | Plan step 3: Edit on Group → Role Mapping (role), break-glass accounts (name, notes) and API client mappings (role, order, name); what identifies a record stays fixed. | D-422 |

## 3. Next: the feature gaps plan

The 2026-12-18 review found 22 gaps (two code surveys; the main claims checked by hand). The user answered each on 2026-12-19 (D-418) and asked for them to be built **in the plan's order**: `Planning_Feature-Gaps.md` has the order table, each item's design and a Status column to mark as steps ship. **Steps 1 to 5 are done (D-419 to D-425); step 6, exception approvals (0 to 3, default 1; Pending and Rejected; edits until approved), is next.** In short:

1. Exports where missing (12); exception worklists (14); edit for the three admin lists without one (15); a Safes list (8); the analyst's links (17).
2. Exception approvals 0 to 3, default 1, editable until approved (1, 15); reminders and the action at expiry (2).
3. API-key limits: **per-key permissions**, read-only by default (22); scoping by **Safe membership**, with the seeded Auditor role widened to read-only access to everything (3). Chosen by the user on 2026-12-19.
4. Notifications (13), monitoring (20), a schedule per feed (19).
5. Owners from the directory (4); dashboard filters (16); saved views (18); record history (9); goals and forecast (7); scheduled reports (5); the backlog's source pages, Privilege Cloud Direct and Bulk Onboarding (11); Safe Access Policy combining (21).

**Decided against:** writing to CyberArk (BlueTrack is reporting-only). **Future:** ticketing (backlog).

## 4. Open items

The backlog (`Planning_Backlog.md`) has the full list.

1. **Waiting on the customer:** Safe Access Policy combining (plan item 21) needs their example Safe.
2. **Flaky test, cause unknown (D-400):** `NotificationChecksTests.AuditChainBroken_EmailsWhenAnAuditEventWasChanged_Once` failed once in CI (PR #346). If it fails again, its message lists what it found: read the CI log.
3. **Questions for the customer, drafted 2026-12-16, not sent** (the user sends them): their BlueTrack version; an example Safe for the Safe Access Policy that doesn't show compliant, and whether every matching policy should apply (plan item 21); what "unlink from Application" means; what a Bulk Onboarding Template import should do; for discovery by OU, which OUs, object types and rough counts. **Still not sent from 2026-12-09:** reading Anonymous Authentication and SSL Settings on the `/BlueTrack` application.
4. **After 1.5.6 reaches the customer:** whether the "CPM activity not read (302)" warnings stop (D-380); their worker memory with D-376; what Database Usage (D-392) shows is taking their 17 GB, and which retention values they set (suggested: 365 days deleted accounts, 730 history, 180 run logs; D-393).
5. "Built, but never proven" and the environment items (SMTP to a real server, SIEM, second PVWA, remote DC, a Privilege Cloud lab tenant), as before.
6. **Build server housekeeping:** Claude Code extension 2.1.340 goes after a VS Code restart. The Vault's `stats.log` is 215 MB. The lab Vault shares the C: drive (29 GB free on 2026-12-18): a full disk stops it.
7. `Get-BlueTrackResourceUsage.ps1` still reads `Get-ScheduledTaskInfo` (D-417): it shows only hours and minutes, so the wrong seconds don't matter there.
8. **Possibly flaky:** `AdAccountDiscoveryMultiDomainTests` failed once locally on 2026-12-19 and passed five times running after. If it fails again, read its message before rerunning.

## 5. Conventions that are easy to get wrong

All are in `CLAUDE.md` or the docs it links. The lists in the archived handoffs still apply.

- **Working rule:** after each coding step, without asking: commit, run the full tests, push, open a PR into `main`, merge it once CI passes (`gh pr checks N --watch`, then `gh pr merge N --merge`). Right after `gh pr create`, `--watch` can print "no checks reported" and exit before the check exists: wait until `gh pr checks N` lists `test`, and never chain the merge with `&&` on the watch, and move on. **Still ask** before a release or a message to a customer, and before anything outside the repo and the dev site (the lab Vault, deleting files on the server).
- **Every release checks for security issues and requires everything on its latest version** (D-394, D-404): the release tool runs `npm ci`, `dotnet restore` and `Tools/Test-BlueTrackDependencies.ps1 -RequireLatest` (exit 1 a vulnerability, 2 an update not taken and not deferred). A deferral in `Tools/dependency-deferrals.json` needs the user's decision. Run the check alone (alongside `dotnet test` it can't parse `dotnet list`); by hand, run `npm ci` in `App/Web` and `App/E2E` first, or it shows updates already made.
- **`dotnet add package` reformats the `.csproj`** (it collapsed the multi-line `BlueTrackStampVersion` target): change the version line by hand instead.
- **`New-BlueTrackSbom.ps1`** rewrites the timestamp of every SBOM; commit only the SBOMs whose components changed.
- **A full C: drive** breaks builds, the dependency check, a test, and the lab Vault, with errors that don't say "disk full". Check free space first when several unrelated things fail.
- **Tests run one class at a time** (`DisableTestParallelization` in `App/Api.Tests/AssemblyInfo.cs`); a `[Collection]` doesn't change that. The API's background services still run alongside.
- **The CI database `BlueTrackTest`** is rebuilt every run (FULL recovery, harmless there); it has its own SQL Agent audit purge job at 03:00. `BlueTrackTest_Local` is SIMPLE after a reset (D-401).
- **Deploy prerequisites:** a new runtime minimum stops the unattended deploy at "Install it now?": run `Deploy/Install-BlueTrack.ps1 -SiteName BlueTrack -Step Prereq.<Name>`, then `-SiteName BlueTrack -Resume`.
- **Git Bash** rewrites `/api/...` arguments into Windows paths: `export MSYS_NO_PATHCONV=1` first. Use absolute paths in `rm`; relative ones it can't resolve are refused.
- **Line endings:** the working copy is CRLF. **Don't use `sed -i` here.** Edit with Python that keeps CRLF, or the Edit tool.
- **Write requests to the live API** need `X-Requested-With: XMLHttpRequest` (D-197).
- **Dev site settings:** note any setting before changing it and put it back. Public repository: no customer or lab data in tracked files.

## 6. How to work here (commands)

| Task | Command |
|---|---|
| API tests | `dotnet test App/Api.Tests` (one class: `--filter "FullyQualifiedName~Name"`) against `BlueTrackTest_Local`; rebuild it with `powershell.exe -NoProfile -ExecutionPolicy Bypass -File Tools/Reset-BlueTrackLocalTestDb.ps1` (from the repo root; allowed without a prompt) after a new or changed script. |
| Web tests | `npx vitest run` in `App/Web`. E2E: `npx playwright test` in `App/E2E` (not while CI runs). |
| Live checks of dev | In `App/E2E`, with `BLUETRACK_LIVE_URL=https://bluetrack.company.com`: `npm run test:live` (Edge on Windows; 11 checks, read-only except Verify, which adds one audit entry). |
| Dependency check | `powershell -NoProfile -ExecutionPolicy Bypass -File Tools/Test-BlueTrackDependencies.ps1` |
| Deploy to the dev site | From the main checkout on an up-to-date, clean `main`: `powershell -NoProfile -ExecutionPolicy Bypass -File Deploy/Install-BlueTrack.ps1 -ConfigFile Deploy/State/answers.BlueTrack.json`. |
| Release (ask first) | `Tools/New-BlueTrackRelease.ps1 -Version X.Y.Z -Push` (runs the dependency check), merge the PR after CI, then `-Version X.Y.Z -Tag -Push`. |

## 7. Where to look

- **The plan being built:** `Claude_Docs/Planning_Feature-Gaps.md` (D-418).
- Rules and folder map: `CLAUDE.md`. Architecture: `Claude_Docs/Design_Architecture.md`. Packages and versions: `Design_Dependencies-And-External-Integrations.md`.
- CSV reading (D-397): `App/Api/RiskScoring/CsvFileReader.cs`, `CsvFileReaderTests`.
- Backup test folders (D-397): `App/Api.Tests/Integration/TestBackupFolder.cs`. Local test database reset (D-401): `Tools/Reset-BlueTrackLocalTestDb.ps1`.
- Keep-alive check (D-399, D-417): `Deploy/Modules/BlueTrack.Iis.psm1` (`Register-BlueTrackKeepAliveTask`, `Get-BlueTrackTaskLastRun`).
- Audit chain (D-400): `App/Api/Audit/AuditChain.cs` (`SealOnceAsync`, `VerifyAsync`), `Database/54_BlueTrack_AuditChain.sql`.
- Target domain and tags (D-408, D-409, D-416): `TargetDomains` in `App/Api/Models/Target.cs`, `App/Api/Data/TagRepository.cs`, `App/Web/src/components/TagInput.vue`; imports in `App/Api/Imports/RiskScoringImportService.cs`, header synonyms in `App/Web/src/utils/csvHeaderMapping.js`.
- Vault group nesting (D-411): `Database/91_BlueTrack_VaultGroupNestedPath.sql` (`usp_Load_GroupMembership`).
- Application pages and score (D-412, D-413): `SafeAccessRepository.GetApplicationAsync`, `App/Api/Data/ApplicationRiskScore.cs`, `App/Web/src/views/reports/CyberArkApplicationDetail.vue`, `Database/92_BlueTrack_ApplicationRiskScore.sql`.
- Risk Score hub (D-414): `App/Api/Controllers/RiskSettingsController.cs`, `App/Web/src/views/admin/RiskScoreAdmin.vue` (tabs `RiskAlgorithm.vue`, `RiskItemScores.vue`).
- Help (D-415): `App/Web/src/help/helpDocs.js`, `helpContent.js` (globs `User_Docs/*.md`), `App/Web/src/views/Help.vue`.
