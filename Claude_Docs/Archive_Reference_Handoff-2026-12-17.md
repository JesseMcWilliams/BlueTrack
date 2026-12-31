# BlueTrack: Handoff, 2026-12-17

> **Stage: Reference (point-in-time snapshot).** Written on 2026-12-17 for whoever picks the project up next (a person or another Claude session). Supersedes `Archive_Reference_Handoff-2026-12-16.md`, which, with the earlier `Archive_Reference_Handoff-*.md` files, stays the record of what came before.

## 1. Where things stand

- **Released: v1.5.5** (2026-11-18). Release numbers go up by 0.0.1 only. **1.5.6 is on hold** by the user's choice ("No release yet"); it would carry D-375 to D-396 and whatever follows.
- **`main`** is at `7dd0fdc` (PR #343) plus this handoff's PR. CI green.
- **Dev site** runs `1.5.5-dev.61+7dd0fdc` on the ASP.NET Core 10.0.16 runtime (Hosting Bundle 10.0.16 installed 2026-12-17). The six live checks pass (`npm run test:live` in `App/E2E`, now in Edge). Notifications SMTP is not configured there (no host, no recipients).
- **Decision register:** last **D-396**; **D-397 is taken** by the CsvHelper 34 branch below; next free **D-398**. **Database scripts:** last `88`; next `89`. Manual scripts: last `10`.
- **Open branch:** `2026-12-17-csvhelper34` in the worktree `C:\Code\BlueTrack-wt`, **not committed** (section 3).

## 2. What the 2026-12-17 session delivered

| PR | Piece | Decisions |
|---|---|---|
| #329 | AD discovery by OU, step 1: per-domain Include/Exclude OU scopes (script 83) with a base risk score and an optional class; the **Service** class. | D-385 |
| #330, #331 | Step 2: computers in a scope become Targets (script 84); DNS names held as Hostname match. | D-386 |
| #332 | Step 3: groups in a scope become Access Groups (script 85). All three steps of `Archive_Planning_AD-Discovery-By-OU.md` are built. | D-387 |
| #333, #334 | Flaky API tests fixed; tests delete the Risk Exceptions and Applications they create. | |
| #335 | Safe ID and Account ID on the Safe and account pages. | D-388 |
| #336 | Database size in the SQL Server health check (Admin > Deployment Info). | D-389 |
| #337 | Where an account is used as a logon or reconcile account (script 86). | D-390 |
| #338 | Self-Hosted Direct can read CyberArk's Pending Accounts list (script 87), a separate list the user moves to tracked, like DNA. Privilege Cloud later. | D-391 |
| #339 | Admin > Database Usage: files, recovery model, backups, space by area and by table (the customer's database is 17 GB). | D-392 |
| #340 | Old data removed after a set period (script 88): deleted-in-source accounts, history snapshots, run and import logs; three Global Application Configuration settings, 0 (keep) by default; `DataPurgeService` runs at most daily. | D-393 |
| #341 | Security updates (.NET 10.0.16, `Microsoft.Bcl.Cryptography` 10.0.16 for GHSA-jhxf-6qff-p2jg, npm audit fixes, Vite 8, Vitest 5) and **`Tools/Test-BlueTrackDependencies.ps1`**, which `New-BlueTrackRelease.ps1` now runs: every release checks for vulnerabilities and updates. Installer minimums: ASP.NET Core 10.0.16, Node 22.12. | D-394 |
| #342 | Microsoft.Data.SqlClient 8 and MailKit 5; test email proven on dev through a local capture SMTP server. | D-395 |
| #343 | Pinia 4 and Vue Router 5; `playwright.live.config.js` uses Edge on Windows (Playwright's headless Chromium doesn't answer Negotiate). | D-396 |

## 3. Next

The user's instruction (2026-12-17): upgrade the next major each dependency check lists, test it (full suites, CI, deploy to dev, live checks), then move to the next item.

1. **CsvHelper 33.1.0 to 34.1.0 (D-397), in progress** in `C:\Code\BlueTrack-wt` (branch `2026-12-17-csvhelper34`, nothing committed):
   - CsvHelper 34 is a rewrite. Only `App/Api/RiskScoring/CsvFileReader.cs` uses it; it is ported (`CsvReader.Create`, `Headers`, `GetString`), with options pinning the v33 behaviour: `Separator = ','` (34 detects it), `DetectSeparatorHint = false`, `MalformedData = Throw` (34 recovers). `CyberArkSourcesController` catches `CsvHelper.CsvFormatException` (was `CsvHelperException`).
   - Compared v33 and v34 on 16 edge-case files (BOM, UTF-16, Windows-1252, ragged rows, quoted line breaks, duplicate headers and more): identical except a 0-byte file, which v33 rejected and v34 reads as no rows. `ReadRowsAsync` now rejects it as 400 "The file is empty: it has no header row." (the account feed already failed a run with no valid rows).
   - New `App/Api.Tests/Unit/CsvFileReaderTests.cs` (6 tests, 8 cases) passes. A full API run passed 1,659 of 1,660; the failure and a failed dependency check were caused by a full disk (item 4 below), so **re-run both**.
   - Still to do: full API and web tests, dependency check, `Tools/New-BlueTrackSbom.ps1`, docs (D-397, release notes, backlog), commit, PR, merge, deploy to dev, live checks.
2. **Microsoft.NET.Test.Sdk 17 to 18 and xunit.runner.visualstudio 2 to 4.**
3. **.NET 11 packages:** left for later (the user agreed).

## 4. Open items

The backlog (`Planning_Backlog.md`) has the full list.

1. **Full C: drive.** On 2026-12-17 the drive was at 0 MB free (127 GB). Cause: `C:\Program Files\Microsoft SQL Server\MSSQL17.MSSQLSERVER\MSSQL\Backup` holds about 19 GB in 1,016 `.bak` files, 886 `BlueTrackTest_*` (CI, since 2026-09-09) and 127 `BlueTrackTest_Local_*`, written by `DeploymentBackupTests.Backup_RealBackupFolder_TriggersRealBackup_ReturnsDownloadableZip` on every full run and never deleted. Later the same day 7.9 GB was free again, by nothing this session did. Asked the user, **no answer yet**:
   - 27: delete the `BlueTrackTest_*.bak` and `BlueTrackTest_Local_*.bak` files (keep `BlueTrack.bak`, `BlueTrack_PreD193_20261009.bak` and the `RollbackTest` file);
   - 28: make the test delete the backup it makes;
   - 29: the rest of the disk (Program Files about 38 GB, Program Files (x86) about 14 GB, `C:\Code` about 7 GB) left alone unless asked.
2. **AD discovery risk reading:** `Archive_Planning_AD-Discovery-By-OU.md` decision 3 still says to confirm with the user that a scope's base score is one more value in the account's risk set (scored by `usp_CalculateRiskScoreForAccessGroupSet`). No record of the confirmation.
3. **Questions for the customer, drafted 2026-12-16, not sent** (the user sends them): their BlueTrack version; an example Safe for the Safe Access Policy that doesn't show compliant, and whether every matching policy should apply (today: first match); what "unlink from Application" means; what a Bulk Onboarding Template import should do; for discovery by OU, which OUs, which object types, roughly how many objects.
4. **Still not sent from the 2026-12-09 handoff:** asking the customer to read Anonymous Authentication and SSL Settings on the `/BlueTrack` application. D-378's keep-alive task covers it whatever they find.
5. **After 1.5.6 reaches the customer:** whether the "CPM activity not read (302)" warnings stop (D-380); their worker memory with D-376; what Database Usage (D-392) shows is taking their 17 GB, and which retention values they set (the suggestion was 365 days for deleted accounts, 730 for history, 180 for run logs; D-393).
6. **The customer's other requests** (backlog): Targets list each target's accounts, a Domain field, tags; Vault group drill-down; one place for risk settings; the CyberArk Applications report drill-down; searchable help; Progress Rules operator change clearing the value.
7. "Built, but never proven" and the environment items (SMTP to a real server, SIEM, second PVWA, remote DC), as before.

## 5. Conventions that are easy to get wrong

All are in `CLAUDE.md` or the docs it links. The lists in the archived handoffs still apply.

- **Working rule:** after each coding step, without asking: commit, run the full tests, push, open a PR into `main`, merge it once CI passes (`gh pr checks N --watch`, then `gh pr merge N --merge`), and move on. **Still ask** before a release or a message to a customer. Deploying to dev for the dependency-upgrade loop (section 3) is authorized.
- **Every release checks for security issues and updates** (the user, 2026-12-17; D-394): `Tools/Test-BlueTrackDependencies.ps1` exits 1 on a vulnerability not accepted with `-AcceptAdvisory`. It needs `npm ci` in `App/Web` and `App/E2E` for its update list. Run it alone: run alongside `dotnet test` it fails to parse `dotnet list` output. After a package change, regenerate the SBOMs (`Tools/New-BlueTrackSbom.ps1`).
- **A package that brings an older vulnerable transitive** (SqlClient 8 brought `Microsoft.Bcl.Cryptography` 10.0.15 into the Migrator) needs a direct pin; the dependency check finds it.
- **Deploy prerequisites:** a new runtime minimum makes the unattended deploy stop at "Install it now?". Run `Deploy/Install-BlueTrack.ps1 -SiteName BlueTrack -Step Prereq.<Name>`, then `-SiteName BlueTrack -Resume`.
- **Git Bash** rewrites `/api/...` arguments into Windows paths: `export MSYS_NO_PATHCONV=1` first.
- **Line endings:** the working copy is CRLF. **Don't use `sed -i` here.** Edit with Python that keeps CRLF, or the Edit tool.
- **Parallel branches** that each add a decision row, a release-note line and a backlog row conflict at the same anchors. Merge one, then merge `main` into the next.
- **Write requests to the live API** need `X-Requested-With: XMLHttpRequest` (D-197).
- **Dev site settings:** note any setting before changing it and put it back. Public repository: no customer or lab data in tracked files.

## 6. How to work here (commands)

| Task | Command |
|---|---|
| API tests | `dotnet test App/Api.Tests` (one class: `--filter "FullyQualifiedName~Name"`) against `BlueTrackTest_Local`; rebuild it with `powershell -File Tools/Reset-BlueTrackLocalTestDb.ps1` after a new or changed script. |
| Web tests | `npx vitest run` in `App/Web`. E2E: `npx playwright test` in `App/E2E` (not while CI runs). |
| Live checks of dev | In `App/E2E`, with `BLUETRACK_LIVE_URL` set to the dev site: `npm run test:live` (Edge on Windows; `BLUETRACK_LIVE_CHANNEL` overrides). |
| Dependency check | `powershell -NoProfile -ExecutionPolicy Bypass -File Tools/Test-BlueTrackDependencies.ps1` |
| Deploy to the dev site | From the main checkout on an up-to-date, clean `main`: `powershell -NoProfile -ExecutionPolicy Bypass -File Deploy/Install-BlueTrack.ps1 -ConfigFile Deploy/State/answers.BlueTrack.json`. |
| Release (ask first) | `Tools/New-BlueTrackRelease.ps1 -Version X.Y.Z -Push` (runs the dependency check; `-AcceptAdvisory` to accept one), merge the PR after CI, then `-Version X.Y.Z -Tag -Push`. |

## 7. Where to look

- Rules and folder map: `CLAUDE.md`. Architecture: `Claude_Docs/Design_Architecture.md`.
- AD discovery by OU (D-385 to D-387): `Archive_Planning_AD-Discovery-By-OU.md`, `App/Api/AdDiscovery/`, `AdDiscoverySection.vue`.
- Pending Accounts (D-391): `web.pending_account`, `PendingAccountsController.cs`, the `PendingAccounts` pull step in `App/Api/CyberArkDirect/` (`PvwaClient.cs`, `PullProgress.cs`).
- Database Usage and purge (D-392, D-393): `DatabaseUsageController.cs`, `DatabaseUsage.vue`, `App/Api/Data/DataPurgeRepository.cs`, `App/Api/DataPurge/DataPurgeService.cs`, `DataPurgeTests`.
- Dependency check (D-394 to D-396): `Tools/Test-BlueTrackDependencies.ps1`, `Tools/README.md`, `Deploy/Modules/BlueTrack.Prereqs.psm1` (minimum versions).
