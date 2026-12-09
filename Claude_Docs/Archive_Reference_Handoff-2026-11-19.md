# BlueTrack: Handoff, 2026-11-19

> **Stage: Archive (superseded by `Reference_Handoff-2026-12-09.md`).** Was the point-in-time snapshot of 2026-11-19. Written on 2026-11-19 for whoever picks the project up next (a person or another Claude session). Supersedes `Archive_Reference_Handoff-2026-11-12.md` (1.5.4, D-354 to D-360), which, with `Archive_Reference_Handoff-2026-11-10.md`, `Archive_Reference_Handoff-2026-11-06.md`, `Archive_Reference_Handoff-2026-11-05.md` and `Archive_Reference_Handoff-2026-10-21.md`, stays the place for that history. Facts about the code live in the code and the other `Claude_Docs/` files; this note points at them.

## 1. Where things stand

- **Released: v1.5.5** (2026-11-18; signed tag on `442d7cd`, GitHub verified the signature). It carries D-354 to D-374. Release numbers go up by 0.0.1 only.
- **`main`** is at `293dbc9` (PR #314, the release). Nothing is unreleased.
- **CI:** green on `main`.
- **Dev site** runs a `1.5.4-dev` build of `a68e7a4` (the last commit before the release commit; the same code). Install, Smoke and the checks in section 2 passed on it. It doesn't need redeploying for 1.5.5.
- **Decision register:** last **D-375** (section 3: the job scripts update an existing job in place; unreleased); next **D-376**. **Database scripts:** last `81`; next `82`. Manual scripts: last `10` (`04` and `05` changed by D-375).
- **No open branches or PRs** other than this handoff's.

## 2. What the 2026-11-18 session delivered

The trigger: a customer's nightly Self-Hosted Direct pull stopped after 11/13, so every Import then failed on a pull "more than 20 hours old", and nothing said why. Their logs showed the API (and with it the in-process pull scheduler) wasn't running after an IIS recycle. Their samples also showed the worker growing from 78 MB to 3.6 GB during a Pull now and keeping it. The customer's report names their server and a user: it stays out of tracked files.

| PR | Piece | Decisions |
|---|---|---|
| #298 | The 2026-11-12 handoff. | |
| #299 | **API starts log** (script 75, `web.api_run`): each start and clean stop; Admin > Deployment shows them and flags a gap of 5 minutes or more when the API wasn't running. | D-361 |
| #300 | **Pull scheduler state** (script 76): the scheduler records each wake; Data Sources shows the next pull and warns when the scheduler hasn't checked in for 5 minutes. | D-362 |
| #301 | **Missed pull:** the health check goes Degraded 10 minutes after a scheduled pull that never started, and the new **SelfHostedPullMissed** notification (script 77, off by default) emails it. | D-363 |
| #302 | The Import's "pull too old" message says why and names the Operations Guide section (script 78). | D-364 |
| #303 | Operations Guide: **"A Nightly Pull Didn't Run"** (IIS keep-loaded settings, WAS event IDs to look for). | D-365 |
| #304 | `Get-BlueTrackResourceUsage.ps1`: is the API kept loaded, the pool's WAS events for 7 days, API starts, pulls and Import job history. | D-366 |
| #305 | **Catch-up:** the scheduler's first wake runs a missed pull (within 12 hours of its time, with no pull or Import since), triggered by "schedule (catch-up)". | D-367 |
| #306, #307 | **Load indexes:** staged Self-Hosted accounts by AccountId (script 79); staged object properties by Safe and file (script 80; a forced loop join fell from 16M reads / 85 s to 54k reads / 0.2 s). | D-368, D-369 |
| #308 | **Risk findings** look up privileged DNA users once, in an indexed temp table (script 81; same results on the benchmark). | D-370 |
| #309 | **Memory release:** 5 s after a pull or DNA import, a compacting full GC gives memory back to Windows (a probe: 1.87 GB of garbage to 15 MB). | D-371 |
| #310 | **Pull streaming:** PVWA answers are streamed and mapped while parsed (`ReadJsonAsync`, `ForEachPagedAsync`); a synthetic pull allocated 496 MB instead of 1,471 MB. | D-372 |
| #311 | The resource tool saves the listed statements' query plans as `.sqlplan` files in `<OutFile>-plans` (`-NoPlans` to skip). | D-373 |
| #312 | Release Notes "Upgrading" for 1.5.5; the backlog's memory entry. | |
| #313 | Pull lines, API starts and the memory-release line reach the **Windows Application log** (the EventLog provider's default is Warning; `appsettings.json` now lifts those categories to Information). | D-374 |
| #314 | **Release v1.5.5.** | |

Checked on the dev site after #313: API starts and clean stops recorded; the scheduler's check updates every minute; Pull now succeeded in 14 s with its lines in the Application log; memory released 5 s later (72 MB to 47 MB); Import, Load and Snapshot succeeded with scripts 79 to 81 applied. The dev data is small (2,455 accounts), so this proves the code runs, not the size of the gains.

## 3. The customer's first 1.5.5 report (read 2026-11-19)

They sent `Get-BlueTrackResourceUsage.ps1 -SampleSeconds 300` (with a Pull now), its plans folder, and their own IIS and event-log queries. The files are in `C:\Code\References\Misc Docs`, outside the repo; they name the server and users, so none of that goes into tracked files. Times below are the server's local time unless marked UTC.

**Read it knowing when they upgraded:** 1.5.5 went in at about 4:10 PM on 11/18, minutes before the report. `web.api_run` (new in 1.5.5) holds one start, 21:11 UTC; WAS logged 5078 at 4:10 PM and an admin recycle (5079) at 4:11 PM. So the 11/18 scheduled pull and 2:00 AM Load ran on 1.5.4.

- **Missed pulls happened with the keep-loaded settings on.** Their IIS output, taken before the install, shows AlwaysRunning, preload True, and the report finds Web-AppInit installed. The pool recycles every 1.05:00:00 (WAS 5074): 11/13 7:02 PM, 11/15 12:02 AM, 11/16 5:02 AM, 11/17 10:02 AM. The last scheduled pull before the gap was 11/13 (06:30 UTC); none ran again until someone clicked Pull now on the afternoon of 11/17, and then the 11/18 pull ran. So the API appears to stay unloaded after a recycle until someone opens the site, despite the settings. Root cause still unknown. An unverified idea: the warm-up request may not reach the app when the site has only a host-name binding.
- **The next recycle is the test.** About 29 hours after the 4:11 PM 11/18 start, so around 9 PM on 11/19. A `web.api_run` start at that time, with nobody signing in, means preload works on their server; a start only when someone signs in means it doesn't, and D-367's catch-up can't help, since it needs the API running.
- **Load:** the `usp_Load_FactAccount` pivot took 34 s CPU and 8.3M reads on 11/18; its plan (`cpu-01.sqlplan`) uses only the primary key on `stg_sh_objectproperties`. Expected: that run predates script 80. The 11/19 2:00 AM Load is the first with `IX_stg_sh_objectproperties_SafeFile`.
- **Memory, first 1.5.5 Pull now:** the worker's private memory went from 56 MB to 1,753 MB (3.6 GB on 1.5.4), with a jump from 545 to 1,347 MB within 5 s at 4:16:30 PM (21:16:30 UTC). The pull was still running when sampling stopped (their pulls take 5 to 8 minutes), so neither the peak nor D-371's release was seen.
- **"Import and Load job runs: none"** wasn't a tool bug: every install deleted and recreated the Agent job, and its history with it. The nightly failures from 11/14 to 11/17 survive only in the Application log (SQLSERVERAGENT). **D-375** fixes that for future upgrades: `Database/Manual/04` and `05` now update an existing job in place (history, run time and a disabled job kept; a WARNING for a disabled job). Tested on the dev instance with throwaway `BlueTrackTest_Local` jobs, since deleted.
- The `SafeAccessPolicyCheck.sql` they included is our shipped copy, without results: nothing new on D-356.

## 4. Open items

The backlog (`Planning_Backlog.md`) has the full list. In order:

1. **The customer's missed pulls.** On the morning of 11/20 (after the ~9 PM recycle and the 1:00 AM pull), ask for:
   - `Tools\Get-BlueTrackResourceUsage.ps1` with no `-SampleSeconds`, and its `-plans` folder (API starts across the recycle, the 11/19 and 11/20 pulls and Loads, the Load's plan with script 80's index);
   - `Get-WebBinding -Name BlueTrack` (the host-name binding idea in section 3);
   - the Application log's BlueTrack lines (source ".NET Runtime", D-374) since 11/18 4:14 PM, which include the pull outcomes and "Released memory".

   Their 1.5.5 install wiped the job's history (it predates D-375), so the Application log is the only record of the nights before it.
2. **The customer's worker memory** (backlog, D-353 to D-355, D-371, D-372): find which pull step allocates the ~800 MB jump. The step times are in `dbo.cyberark_direct_pull_step` (UTC); ask them to run, read-only, `SELECT s.StepOrder, s.StepName, s.StartedAt, s.CompletedAt, s.ItemsDone, s.ItemsTotal FROM dbo.cyberark_direct_pull_step s JOIN dbo.cyberark_direct_pull p ON p.PullKey = s.PullKey WHERE p.StartedAt >= '2026-11-18T21:14' ORDER BY s.PullKey, s.StepOrder;` and find the step that was running at 21:16:30 UTC. Then read that step's calls in `SelfHostedDirectPullService.cs` / `PvwaClient.cs` for anything still buffered whole. Also confirm from the log that memory was released after the pull, and the Load's duration with the new indexes.
3. **The customer's Safe access policy** (D-356) and **failed Import** (from #289): carried from the 2026-11-12 handoff; 1.5.5 includes the D-356 fix.
4. **Privilege Cloud user sources** (D-360): check what a real tenant reports and map any value other than `CyberArk`.
5. **Privilege Cloud Direct with PSM for Privilege Cloud** (backlog, "Requested, not started"): needs a Privilege Cloud tenant.
6. Then: the "Built, but never proven" items; the environment items (SMTP, SIEM, second PVWA, remote DC). With no SMTP on the dev site, the SelfHostedPullMissed email itself is unproven (the health check and the notification's detection are tested).

## 5. Conventions that are easy to get wrong

All are in `CLAUDE.md` or the docs it links; these bit recently. The lists in the archived handoffs still apply.

- **Ask, don't assume;** commit, push, PR, merge and deploy only when asked. Merge with `gh pr merge N --merge --delete-branch`.
- **Line endings differ by file:** Release Notes, the Decision Register, the backlogs, `Tools/README.md` and several `.vue` files are CRLF; others LF. Scripted edits must keep each file's endings.
- **Bash heredocs to Python** collapsed `\\` to `\` and mangled non-ASCII: write edit scripts to the scratchpad with the Write tool, run them by their Windows path, and use `chr(92)` / `\uXXXX`.
- **SQL benchmarks:** `COUNT(*)` over a join lets SQL Server drop the join; benchmark with `SELECT ... INTO`. A plan whose reads divided by rows equal the table's page count is a scan per row: look for a missing index.
- **The API's own logs:** Information lines reach the Application log only for the categories listed under `Logging:EventLog:LogLevel` (D-374); add a category there if an admin needs to see it.
- **`gh pr checks --watch`** can exit before the checks register; use `gh run watch` on the run.
- **Public repository:** no customer or lab data in tracked files; made-up fixtures only (test dates in 2031, machine names like `TEST-MISSED`).

## 6. How to work here (commands)

| Task | Command |
|---|---|
| API tests | `dotnet test App/Api.Tests` (one class: `--filter "FullyQualifiedName~Name"`) against `BlueTrackTest_Local`; after a new or changed script, rebuild it with `powershell -File Tools/Reset-BlueTrackLocalTestDb.ps1`. |
| Web / E2E | `npm run test` in `App/Web`; `npx playwright test` in `App/E2E` (not while CI runs). |
| Deploy to the dev site | From the main checkout on an up-to-date, clean `main`: `powershell -NoProfile -ExecutionPolicy Bypass -File Deploy/Install-BlueTrack.ps1 -ConfigFile Deploy/State/answers.BlueTrack.json`. |
| Resource usage | `powershell -File Tools/Get-BlueTrackResourceUsage.ps1 -SampleSeconds 300` (read-only; `Tools/README.md`). |
| Release | `Tools/New-BlueTrackRelease.ps1 -Version X.Y.Z -Push`, merge the PR after CI, then `-Version X.Y.Z -Tag -Push`. |

## 7. Where to look

- Rules and folder map: `CLAUDE.md`. Architecture: `Claude_Docs/Design_Architecture.md`.
- API starts (D-361): `Database/75_BlueTrack_ApiRunLog.sql`, `App/Api/Data/ApiRunRepository.cs`, `App/Api/HealthChecks/ApiRunRecorder.cs`, `DeploymentInfo.vue`; `Claude_Docs/Design_Admin-Deployment-Management.md`.
- Pull scheduler, missed pull and catch-up (D-362, D-363, D-367): `App/Api/CyberArkDirect/SelfHostedDirectRunner.cs`, `MissedPullDetector.cs`, `SelfHostedPullMissedCheck.cs`, `App/Api/HealthChecks/PullAndLoadHealthCheck.cs`, `DataSources.vue`; `Claude_Docs/Design_CyberArk-Direct-Integration.md`, `Design_Notifications.md`.
- Troubleshooting (D-364 to D-366, D-373): `Database/78_BlueTrack_ImportPullAgeReason.sql`; `User_Docs/Admin_OperationsGuide.md` ("A Nightly Pull Didn't Run"); `Tools/Get-BlueTrackResourceUsage.ps1`, `Tools/README.md`.
- Load and risk performance (D-368 to D-370): `Database/79_` to `81_`; `PerformanceIndexesTests.cs`; Lessons Learned (scan per row).
- Memory (D-371, D-372): `App/Api/Data/MemoryReleaser.cs`, `App/Api/CyberArkDirect/PvwaClient.cs`.
- Event log (D-374): `App/Api/appsettings.json`.
- Agent job scripts updated in place (D-375): `Database/Manual/04_BlueTrack_ScheduleImportLoadJob.sql`, `05_BlueTrack_ScheduleAuditLogPurgeJob.sql`; `Deploy/README.md` ("A note on the nightly Import+Load job").
- Earlier work (D-354 to D-360): `Archive_Reference_Handoff-2026-11-12.md`.
