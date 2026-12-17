# BlueTrack: Handoff, 2026-12-09

> **Stage: Reference (point-in-time snapshot).** Written on 2026-12-09 for whoever picks the project up next (a person or another Claude session). Supersedes `Archive_Reference_Handoff-2026-11-19.md` (1.5.5, D-361 to D-375), which, with the earlier `Archive_Reference_Handoff-*.md` files, stays the place for that history. Facts about the code live in the code and the other `Claude_Docs/` files; this note points at them.

## 1. Where things stand

- **Released: v1.5.5** (2026-11-18). Release numbers go up by 0.0.1 only.
- **`main`** is at `9febc03` (PR #317). **Unreleased:** D-375, D-376 and D-377 (Release Notes, Unreleased, has D-375 and D-376; D-377 changes only Development hosts).
- **CI:** green on `main`.
- **Dev site** runs `1.5.5-dev.4+7b1c43c` (`main` with D-376, before D-377; D-377 changes nothing on an installed site). Its scheduled pull has run every day since, up to 2026-12-09.
- **Decision register:** last **D-377**; next **D-378**. **Database scripts:** last `81`; next `82`. Manual scripts: last `10`.
- **No open branches or PRs** other than this handoff's.

## 2. What the 2026-12-01 to 12-03 sessions delivered

| PR | Piece | Decisions |
|---|---|---|
| #315 | Agent job scripts (`Database/Manual/04`, `05`) update an existing job in place, so an upgrade keeps its history, run time and disabled state; the 2026-11-19 handoff. | D-375 |
| #316 | **Staging one table at a time:** `SelfHostedStagingMapper.MapOneAtATime` yields each staging table and `SelfHostedDirectRepository.StageAsync` bulk-copies it before the next is built (a synthetic probe: 329 MB peak to 157 MB). Deployed to the dev site and checked with a Pull now (Staging 1.0 s; Import and Load succeeded; the Agent job's history kept, so D-375 works on a real install). | D-376 |
| #317 | **Test runs stay out of the Application log:** Program.cs removes the EventLog provider in Development, so the API test hosts, E2E's API and `dotnet run` don't write there; an installed site (Production) logs as before. `EventLogLoggingTests` guards it. | D-377 |

## 3. The customer's missed pulls: cause found, not yet confirmed there

Their logs are in `C:\Code\References\Misc Docs\12-1` and `12-3`, outside the repo; they name the server and users, so none of that goes into tracked files. Times are UTC unless marked.

- **The pattern (12-1 logs, `web.api_run` and the event logs):** every scheduled pull that ran found the API running; every one missed found it down. The API stops cleanly at each IIS recycle (WAS 5074 every 29 hours, ASP.NET Core Module 1033). IIS starts a new worker (the 5074s keep coming 29 hours apart while the API is down), but the API loads into it (ASP.NET Core Module 1032, a new `web.api_run` row) only when someone opens the site: the IIS log shows a browser's first `/BlueTrack/api/` request in the same second as the start.
- **Ruled out:** Application Initialization is installed, registered globally and enabled for `/BlueTrack` (their 12-3 screenshot); the pool is AlwaysRunning with no idle time-out and preload on. On the dev site, each of their other differences was tried and the API still restarted after a recycle: an HTTPS-only binding, preload on the root `/` application too, `loadUserProfile=false`, and ApplicationPoolIdentity. They run Windows Server 2022, the dev site 2019; not tested.
- **Reproduced on the dev site (2026-12-03):** with **Anonymous Authentication off** on `/BlueTrack`, or **Require SSL on**, a recycle leaves the API down, exactly as at the customer. Put back, it restarts within a second. The likely reason, not found in Microsoft's documentation: preload's warm-up request is anonymous and not over SSL, so either setting rejects it before it reaches the API. The installer turns Anonymous on (D-162) and never sets Require SSL, so if either is set there, someone changed it (a hardening policy, perhaps).
- **The 12-3 logs:** an admin recycle and a pool setting change both left the API down, so they reproduce it on demand. The recycle and `tasklist` commands were pasted as one line, so the worker check didn't run. The 12-03 06:00 pull was missed.
- **Also seen:** each API start there logs "Neither user profile nor HKLM registry available. Using an ephemeral key repository", so sign-in cookies stop working at every restart; the API doesn't configure Data Protection key storage and the installer doesn't set `loadUserProfile`.
- **Memory (1.5.5, before D-376):** each pull peaks at 1.6 to 2.3 GB private memory and is released to 65 to 960 MB (D-371 works). Staging takes 3 to 5 s; CPM activity about 3 minutes and account details up to 3.5. Step times can't show which step makes the peak.

## 4. Open items

The backlog (`Planning_Backlog.md`) has the full list. In order:

1. **Ask the customer** (not yet sent) to check, read-only, Anonymous Authentication and SSL Settings on the BlueTrack site and its `/BlueTrack` application: `appcmd list config "BlueTrack/BlueTrack" -section:system.webServer/security/authentication/anonymousAuthentication` and `-section:system.webServer/security/access` (looking for `enabled="false"`, or `sslFlags` containing `Ssl`). If Anonymous is off, turn it back on (BlueTrack still requires sign-in, D-162); if Require SSL is on, it can come off (the site has only an HTTPS binding) or, if policy insists, the keep-alive below covers it. Meanwhile the workaround is the pool's Regular Time Interval set to 0.
2. **The product fix, as D-378** (the user hasn't chosen yet; backlog, "The API not starting after an IIS recycle"): the resource tool and the installer's IIS step check both settings; a keep-alive scheduled task so a recycle can't leave the API down whatever the cause; the Operations Guide's "A Nightly Pull Didn't Run" covers both.
3. **Sign-ins lost at every restart** (section 3): decide how the API keeps its Data Protection keys (the installer sets `loadUserProfile=true`, or the API stores keys in a fixed folder or the database). Needs a D-n.
4. **The customer's worker memory** (backlog): a `-SampleSeconds 600` report on a build with D-376, covering a Pull now and the release after it. That needs a release (1.5.6) with D-375 to D-377.
5. **CPM activity "(302)" warnings** (backlog): routine at the customer, once on the dev site (account `49_5`, 2026-12-01; it didn't recur).
6. Carried from the 2026-11-19 handoff: the customer's Safe access policy (D-356) and failed Import; Privilege Cloud user sources (D-360); Privilege Cloud Direct with PSM; the "Built, but never proven" and environment items (SMTP, SIEM, second PVWA, remote DC).

## 5. Conventions that are easy to get wrong

All are in `CLAUDE.md` or the docs it links; these bit recently. The lists in the archived handoffs still apply.

- **Ask, don't assume;** commit, push, PR, merge and deploy only when asked. Merge with `gh pr merge N --merge --delete-branch`.
- **Changing the dev site's IIS settings to test something:** note each setting first and put it back; recycle and check `web.api_run` gets a new row. ApplicationPoolIdentity has no SQL login there, so the API fails to start and rapid-fail protection stops the pool: start it again after restoring the gMSA.
- **Reading the live Application log** with `Get-WinEvent` was refused by the permission classifier on 2026-12-02; exported `.evtx` files from the customer read fine with `Get-WinEvent -Path`.
- **Line endings differ by file:** Release Notes, the Decision Register, the backlogs and the handoffs are CRLF; others LF. Write edit scripts to the scratchpad with the Write tool and keep each file's endings.
- **`gh` can fail to reach api.github.com** mid-watch; check with `gh run list` before retrying anything.
- **Public repository:** no customer or lab data in tracked files; made-up fixtures only.

## 6. How to work here (commands)

| Task | Command |
|---|---|
| API tests | `dotnet test App/Api.Tests` (one class: `--filter "FullyQualifiedName~Name"`) against `BlueTrackTest_Local`; rebuild it with `powershell -File Tools/Reset-BlueTrackLocalTestDb.ps1` after a new or changed script. |
| Web / E2E | `npm run test` in `App/Web`; `npx playwright test` in `App/E2E` (not while CI runs). |
| Deploy to the dev site | From the main checkout on an up-to-date, clean `main`: `powershell -NoProfile -ExecutionPolicy Bypass -File Deploy/Install-BlueTrack.ps1 -ConfigFile Deploy/State/answers.BlueTrack.json`. |
| Resource usage | `powershell -File Tools/Get-BlueTrackResourceUsage.ps1 -SampleSeconds 300` (read-only; `Tools/README.md`). |
| Release | `Tools/New-BlueTrackRelease.ps1 -Version X.Y.Z -Push`, merge the PR after CI, then `-Version X.Y.Z -Tag -Push`. |

## 7. Where to look

- Rules and folder map: `CLAUDE.md`. Architecture: `Claude_Docs/Design_Architecture.md`.
- Staging one table at a time (D-376): `App/Api/CyberArkDirect/SelfHostedStagingMapper.cs`, `SelfHostedDirectRepository.cs`, `SelfHostedDirectPullService.cs`; `SelfHostedStagingMapperTests.cs`; `Claude_Docs/Design_CyberArk-Direct-Integration.md`.
- Event log in Development (D-377): `App/Api/Program.cs`; `App/Api.Tests/Contract/EventLogLoggingTests.cs`; Lessons Learned, 2026-12-01.
- Keeping the API loaded (D-332, D-366): `Deploy/Modules/BlueTrack.Iis.psm1` (preload, Anonymous with Windows auth, D-162), `Deploy/Modules/BlueTrack.Prereqs.psm1` (Web-AppInit), `Tools/Get-BlueTrackResourceUsage.ps1` ("API kept loaded"); `User_Docs/Admin_OperationsGuide.md` ("A Nightly Pull Didn't Run").
- API starts and the pull scheduler (D-361 to D-367): `web.api_run`, `dbo.cyberark_direct_pull_step`; `Archive_Reference_Handoff-2026-11-19.md`, section 7.
