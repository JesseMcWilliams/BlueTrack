# BlueTrack: Handoff, 2026-12-18

> **Stage: Reference (point-in-time snapshot).** Written on 2026-12-18 for whoever picks the project up next (a person or another Claude session). Supersedes `Archive_Reference_Handoff-2026-12-17.md`, which, with the earlier `Archive_Reference_Handoff-*.md` files, stays the record of what came before.

## 1. Where things stand

- **Released: v1.5.5** (2026-11-18). Release numbers go up by 0.0.1 only. **1.5.6 is on hold** by the user's choice ("No release yet"); it would carry D-375 to D-416.
- **`main`** is at `3e14154` (PR #373) plus this handoff update's PR. CI green. The dev site runs `f080e41`: #372 and #373 changed only docs and the live checks, so it needs no redeploy.
- **Dev site** runs `1.5.5-dev.120+f080e41` (PR #371, deployed 2026-12-18 21:02 local; database scripts 89 to 92 applied, pre-deployment backup in `C:\Data\Backups`). The installer's smoke test passed (all reported health checks healthy, the SPA served); `/BlueTrack/api/me` answers 200. The **11 live checks pass** (`npm run test:live`, 2026-12-18), five of them new for D-408 to D-416. Notifications SMTP is not configured there.
- **Decision register:** last **D-416**; next **D-417**. **Database scripts:** last `92`; next `93`. Manual scripts: last `10`.
- **No open PRs. `main` is the only branch**, locally and on GitHub: the user had every merged branch deleted (2026-12-18, again after #371); merge with `gh pr merge N --merge --delete-branch` to keep it so. The worktree `C:\Code\BlueTrack-wt` is removed; make a new one for parallel work if needed.
- **The dependency-upgrade loop is finished** (the user, 2026-12-17: upgrade each newer major the check lists, test, move on). **.NET 11: not taken** (D-402, the user, 2026-12-18): the ASP.NET Core 11.0.1 packages target only `net11.0`, and .NET 11 (STS) ends support on the same date as .NET 10 LTS (2028-11-14), so BlueTrack stays on .NET 10. `Test-BlueTrackDependencies.ps1 -RequireLatest` (D-403, D-404) passes: no vulnerabilities, everything on its latest version, the twelve Microsoft 11.0.1 packages deferred (D-402). `actions/checkout` v7.0.1 and `@cyclonedx/cyclonedx-npm` 7.0.1 are taken (D-405); CI ran green on checkout v7. **markdown-it** ^15.1.1 was added for Help (D-415): npm audit clean, nothing outdated.
- **Build warnings:** none in the API and test projects since #370. The NU1510 warning on the `System.Security.Cryptography.Xml` pin is silenced on that reference only (the pin is the D-153/D-394 security floor).

## 2. What the 2026-12-18 session delivered

| PR | Piece | Decisions |
|---|---|---|
| #344 | The 2026-12-17 handoff. | |
| #345 | **CsvHelper 33 to 34.** `CsvFileReader` ported, with options pinning 33's behaviour (comma separator, no `sep=` hint, malformed quoting throws `CsvFormatException`); a 0-byte file is now a 400 "The file is empty". **Backup tests** write to a folder they own and delete it (`TestBackupFolder`); they had left about 19 GB of `.bak` files in SQL Server's default backup folder. The dependency tables in `Design_Dependencies-And-External-Integrations.md` brought up to the project files. | D-397 |
| #346 | **Microsoft.NET.Test.Sdk 18.13.0, xunit.runner.visualstudio 4.0.2** (still xunit 2.9.3, which the runner supports); @playwright/test 1.66.1, @vitejs/plugin-vue 6.1.2. Same 1,660 tests found; a failing test still fails `dotnet test`. | D-398 |
| #347 | **Installer:** no false "keep-alive task's first request didn't work (Last Run Result 0)" warning. Re-registering the task can start a run in the same second; the check now notes the time before registering. | D-399 |
| #348 | The audit-chain email test, which failed once in CI, now explains a failure (cause not found; section 4). | D-400 |
| #349 | This handoff. | |
| #350 | `Reset-BlueTrackLocalTestDb.ps1` sets the **SIMPLE** recovery model: a reset recreated the database as FULL (a copy of `model`), and after the backup tests' full backup its log grew with every run. Checked after a reset and a full test run: SIMPLE, log 72 MB. | D-401 |
| #351 | Handoff update for #349 and #350. | |
| #352 | **Stay on .NET 10 LTS** (above). vue 3.5.48; the CycloneDX for .NET local tool 6.2.0 to 6.3.2 (the check doesn't cover it; SBOMs regenerated, components unchanged). Checked, not taken (newer majors): `@cyclonedx/cyclonedx-npm` 7.0.1, `actions/checkout` v7.0.1. Transitive NuGet updates (IdentityModel, Azure.Core) have no advisories; not pinned. | D-402 |
| #353 | Handoff update for #352. | |
| #354 | vue-router 5.7.6; `npm update` in `App/Web` (ten indirect packages behind their ranges: minimatch 11.0.18, ws 8.23.4 and others). | D-403 |
| #355 | **The dependency check covers more**: indirect npm packages; this machine's Node.js, .NET SDK and ASP.NET Core runtime (a missed security release fails it, with an ID such as `Node.js-26.15.0` for `-AcceptAdvisory`); the tools in `dotnet-tools.json` and `New-BlueTrackSbom.ps1`; GitHub Actions pinned by commit. Tested on a copy pretending old versions. Also the @babel/parser patches. | D-403 |
| #356 | Handoff update for #353 to #355. | |
| #357 | **Releases require every package on its latest version**: `-RequireLatest` (exit 2) and `Tools/dependency-deferrals.json` (.NET 11 deferred, D-402); the release tool runs `npm ci` and `dotnet restore` first. Tested in a scratch clone (stopped as it should, then passed with test deferrals). It found **AWSSDK.SecretsManager 4.1.100.1**, taken. | D-404 |
| #358 | **`actions/checkout` v7.0.1** (runner v2.338.2 meets v5's minimum; no trigger or git use v6 or v7 changes) and **`@cyclonedx/cyclonedx-npm` 7.0.1** (`--sv 1.6` kept; Web SBOM components unchanged). API SBOM brought up to AWSSDK 4.1.100.1. | D-405 |
| #359 | This handoff update (#357, #358, the dev deploy). | |
| #360 | **AD discovery:** an account found under a discovery OU scores the **higher** of the OU's base score and its Access Groups' score (the user: not a combination). | D-406 |
| #361 | **Targets:** an Accounts column and each target's accounts on its page, with a link to Account Progress filtered to it (a primary target includes its linked targets' accounts). | D-407 |
| #362 | **Targets: a Domain** (script 89), set by hand or bulk edit, else read from the first FQDN identifier; sortable column, searchable. | D-408 |
| #363 | **Tags on Targets and Access Groups** (script 90): free text, suggested from tags in use, bulk Add/Remove tags, a Tags column and Tag filter on both lists. | D-409 |
| #364 | **Rule conditions** (Progress Rules, DNA tracking rules): changing the operator clears a value that no longer fits. | D-410 |
| #365 | **Vault groups:** a member reached through a directory group is shown through it ("Via Vault group: X > Y"); nested groups followed up to 10 deep (script 91). Self-Hosted Direct pulls only. | D-411 |
| #366 | **CyberArk Applications:** a page per AppID (details, authentication methods, the Safes it can retrieve from) and a Highest risk score column. | D-412 |
| #367 | **Application risk score** (script 92): the highest reachable score lowered per kind of authentication method; discounts and a floor (default 40%) on Admin > Risk Score > Defaults. The user chose a discount per method. | D-413 |
| #368 | **Admin > Risk Score is the one place for risk settings:** new Algorithm tab (moved from Global Application Configuration, now `ManageRiskScoreBands`) and Scores tab, plus links to related pages. The user chose a hub with an overview. | D-414 |
| #369 | **Help:** the user guides inside BlueTrack (`/help`, open to anyone signed in), searchable, rendered with markdown-it. | D-415 |
| #370 | The API and test projects build with **no warnings** (NU1510, five CS8604, one xUnit1026). | |
| #371 | **Inventory imports read Domain and Tags:** Target Inventory reads Domain and Tags, Access Group Inventory reads Tags; in the templates and header auto-detection. A blank Domain keeps the Target's; tags are only added. | D-416 |
| #372 | This handoff update (#360 to #371, the dev deploy). | |
| #373 | **Five more live checks** (Help, the Risk Score tabs, a CyberArk Application's page, Domain and Tags on the lists, the import templates); 11 pass against the dev site. Merged before its CI had started (the slip below); CI then passed on the PR and on `main`. | |

**On the build server (not in the repo), with the user's approval:**

- Deleted 1,015 test backups (`BlueTrackTest_*.bak`, `BlueTrackTest_Local_*.bak`) from `C:\Program Files\Microsoft SQL Server\MSSQL17.MSSQLSERVER\MSSQL\Backup`; kept `BlueTrack.bak`, `BlueTrack_PreD193_20261009.bak` and `RollbackTest`. The C: drive had reached 0 MB free; it now has about 28 GB.
- `BlueTrack` (dev) and `BlueTrackTest_Local` switched from FULL to **SIMPLE** recovery (the user: "Switch the db to simple"), logs shrunk from 3.0 GB and 2.2 GB to 264 MB. Nothing in BlueTrack sets the recovery model.
- Removed 5 obsolete Claude Code extension versions and an old C# Dev Kit from `%USERPROFILE%\.vscode\extensions`.
- The CyberArk lab **Vault** (`PrivateArk Server` service) had stopped after the disk filled ("ITAPE268E ... Out of space"), so PVWA couldn't log on and the 01:30 scheduled pull failed. Restarted; a pull and the Import, Load and Snapshot after it succeeded.
- **.NET SDK 10.0.402 to 10.0.405** (the user: "install the SDK"), from Microsoft's installer, its SHA-512 checked against the release metadata and its signature valid. It replaced 10.0.402 and the 10.0.13 runtime that came with it (same 10.0.4xx band); SDK 10.0.400 and runtime 10.0.11 stay (Visual Studio's). API tests pass with it (1,660); the CI runner on this host uses it too.
- **Node.js 26.8.1 to 26.15.1** (the user, after D-403's check found it three security releases behind): the MSI from nodejs.org, SHA-256 matched `SHASUMS256.txt`, OpenJS Foundation signature valid. npm is 11.21.3. The CI runner uses it; all tests pass on it.
- **Claude Code permission (user settings, `%USERPROFILE%\.claude\settings.json`):** the user had the reset of the local test database allowed without a prompt, `powershell.exe -NoProfile -ExecutionPolicy Bypass -File Tools/Reset-BlueTrackLocalTestDb.ps1` (from the repo root) or with the full path `C:/Code/BlueTrack/Tools/...`. Auto mode had refused it twice; the user then ran it once by hand, after scripts 89 to 92.
- Not done: removing the .NET 10.0.11 runtime (item 34 in the session). It is the pack of SDK 10.0.400, installed by Visual Studio; removing it would break that SDK, and it can go only through the Visual Studio Installer. (10.0.13 went with SDK 10.0.402, above.)

## 3. Next

Nothing is in progress. Candidates, for the user to choose:

1. **Release 1.5.6** when the user asks (ask first). The release tool runs `npm ci`, `dotnet restore` and the dependency check with `-RequireLatest` (D-394, D-404), and stops on a vulnerability or an update not taken.
2. Nothing blocks 1.5.6's dependency check: `actions/checkout` v7 and `@cyclonedx/cyclonedx-npm` 7 are taken (D-405); .NET 11 is deferred in `Tools/dependency-deferrals.json` (D-402; revisit with .NET 12 LTS). New releases may appear before then: the release tool says what to take.
3. The customer's open requests (section 4, item 6), most waiting on their answers.

## 4. Open items

The backlog (`Planning_Backlog.md`) has the full list.

1. **Flaky test, cause unknown (D-400):** `NotificationChecksTests.AuditChainBroken_EmailsWhenAnAuditEventWasChanged_Once` failed once in CI (PR #346) and passed on re-run and locally. Ruled out: parallel tests (the assembly disables them), sealing gaps, the retention purge. If it fails again, its message lists the seals around its own, the chain state, purged runs and what the check found: read the CI log.
2. **The dependency check now also covers** indirect npm packages, this machine's Node.js, .NET SDK and ASP.NET Core runtime (a missed security release fails it), the tools in `dotnet-tools.json`, the cyclonedx-npm pin and the CI actions (D-403). Still not covered: SQL Server, Windows and IIS patch levels.
3. **AD discovery risk reading: settled** (D-406): the higher of the scope's base score and the group score, not a combination.
4. **Questions for the customer, drafted 2026-12-16, not sent** (the user sends them): their BlueTrack version; an example Safe for the Safe Access Policy that doesn't show compliant, and whether every matching policy should apply (today: first match); what "unlink from Application" means; what a Bulk Onboarding Template import should do; for discovery by OU, which OUs, which object types, roughly how many objects. **Still not sent from 2026-12-09:** asking them to read Anonymous Authentication and SSL Settings on the `/BlueTrack` application.
5. **After 1.5.6 reaches the customer:** whether the "CPM activity not read (302)" warnings stop (D-380); their worker memory with D-376; what Database Usage (D-392) shows is taking their 17 GB, and which retention values they set (suggested: 365 days deleted accounts, 730 history, 180 run logs; D-393).
6. **The customer's requests** (backlog, "A customer's requests"): built on 2026-12-18 (D-406 to D-416): each target's accounts, a Domain, tags (and in the imports), the Vault group drill-down, one place for risk settings, the CyberArk Applications page and score, searchable help, the operator change. **Waiting on the customer:** what "unlink from Application" means (Safe or account can be set to None; the CSV import can't clear it), and an example Safe for Safe Access Policies (first match today). Also still open there: a page of what each source discovered, and the Bulk Onboarding Template import (asked what it should do).
7. "Built, but never proven" and the environment items (SMTP to a real server, SIEM, second PVWA, remote DC), as before.
8. **Build server housekeeping:** Claude Code extension 2.1.340 goes after a VS Code restart. The Vault's `stats.log` is 215 MB. The lab Vault shares the C: drive: a full disk stops it. github.com (git push) was unreachable from this server for a few minutes on 2026-12-18 while api.github.com worked and GitHub reported no incident; it came back on its own.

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

- Rules and folder map: `CLAUDE.md`. Architecture: `Claude_Docs/Design_Architecture.md`. Packages and versions: `Design_Dependencies-And-External-Integrations.md`.
- CSV reading (D-397): `App/Api/RiskScoring/CsvFileReader.cs`, `CsvFileReaderTests`.
- Backup test folders (D-397): `App/Api.Tests/Integration/TestBackupFolder.cs`. Local test database reset (D-401): `Tools/Reset-BlueTrackLocalTestDb.ps1`.
- Keep-alive check (D-399): `Deploy/Modules/BlueTrack.Iis.psm1` (`Register-BlueTrackKeepAliveTask`).
- Audit chain (D-400): `App/Api/Audit/AuditChain.cs` (`SealOnceAsync`, `VerifyAsync`), `Database/54_BlueTrack_AuditChain.sql`.
- Target domain and tags (D-408, D-409, D-416): `TargetDomains` in `App/Api/Models/Target.cs`, `App/Api/Data/TagRepository.cs`, `App/Web/src/components/TagInput.vue`; imports in `App/Api/Imports/RiskScoringImportService.cs`, header synonyms in `App/Web/src/utils/csvHeaderMapping.js`.
- Vault group nesting (D-411): `Database/91_BlueTrack_VaultGroupNestedPath.sql` (`usp_Load_GroupMembership`).
- Application pages and score (D-412, D-413): `SafeAccessRepository.GetApplicationAsync`, `App/Api/Data/ApplicationRiskScore.cs`, `App/Web/src/views/reports/CyberArkApplicationDetail.vue`, `Database/92_BlueTrack_ApplicationRiskScore.sql`.
- Risk Score hub (D-414): `App/Api/Controllers/RiskSettingsController.cs`, `App/Web/src/views/admin/RiskScoreAdmin.vue` (tabs `RiskAlgorithm.vue`, `RiskItemScores.vue`).
- Help (D-415): `App/Web/src/help/helpDocs.js`, `helpContent.js` (globs `User_Docs/*.md`), `App/Web/src/views/Help.vue`.
