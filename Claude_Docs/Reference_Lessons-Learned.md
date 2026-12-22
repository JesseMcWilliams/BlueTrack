# BlueTrack — Lessons Learned

A running log of things discovered during development that aren't obvious from reading the code/schema alone — kept so they don't have to be rediscovered later. Add to this as new lessons come up; don't let it go stale.

## 2026-08-27 — Self-Hosted staging tables don't fully mirror the CyberArk reference DDL (resolved same day — see D-55)

`01_BlueTrack_CoreSchema.sql`'s header comment states the `stg_sh_*` tables "mirror [`CyberArk_EVD_Self-Hosted_CreateDB.sql`]'s table shapes." A column-by-column comparison against `Reference/PrivilegedCloud/CyberArk_EVD_Self-Hosted_CreateDB.sql` on 2026-08-27 found that claim isn't fully true. Logged as **Q-27** in `Claude_Docs/Design_Decision-Register.md`; details here for whoever picks it up.

**By contrast, the Privilege Cloud side (`stg_pc_*`) was checked against the actual CSV export headers in `Reference/PrivilegedCloud/*.csv` and matches exactly, column-for-column, on every one of the six exports (Platforms, Users, Groups, Safes, Accounts, Entitlements) plus the Local Group Members export.** The gap is isolated to the Self-Hosted side.

### Missing columns on tables that do exist

| Staging table | Missing from reference | Likely relevance |
|---|---|---|
| `stg_sh_users` | `CAUFromHour`, `CAUToHour`, `CAULogRetentionPeriod` | Low — per-user access-hour restriction and log retention, not account lifecycle data |
| `stg_sh_owners` | `CAOViewAudit`, `CAOViewOwners`, `CAOUsePassword` | Worth checking — these are safe-owner *permission* flags, similar in kind to the permission columns already captured in `stg_pc_entitlements` for Privilege Cloud |
| `stg_sh_safes` | `CASVirusFree`, `CASTextOnly`, `CASAccessLocation`, `CASDelay`, `CASFromHour`, `CASToHour`, `CASShareOptions`, `CASDefaultAccessMarks`, `CASDefaultFileCompression`, `CASDefaultReadOnly`, `CASQuotaOwner`, `CASUseFileCategories` | Low — these read as legacy/deprecated CyberArk vault safe settings |
| `stg_sh_files` | `CAFLockDate`, `CAFLockBy`, `CAFLockByID`, `CAFAccessed`, `CAFNew`, `CAFRetrieved`, `CAFModified`, `CAFIsRequestNeeded` | Worth checking — `CAFAccessed`/`CAFRetrieved`/`CAFModified` track whether a password object has actually been touched, which could matter for reconciliation/progress state |
| `stg_sh_objectproperties` | A VaultID column (named `CACVaultID` in the reference — likely a naming quirk in CyberArk's own script, but the column itself is real) | Low for a single-vault deployment |

### Reference tables with no staging mirror at all

`CAEvents`, `CAITALog`, `CALog`, `CALocations`, `CAMasterPolicySettings` have no `stg_sh_*` counterpart. (`CATextCodes` is the exception — it *is* correctly represented, loaded verbatim as `dim_selfhosted_code`, and was checked value-for-value against the reference's `INSERT` statements.)

- `CALocations` likely doesn't need its own mirror — `dim_location` already exists as a shared dimension fed from other sources.
- `CAEvents`, `CAITALog`, and `CALog` are the vault's own internal audit/event logs. Whether these matter depends on whether Blueprint Progress Tracking ever needs vault-level audit data (as opposed to the new *application-level* audit log being designed in `Design_Audit-Logging.md`, which is a different thing entirely — that one logs actions taken in this web app, not actions taken in the CyberArk vault itself). Don't conflate the two when this comes up again.
- `CAMasterPolicySettings` holds password-policy configuration, not per-account data — plausibly out of scope, but not confirmed.

**Resolution (2026-08-27, same day, D-55):** went through every gap column-by-column instead of guessing. Added to the schema: `stg_sh_owners.CAOViewAudit`/`CAOViewOwners`/`CAOUsePassword`, and `stg_sh_files.CAFLockDate`/`CAFLockBy`/`CAFLockByID`/`CAFAccessed`/`CAFNew`/`CAFRetrieved`/`CAFModified`/`CAFIsRequestNeeded`. Confirmed as genuinely not needed (not added): `stg_sh_users`'s hour/retention fields, `stg_sh_safes`'s 12 legacy fields, `stg_sh_objectproperties`'s VaultID, and staging mirrors for `CAEvents`/`CAITALog`/`CALog`/`CALocations`/`CAMasterPolicySettings`. Lesson stands regardless: "looks irrelevant" isn't the same as "confirmed irrelevant" — this project's working agreement is to ask rather than assume on exactly this kind of call.

## 2026-09-04 — BULK INSERT's ROWTERMINATOR must match the file's actual line endings, especially under FORMAT = 'CSV' (fixed same day)

`EXEC usp_Import_PC_Platforms @FilePath = '...\Export_PlatformsList.csv';` failed with `Cannot obtain the required interface ("IID_IColumnsInfo") from OLE DB provider "BULK" for linked server "(null)".` — the same failure applied to all six `usp_Import_PC_*` procedures in `07_BlueTrack_SourceImport.sql`, not just Platforms, since they all share the same `BULK INSERT ... WITH (FORMAT = 'CSV', ...)` pattern.

**This error text is misleading** — it reads like a permissions or linked-server problem, and the stored procedure's own comments (correctly) warn that BULK INSERT needs the SQL Server *service account* to have file read access, which is the more common real-world cause of BULK INSERT failures in general. That wasn't it here, and it was confirmed directly rather than assumed: a plain `BULK INSERT` with no `FORMAT` option read the same file fine (all rows), which is what pointed away from file access entirely.

**Root cause, isolated by removing options one at a time:** `FORMAT = 'CSV'` alone (no `FIELDQUOTE`, no other options) reproduced the exact error. Every real Privilege Cloud export file (all seven, checked byte-for-byte) uses Windows-style CRLF line endings, but the `ROWTERMINATOR` was `'0x0a'` (LF only). Classic (non-CSV) BULK INSERT tolerates a row-terminator mismatch like this reasonably gracefully (usually just a stray trailing `\r` on the last field); the newer `FORMAT = 'CSV'` parser does not — it fails outright on every row, before any data is read, with this specific cryptic OLE DB interface error rather than a clear terminator-mismatch message.

**Fixed:** `ROWTERMINATOR` changed to `'0x0d0a'` in all seven occurrences in `07_BlueTrack_SourceImport.sql`, redeployed against the real `BlueTrack` database (`CREATE OR ALTER PROCEDURE` is safe to re-run — it only redefines procedure bodies, doesn't touch table data), and re-verified against the exact failing command (37 rows loaded). Also documented in `Database/Import_Load_Process_Guide.docx`'s Troubleshooting section, since this is exactly the kind of error a future operator would hit and not know where to start.

**General lesson:** when a `BULK INSERT`/OLE DB error mentions an interface name or a linked server that clearly isn't part of your actual setup, don't stop at the literal error text — isolate variables (try the plain/classic form first, add options back one at a time) rather than assuming the most commonly-cited cause (permissions) applies without checking.

## 2026-09-04 — nvm-managed Node.js is invisible to a Windows service running as a different account (fixed same day)

The self-hosted GitHub Actions runner (D-88) failed every `npm` step with `npm : The term 'npm' is not recognized...`, even though `npm`/`node` worked fine interactively on the same box. The runner service runs as its own dedicated domain account, `COMPANY\GitHub_Runner` (confirmed via `Get-WmiObject Win32_Service`), not as `COMPANY\Administrator` — a distinction that matters a lot more than it looks like it should.

**Root cause:** Node.js had been installed via `nvm-windows`, which manages `C:\Program Files\nodejs` as a **symlink** into the installing user's own profile (`C:\Users\Administrator\AppData\Roaming\nvm\v26.8.1`) rather than a real, standalone directory. Two compounding problems for any *other* account:

1. The symlink's own ACL only granted `Administrator`/`Administrators`/`SYSTEM` — `GitHub_Runner` had no traverse permission on it at all.
2. Even after fixing that ACL, `GitHub_Runner`'s own PATH contained the *literal, unexpanded* tokens `%NVM_HOME%` and `%NVM_SYMLINK%` (confirmed via a temporary diagnostic CI step dumping `$env:Path`) — even though both variables were correctly defined at the machine level. That account's Windows logon session had a stale cached environment that predated those variables ever being set, and neither a plain `Restart-Service` nor a full stop/kill-lingering-processes/start cycle refreshed it. This class of problem is documented elsewhere as typically requiring a full machine reboot to clear — not attempted here since it would have disrupted interactive work on the same box.

**Fixed without a reboot:** removed the `nvm-windows` symlink (via `cmd /c rmdir`, which deletes a directory symlink without recursing into and destroying its target — `Remove-Item` on a reparse point is riskier and should be avoided for exactly this reason) and installed Node.js system-wide via the official MSI installer (same version, v26.8.1) instead. The MSI creates a real directory with standard `Program Files` ACLs (`BUILTIN\Users`, `NT AUTHORITY\Authenticated Users` — visible to every account) and updates PATH with its own literal entries, sidestepping the whole account-specific-environment problem entirely.

**General lesson:** a self-hosted CI runner (or any service account) needs software installed in a way that's genuinely account-agnostic — system-wide, standard-location installers, not per-user version managers (nvm, pyenv, rbenv, etc.) whose whole design point is per-user, per-profile switching. If interactive `node`/`npm`/`python`/whatever works but a service account's identical-looking command fails with "not recognized," check whether the tool was installed via a version manager before assuming it's a permissions or PATH-syntax problem.

## 2026-09-04 — Two real frontend bugs, only reachable by a real browser, found while writing new Playwright coverage (fixed same day)

Writing `App/E2E/tests/account-progress-and-risk-exceptions.spec.js` (new Layer 4 coverage for the Account Progress edit form and the Risk Exception create/extend/revoke workflow) surfaced two genuine application bugs that the existing xUnit unit/integration/contract layers had no way to catch, since neither one is a server-side defect — both are client-side `fetch`/Vue behavior that only shows up when a real browser actually parses a real response and re-renders.

**Bug 1 — `AccountProgressDetail.vue`'s `load()` assumed any `response.ok` has a parseable JSON body.** `GetLockStatus`/`GetApplicationExceptions` return a genuinely empty `200 OK` body (not the literal text `"null"`/`"[]"`) when there's nothing to report — the same empty-body behavior already discovered and worked around server-side in `AccountProgressEditingTests.cs`'s xUnit tests months earlier, but never connected to the frontend code that also calls those same endpoints. `lockResponse.ok ? await lockResponse.json() : null` throws `Unexpected end of JSON input` on that empty body, since `.ok` is true but there's nothing for `.json()` to parse. Every real account with no active lock and no application-level exceptions hit this — meaning the read-only account detail page was broken for the common case, not an edge case. Fixed by reading `response.text()` first and only calling `JSON.parse()` on a non-empty string.

**Bug 2 — `RiskExceptionEdit.vue` never reloaded its data on the create-to-edit navigation.** `createException()` calls `router.push({ name: 'risk-exception-edit', params: { exceptionKey: created.exceptionKey } })` after a successful create. Vue Router reuses the same mounted component instance for this navigation (same route component, only the param changed) — so `onMounted`, which is where the edit-mode `fetch(...)` lived, never fires again. `isEditMode` (a computed off the now-updated prop) flips to `true`, but `detail` stays `null`, so the template's `v-else-if="isEditMode && detail"` branch fails and the page silently falls back to re-rendering the create form — with no error shown, just the wrong view. Fixed by extracting the fetch into a `loadDetail()` function called from both `onMounted` and a `watch(() => props.exceptionKey, ...)`.

**General lesson:** contract tests (`WebApplicationFactory` + `HttpClient`) verify what the *server* returns; they say nothing about whether the *client* code correctly handles that exact response shape, or correctly reacts to a same-component route transition. Both bugs were invisible to 164 passing xUnit tests and only surfaced once Playwright exercised the actual compiled Vue app in a real Chromium instance end to end. Reinforces the existing Design_Testing-Strategy.md rationale for keeping a real E2E layer rather than treating contract tests as sufficient coverage of "does the feature work."

## 2026-09-04 — xUnit's default cross-class parallelism raced two contract test classes over the same synthetic account (fixed same day)

While adding a new `AdminControllersFunctionalTests` test that locks and updates `TestAccount04`, an unrelated, pre-existing test (`AccountProgressEditingTests.Update_RiskAcceptedWithoutExceptionKey_ReturnsBadRequest`, which locks and updates `TestAccount03`) started intermittently failing with a `409 Conflict` instead of its expected `400 BadRequest`. Confirmed directly, not assumed: running that one test class alone (`--filter FullyQualifiedName~AccountProgressEditingTests`) passed reliably every time; running the full suite together failed intermittently.

**Root cause:** every xUnit test class is its own collection by default, and xUnit runs different collections in parallel. This whole test project's Contract and Integration tests all hit one real, shared `BlueTrackTest` database — the same handful of synthetic accounts (`TestAccount01`-`04`), the same lock table, and singleton config rows (`web.app_config`) are mutated by many different test classes. `RiskExceptionsWorkflowTests` and `AccountProgressEditingTests` both exercise `TestAccount03` already; adding more concurrent load elsewhere was enough to expose a race that was already latent in the suite's design, not introduced by the new test.

**Fixed:** added `App/Api.Tests/AssemblyInfo.cs` with `[assembly: CollectionBehavior(DisableTestParallelization = true)]`. Verified with three consecutive full-suite runs (206/206 passing each time) after the change, versus intermittent failures before it. The whole suite still runs in about 2 seconds serialized, so this costs nothing in practice.

**General lesson:** a real-database integration/contract test suite that shares mutable fixtures (accounts, locks, singleton config rows) across test classes is not safe to run with xUnit's default parallelism, regardless of how careful any individual test is about its own cleanup — the collision happens *between* classes, not within one. If a test fails only when run as part of the full suite (not in isolation), suspect cross-class parallelism over shared state before assuming a logic bug in the failing test itself.

## 2026-09-04 — The E2E suite outgrew Playwright's default worker count on this shared dev host (mitigated, not fully eliminated)

Adding `App/E2E/tests/admin-pages.spec.js` and `reports-pages.spec.js` (17 new tests, covering the 8 Admin sub-pages and 3 Reports sub-pages -- see below) grew the whole Playwright suite from 8 to 25 tests. With Playwright's default worker count (CPU-count-based, 6+ on this box) and `fullyParallel: true`, a full run repeatedly collapsed partway through: a contiguous block of otherwise-unrelated tests all failed with a 30-second timeout on nothing more than the dev sign-in `GET` -- confirmed directly (not assumed) by re-running the exact same tests individually and in smaller batches, where they passed cleanly every time. That pattern -- an arbitrary contiguous stretch of unrelated tests failing at the very first network call, recovering on its own a few tests later -- is a resource-starvation signature, not a logic bug in any specific test.

**Mitigated:** capped `workers: 2` in `playwright.config.js`. Two consecutive full 25-test runs at that cap passed cleanly (12.5s each). This isn't a complete fix, though: a later run (still at `workers: 2`, `retries: 2` matching CI's own config) had 2 tests recover on retry (confirming the stall is transient) but 2 more fail all 3 attempts, meaning a stall can occasionally outlast even CI's retry budget. Root cause not fully pinned down, but worth recording as a plausible contributing factor: this same host also runs a real IIS site, `PasswordVaultWebAccessPool` (the actual CyberArk PVWA vault -- this project's own "Self-Hosted is on this host"), observed at ~1.1GB memory with real accumulated CPU time during a test run. A real vault's own background activity competing for CPU/disk/SQL Server with this project's own API + database + browser sessions is a very plausible explanation for occasional multi-second stalls that have nothing to do with test correctness -- not confirmed by directly correlating a PVWA CPU spike to a specific failure timestamp, so treat as a lead, not a proven diagnosis.

**General lesson:** on a shared host that also runs other real, heavier services (here, an actual CyberArk vault, not just "another interactive session" as previously noted in the nvm/CI lesson above), a growing E2E suite's default parallelism can silently stop being safe well before the test count seems large. If a CI/local E2E run shows a contiguous block of unrelated tests failing at their very first action, suspect host-level resource contention over a logic bug -- verify by re-running the same tests in isolation or at lower concurrency before spending time debugging test code that isn't broken. `retries` (already set for CI) absorbs the common case but isn't a complete guarantee against a long enough stall.

## 2026-09-04 — Node 26's experimental global `localStorage` silently shadows happy-dom's own implementation in Vitest (fixed same day)

Writing a Vitest unit test for a new `theme.js` Pinia store (Design_Accessibility-And-Theming.md, D-93) that calls `localStorage.getItem`/`setItem` failed every test with `Cannot read properties of undefined (reading 'clear')` on a plain `localStorage.clear()` in the test's own `beforeEach` — despite `vitest.config.js` already correctly setting `environment: 'happy-dom'` (confirmed by reading the config directly, and by explicitly passing `--environment happy-dom` on the command line too, which changed nothing).

**Root cause, found by probing the actual globals inside a running test**: `typeof localStorage`, `typeof window.localStorage`, and `typeof globalThis.localStorage` were all `"undefined"` — but the test run's console also printed `ExperimentalWarning: localStorage is not available because --localstorage-file was not provided`. That warning is from **Node.js itself** (v26 ships an experimental built-in `localStorage` global, opt-in via a CLI flag) — Node has already claimed the `localStorage` name at the global-object level before happy-dom's own `window.localStorage` implementation gets a chance to populate it, so the environment silently ends up with neither a working Node implementation (no flag passed) nor happy-dom's.

**Fixed:** don't rely on the test environment's `localStorage` at all — stub it explicitly with `vi.stubGlobal('localStorage', ...)` (a plain `Map`-backed fake implementing `getItem`/`setItem`/`removeItem`/`clear`) in the test's own `beforeEach`, cleaned up via `vi.unstubAllGlobals()` in `afterEach`. This sidesteps the Node-vs-happy-dom collision entirely rather than trying to fix it at the environment-config level.

**General lesson:** as Node.js keeps adding more experimental Web-platform globals (`localStorage` here; `fetch`, `structuredClone`, etc. arrived the same way in earlier versions), a test environment package like happy-dom/jsdom can silently lose a collision against Node's own global of the same name, especially on a very new Node version like this project's v26. If a DOM-environment global is unexpectedly `undefined` in a Vitest test despite the environment being configured correctly, check the console for a Node `ExperimentalWarning` about that exact global before assuming the test environment package itself is broken or misconfigured.

## 2026-09-04 — Adding a permission to an existing role doesn't reach an already-cached test identity until its rights are reloaded

Adding `ViewDeploymentInfo` to the bootstrap Admin role in `BlueTrackTest` (Database/25, D-96 Part 3) and gating the new `/api/admin/deployment` endpoint with it, `AdminControllersPermissionTests.GatedGetEndpoint_AsAdmin_Succeeds("/api/admin/deployment")` failed with 403 for `TestUser.Admin` even though a direct SQL query confirmed the `web.role_permission` row existed correctly.

**Root cause:** `UserRightsCache` (D-13/D-82) caches a resolved `UserRights` per identity in `web.distributed_cache`, keyed only by `rights:{providerKey}:{externalIdentifier}` — not scoped to a test run or invalidated by schema/data changes. `TestUser.Admin`'s rights had already been cached (with the sliding expiration tied to the idle-timeout config, so well over an hour) by earlier test runs in this same session, from before the new permission existed — so the cached entry was stale and simply didn't include it yet.

**Fixed:** ran the existing `AdminUsersReloadRights_AsAdmin_KnownUser_Succeeds` test once (it calls the real self-service Reload Rights endpoint for the calling identity), which invalidated the stale cache entry; the deployment-endpoint test then passed cleanly on the next run. A direct `DELETE FROM web.distributed_cache` would work too but is a destructive-looking raw SQL statement blocked by this environment's own safety classifier — the app's own Reload Rights endpoint is the legitimate, in-app way to force this anyway.

**General lesson:** after adding a new permission to a role that a test (or real) identity already held before the change, its cached rights won't reflect that until Reload Rights runs (self-service or admin-triggered) or the sliding-expiration window lapses. If a newly-permission-gated endpoint returns 403 for an identity that a direct SQL check confirms *should* have the permission, check `web.distributed_cache` staleness before assuming the grant itself is wrong.

## 2026-09-05 — A leftover `dotnet run` webServer process locks the build output, causing widespread E2E failures that look like the usual resource-contention flakiness

While building `Dashboard.vue`/`Login.vue` (D-99/D-100), a full Playwright run produced 25 failures — far more than the usual handful — all with the same "first `signInAs` request times out" signature already documented above (E2E suite worker-count entry), but at a scale that made it look like a genuinely broken build rather than ordinary contention.

**Root cause:** Playwright's `playwright.config.js` reuses an already-running API process on port 7033 (`reuseExistingServer: !process.env.CI`) rather than always rebuilding. An earlier `BlueTrack.Api.exe` process (started for a prior test run) was still alive and holding an OS-level file lock on `bin\Debug\net10.0\BlueTrack.Api.exe`. When a later run's `dotnet build`/`dotnet run` tried to overwrite that file, the copy step failed outright (`MSB3027: ... Exceeded retry count of 10 ... The file is locked by: "BlueTrack.Api (<pid>)"`) — confirmed directly by running `dotnet build` by hand and reading the actual MSBuild error, not guessed. Depending on timing, this either fails the whole webServer startup cleanly, or lets requests reach a half-updated/inconsistent process, which is what produced the unusually large contiguous block of request timeouts.

**Fixed:** killed the stale `BlueTrack.Api.exe` process directly (`Stop-Process -Id <pid> -Force`), then `dotnet build` succeeded and the previously-failing tests passed on the next run.

**General lesson:** when an E2E run's failure count is much larger than the handful this project's known contention pattern usually produces, check for a leftover locked-binary situation before assuming it's just "the usual flakiness" — `dotnet build` by hand (not through Playwright) surfaces the real MSB3027 file-lock error immediately and names the exact PID holding the lock, which `npx playwright test`'s own error ("Process from config.webServer was not able to start. Exit code: 1") does not.

## 2026-09-09 — Vite's proxy agent (`maxSockets: 1`, a deliberate fix for a different Negotiate-auth bug) gets its one pinned socket wedged, mimicking the usual resource-contention flakiness signature

While tracking down a batch of E2E failures that looked like the already-documented "contiguous block fails at the first `signInAs` request" contention pattern (D-118's LDAP/DPAPI/test-coverage work), the usual explanations didn't hold up under direct testing: the box had been fully quiesced (zero other `dotnet`/`node` processes), and re-running the exact same failing tests individually — the established verification step for this pattern — still failed identically and deterministically, not intermittently as contention would predict.

**Root cause, confirmed directly rather than assumed:** `curl` to the API's own port (`https://localhost:7033/...`) and to Vite's own root (`http://localhost:4173/`) both returned instantly; `curl` to anything proxied through Vite (`http://localhost:4173/api/...`) hung until timeout. `App/Web/vite.config.js`'s own proxy agent (`new https.Agent({ keepAlive: true, maxSockets: 1 })`, shared by both `server.proxy` and `preview.proxy`) is a real, deliberate fix for a genuine Negotiate-auth bug (documented in that file) — but pinning to exactly one socket means that once that one socket gets into a bad state (observed after as few as 5 and as many as several dozen proxied requests within one Vite process's lifetime — no fixed threshold found), *every* subsequent proxied request hangs indefinitely, including the trivial dev sign-in `GET`, while the API and Vite's own non-proxied routes stay perfectly healthy. Confirmed the mechanism precisely by restarting only the `node` process (leaving the already-running API alone) and watching the exact same previously-hanging request succeed in milliseconds.

**Fixed (for local runs):** restart just the Vite/`node` process (`Get-Process -Name node | Stop-Process -Force`, then relaunch `npm run preview -- --port 4173`) whenever this signature appears, before concluding there's a real app bug — the API does not need restarting. This is a workaround, not a permanent fix: the socket can wedge again after enough further proxied requests, so a very long single Playwright invocation may need this more than once.

**A second, real lesson from the same investigation:** don't assume every failure with this general shape shares one root cause. Two tests in this same batch (`account-progress-and-risk-exceptions.spec.js`'s save-flow test, `permission-boundaries.spec.js`'s two MyProfile tests) had the *same surface symptom* in a full-suite run but were actually stale, pre-existing tests broken by real, unrelated application changes from earlier the same session (D-114 moved `AccountProgressDetail.vue`'s post-save behavior from "stay on page" to "navigate to the list," and moved `MyProfile.vue`'s permissions from a `<dl>` to a `<table>`) — genuine bugs in the tests themselves, not the proxy. Isolating each failure and checking whether it reproduces cleanly right after a fresh Vite restart is what separated the two categories.

**General lesson:** when a wedged/hung proxied request is suspected, verify with a plain `curl` comparison (direct-to-API vs. through-the-proxy) before spending time on either "it's just contention" or "it's a real app bug" — the pattern is otherwise easy to misdiagnose either way, and it can also manifest as a *misleading success* (a request completing under a stale/wrong identity) rather than only an outright hang, which reads like a permissions bug if you're not looking for it.

## 2026-10-05 — Three installer bugs that only showed up on a real server or a real dry run (fixed same day, D-168)

- **`-WhatIf` didn't reach script modules.** Running `.\Install-BlueTrack.ps1 -WhatIf` from a prompt sets `$WhatIfPreference` in the script's scope only. Script modules resolve preference variables from their own scope and the global one, so every `BlueTrack.*.psm1` function acted for real: a "preview" published the API, ran `npm ci`, and ran the Migrator. A test run as `powershell -File script.ps1 -WhatIf` does *not* show the bug (that runs the script at global scope), so test with `& .\script.ps1 -WhatIf`. Fix: `$PSDefaultParameterValues['*-BlueTrack*:WhatIf'] = $true` when `$WhatIfPreference` is set. Not `'*:WhatIf'`: `ForEach-Object` rejects `-WhatIf` with a scriptblock.
- **`https://dot.net/v1/dotnet-hosting-win.exe` isn't an installer.** It redirects to the dotnet.microsoft.com home page, so the download was HTML and Windows refused to run it ("not a valid application for this OS platform"). Resolve download links from `release-metadata/<channel>/releases.json` instead, and check the hash and Authenticode signature before running anything.
- **`dotnet run --no-build` runs whatever was built last.** The installer ran `App/Migrator` with `--no-build` and never built it. On a reused checkout that ran a stale build that predated script 41's exclusion, so the Migrator tried to apply 41 (it failed on its sqlcmd-only `:on error exit` line). On a fresh copy there's no build at all. Let `dotnet run` build.

## 2026-10-07 — A deployed site's smoke test: a 401 that cleared itself, then a 500 from a missing SQL login (D-170, D-171)

- **SQL Server's "Login failed for user" can name the wrong account; trust the event's SID.** With SQL Server on the same machine as IIS, an `ApplicationPoolIdentity` App Pool connects as `IIS APPPOOL\<pool>`, but event 18456's message says `Login failed for user 'DOMAIN\HOSTNAME$'` (`Could not find a login matching the name provided`). Granting the named computer account changes nothing, because SQL Server matches Windows logins by SID. The event's own `UserId` (SID) is the real account: `$_.UserId.Translate([System.Security.Principal.NTAccount])`. Confirmed on two hosts: DCACYBSQL01 (Server 2022) and this dev host (Server 2019, SQL Server 17.0), whose log has 22 such events from the D-164 work on 2026-09-23/24. D-164 concluded from this that `ApplicationPoolIdentity` was unreliable, and D-170 shipped the same mistake (granting `DOMAIN\HOSTNAME$`); D-171 corrected both. With SQL Server on another machine the computer account is the right one (untested here).
- **`401.1` with `0x8009030e` (`SEC_E_NO_CREDENTIALS`) cleared after `klist purge`.** The App Pool used `ApplicationPoolIdentity`, kernel-mode auth was on, `useAppPoolCredentials` off, no `HTTP/` SPN anywhere (the computer's `HOST/` SPNs cover it), and the account wasn't in Protected Users. After `klist purge` the same request authenticated. A stale Kerberos ticket is the likely cause, but it wasn't confirmed; try `klist purge` first next time.
- **A 401, a 403 and a 500 have three different causes.** The smoke test used to print one certificate/permission message for every failure, which pointed away from the real (SQL login) problem. It now explains each status.

## 2026-10-07 — Browser sign-in failed only through the rewritten `/api/...` path; an edit lock that never expired (D-172 to D-175)

- **After IIS changes, browser sign-in through the rewritten `/api/...` path can loop until a full `iisreset`.** On DCACYBSQL01 every browser sign-in through `/api/...` failed (`401.1`, `sc-win32-status` 85, from the server and two remote machines), while `/BlueTrack/api/me` signed in with the same typed credentials and the smoke test (which then called only `/BlueTrack/...`) passed. Turning on Windows auth at the site root appeared to fix it (D-172), but the loop returned after a redeploy with that still on, and a full `iisreset` cleared it (D-175). An app pool recycle wasn't enough, and neither was an `iisreset` taken mid-deploy. On this dev host the rewritten path signed in with the root setting on or off; the only failures were on the first request right after an IIS config change. Lessons: when a change "fixes" something, check it survives a restart before recording it as the cause; and test the path the browser actually uses (the smoke test now does).
- **A running in-process ASP.NET Core app locks its DLL.** Publishing over it fails with `MSB3021 ... being used by another process`. Drop `app_offline.htm` into the app folder first (the ASP.NET Core Module stops that one app and releases its files), then remove it; `Build.Api` does this now (D-175).
- **A timeout enforced only on the write path never fires if the UI reads first.** Stale edit locks were deleted only inside the acquire call, but the edit page asked for status first and only acquired when it saw no lock, so an abandoned lock never expired (D-174). Apply an expiry rule in the read that drives the UI, not only in the write it gates. Found because a CI run left a lock in the shared `BlueTrackTest` database, which then failed two Playwright tests locally.
- **A cached "not signed in" never re-checks itself.** After Windows sign-in finished, the SPA stayed on `/login`: the rights store had cached the guard's 401 and nothing asked `/api/me` again. `Login.vue` now does (D-173).

## 2026-10-09 — An integration test passed locally and failed on CI's fresh database (D-181)

**What happened:** `DataFeedRepositoryTests` looked up `TestUser.Admin` with `TestUsers.GetUserKeyAsync`. That `app_user` row is created only when a contract test signs in as `TestUser.Admin`, so it existed on this host's long-lived `BlueTrackTest` but not on CI's freshly rebuilt one, where the integration tests ran first. PR #70 was then merged without checking that CI had failed.

**Lesson:** integration tests use the seeded users `IntegrationTestUser1`/`IntegrationTestUser2` (`Database/Test/02_...`), never `TestUser.*`. And check `gh pr checks` before merging a PR: a local pass doesn't prove a pass on a fresh database.

## 2026-10-09 — The /api/... login loop came back after a redeploy; iisreset didn't clear it, a site configuration change did

**What happened:** after a redeploy on this dev host, the smoke test showed the D-172/D-175 pattern: `/BlueTrack/api/admin/deployment` signed in (200) but `/api/admin/deployment`, the browser's path through the site-root rewrite, ended in `401.1` with Win32 status `85`, also from remote machines. A full `iisreset` didn't clear it, nor did `klist purge`; the Security log had no failed logons (Windows accepted the credentials). Enabling Failed Request Tracing on the site made it work at once.

**Likely explanation (not confirmed):** `iisreset` restarts W3SVC and WAS but not HTTP.sys, which holds the kernel-mode authentication settings for the site's URLs; a change to the site in `applicationHost.config` makes IIS push them again. That would also explain D-175's "one `iisreset` after the deploy fixed it" on DCACYBSQL01 being inconsistent.

**Lesson:** for this loop, if `iisreset` doesn't fix it, a configuration change on the site (enabling and disabling Failed Request Tracing worked here) is the next thing to try, before deeper digging. Win32 `85` with `401.1` is the signature seen this time. The installer now stops and starts the site after every deploy (`Iis.SiteRestart`, D-188); by hand: `Stop-Website BlueTrack; Start-Website BlueTrack`.
**Update 2026-10-10 (D-196):** the loop came back on DCACYBSQL01 after a deploy that ran `Iis.SiteRestart`, so the restart theory is wrong, and turning kernel-mode auth off broke both paths. The rewrite from `/api/...` at the site root into the `/BlueTrack` application was the common factor in every occurrence, so it was removed: the SPA calls `/BlueTrack/api/...` directly. Confirmed fixed on DCACYBSQL01 the same day. **Lesson:** don't put a URL Rewrite that crosses into another IIS application in front of Windows authentication; when a sign-in loop only clears on some days, suspect the design, not stale state.

## 2026-10-09 — "Okta (SAML) is missing required fields" with every field filled in

**What happened:** the Deployment page's health check said the SAML provider was missing required fields, but they were all filled in. The settings JSON held every setting twice: camelCase (`spEntityId`, entered on the Identity Providers page) and PascalCase (`SpEntityId`, empty, from `12_BlueTrack_OidcSamlProviderSeed.sql`). The page merged the stored JSON into its fields with a plain object spread, so the first save kept both; the API reads names regardless of case with the last copy winning, so it read the empty seed copies. SAML sign-in reads the settings the same way.

**Fixed:** the page now matches stored names regardless of case, preferring a filled-in value (`App/Web/src/utils/providerSettings.js`); script 12 seeds camelCase; script 49 cleans existing rows.

**Lesson:** when JSON is read case-insensitively, every writer must use one spelling. Check stored settings for duplicate names (`SELECT [key] FROM OPENJSON(...)`) before assuming a value is really missing.

## 2026-10-13 — Two test failures that came from other tests, not from the code under test (fixed same day, D-217)

**What happened:** (1) After the break-glass section (D-216) was added to the Identity Providers list page, the provider E2E tests sometimes saved an empty new provider: `getByLabel('Display Name:')` is case-insensitive, so when the fill ran before navigation to `/new` finished, it went into the list page's break-glass "Display name:" field. (2) API tests on `DevFakeAuthEnabledTooLong` failed with its target role set to 1: the Notifications E2E test changed the role twice without waiting, so the "clear" PUT could reach the server before the "assign" PUT, and CI's E2E run left the role set in the shared `BlueTrackTest`.

**Fixed:** the provider tests wait for the "New Provider" heading before filling; the Notifications test waits for each target-role PUT (`page.waitForResponse`).

**Lesson:** after a navigation, wait for something only the new page has before filling by label; labels repeat across pages. A UI test that changes shared data and then undoes it must wait for each save, or it leaks state into whatever runs next on the same database.

## 2026-12-22 — A test that failed only on CI: Dapper's DateTime is SQL datetime, which rounded a run's start past its first accounts (fixed same day)

**What happened:** `AdAccountDiscoveryMultiDomainTests.UsersUnderAnIncludeScope...` failed once on CI after a merge (the email listed 1 new account of 4) and passed on the rerun and locally. `DiscoveredAccountRepository.GetFirstSeenByOuAsync` bounds `DiscoveredDate` (datetime2) by the run's `StartedAt` and `FinishedAt`, passed as C# `DateTime`. Dapper sends a `DateTime` as SQL **datetime** (1/300 s), so the start rounded up to as much as 3.3 ms later; the test's faked run takes a few milliseconds, so on a fast run most accounts were first seen inside that gap. The same could drop a real account seen in a run's first milliseconds from the D-385 email.

**Fixed:** the two times go as `DbType.DateTime2`; `DiscoveredAccountFirstSeenWindowTests` fails without it on every run (an account 1.1 ms after the start).

**Lesson:** when SQL compares a `DateTime` parameter with a datetime2 column at sub-second closeness (a run's window, an equality), add it with `DbType.DateTime2` (`DynamicParameters`, or `AccessGroupRepository`'s `WithDateTime2`, D-387). Day or minute cutoffs don't need it. A test that fails only on the faster machine is often timing at that scale.

## 2026-12-22 — Notification tests failed only on a local database that had been used before (fixed same day)

**What happened:** after a full API run and an E2E run on `BlueTrackTest_Local`, two `MoreNotificationsTests` failed: a second "waiting for approval" email, and a policy email sent at once although the test failed the first send. The Risk Exception event types email every unsent `risk_exception` audit event of the last 24 hours, so events left by other tests and E2E runs were emailed too (and the class deletes its own notification log on dispose, so they count as unsent again each run); `FakeSender.FailNext` failed whichever email came first, which was one of those. CI rebuilds its database each run, so it never showed there. The same database also gave KPI Summary a Breakdown, whose second **Export CSV** broke a strict E2E locator.

**Fixed:** the assertions take only the test's own emails (its exception's text), and `FakeSender.FailNextContaining` fails only the email about the test's own record (also used by `NotificationChecksTests`' failed-send test); the E2E locator takes the first button.

**Lesson:** a test on the shared database asserts on what it made (filter by its own marker), never on a count of everything, and a simulated failure targets its own item. Before a fix is called flaky, run the suite twice without rebuilding the database.

## Process notes

- **Check the Decision Register first.** `Claude_Docs/Design_Decision-Register.md` is the index of every design decision made so far, resolved and open. Don't re-derive or re-litigate something it already answers.
- **This project's schemas are hand-verified against real exports, not assumed.** The existing `stg_pc_*` tables and their inline comments (e.g. the `stg_pc_groupmembers` note about ~2% of rows being built-in system users) reflect careful comparison against actual sample data — the Self-Hosted gap above shows what happens when that same rigor hasn't yet been applied to a source. Treat "matches the source" as something to verify, not assume, whenever a new export or reference schema shows up.
- **Ask before assuming, especially on this project.** PAM/security engagements make wrong assumptions costly (wrong schema shape, wrong auth behavior, wrong scope). When a design decision or schema question comes up without a clear answer already on record, surface it as a question rather than picking a plausible-sounding default.
- **Governed data gets a dimension table, not free text or an ad hoc field** — reinforced repeatedly across this project's design docs (see `Design_Interface-Extensibility.md`'s D-08, and `dim_selfhosted_code`/`dim_account_type`/`dim_source_of_record` as existing examples).

## Tooling note

- **Piped native output is decoded with the console's code page (2026-10-09):** in Windows PowerShell, `& npm run build | Out-Host` decodes npm's UTF-8 output with `[Console]::OutputEncoding` (IBM437 on a default server), so Vite's check mark showed as `Γ£ô` during install. Set `[Console]::OutputEncoding` to UTF-8 around the call and restore it in `finally` (`Invoke-BlueTrackWebBuild`). Keep `.psm1` files ASCII: 5.1 reads a file without a BOM as ANSI.

- **A help line starting with `.` silently discards the whole comment-based help (2026-10-09):** PowerShell reads any line in a `<# ... #>` help block that begins with `.word` as a help keyword; an unknown one (a wrapped line starting `.bak file, ...`) makes it ignore the block, so `Get-Help` shows only the syntax and PSScriptAnalyzer reports `PSProvideCommentHelp` although help is there. Don't wrap a line so it starts with a period.

- **An E2E test that opens an account as an editor holds its edit lock (2026-10-09):** the detail page takes the lock on load, and closing the page doesn't release it. A later test (or a re-run within `LockTimeoutMinutes`) then finds that account "being edited" and bulk edits skip it. Release it in the test's cleanup: `page.request.delete('/api/account-progress/<key>/lock')`.

- **`sqlcmd` needs `-I` for these scripts (2026-10-09):** without it, `sqlcmd` runs with `QUOTED_IDENTIFIER OFF`, and a procedure created that way fails at run time on any table with a computed column or filtered index (e.g. `web.account_risk_score`): "MERGE failed because the following SET options have incorrect settings: 'QUOTED_IDENTIFIER'". The Migrator always has it on. When applying a script by hand, use `sqlcmd -I`.

- **Bash tool and backslashes (2026-10-08 to 2026-10-09, many times):** backslashes passed through Bash (heredocs, `sed`, inline Python) are collapsed or stripped, e.g. `"\r\n"` became a real line break and `\d` became `d`; long heredocs full of quotes sometimes failed to parse at all. Use the Edit/Write tools for text containing `\`, or write a Python script to a file with Write and run it.
- **After merging a PR**, update `main` with `git fetch origin main:main` rather than switching branches when `.claude/` tracking differs between commits; switching once left `.claude` "delete pending" until the session restarted.

- **Updated 2026-09-03: a Python interpreter is now available in this environment** (`python`, not `python3` — 3.13), with `pip` working and able to reach the internet (`pip install python-docx` succeeded). `pandoc` is still absent. This means `.docx` files can now be edited properly, not just read: `python-docx` for straightforward paragraph/heading edits, or direct `zipfile` + regex/XML surgery on `word/document.xml` for anything `python-docx`'s stricter package validation chokes on (see the next bullet). Before this, `.docx` reading relied on the cruder `unzip` + `sed` tag-stripping approach described below — still fine for a one-off read, but editing now has a real tool.
- `Development_Host_Setup_Guide.docx` had a pre-existing, unrelated corruption discovered 2026-09-03 while adding a new prerequisite bullet to it: `word/_rels/document.xml.rels` had an orphaned image relationship (`rId7`) pointing at a `word/media/*.png` file that doesn't exist anywhere in the archive, and isn't referenced anywhere in `word/document.xml` either (confirmed by searching) — likely leftover from a screenshot pasted and later deleted in whatever tool originally produced this file. `python-docx`'s `Document()` fails outright on this (`KeyError` trying to resolve every relationship eagerly, not just referenced ones), so this had to be fixed (the orphaned `<Relationship>` element removed) before `python-docx` could open the file at all. Fixed in place; watch for the same class of issue in `Installation_Guide.docx` if that one ever needs editing too — it hasn't been checked.
- This dev environment has no `pandoc`, which matters if `.docx` files ever need converting to another format (as happened when the Design Documents were converted to Markdown on 2026-08-27, before Python was available). A `.docx` is a zip archive — `unzip` is available and can extract `word/document.xml`, which can then be stripped of tags with `sed` (replace `</w:tc>` with a tab, `</w:tr>`/`</w:p>` with newlines, then strip remaining tags) to get readable text with table structure preserved well enough to reconstruct as Markdown. With Python now available, the same job can be done more reliably with `python-docx` instead.
- `Reference/PrivilegedCloud/CyberArk_EVD_Self-Hosted_CreateDB.sql` is UTF-16-encoded (a SQL Server Management Studio export default) — it reads as space-separated characters if opened as plain ASCII/UTF-8; account for that before assuming a read tool is showing garbage.
- SSMS expects CRLF line endings for `.sql` files and will warn about mixed/non-CRLF endings; files written by this dev environment's editing tools default to LF. When checking or converting line endings in this environment's Bash, `grep -c $'\r'` and `awk '/\r$/'` are unreliable here — they silently normalize `\r` away on read and report false negatives even after a real conversion. Use `file <path>` (reports "with CRLF line terminators" when correct) or `od -c` for a trustworthy check. `unix2dos`/`dos2unix` are available in this environment for the actual conversion.
- **Resolved 2026-09-03:** the CyberArk CP prerequisite (`BlueTrack.Api.csproj` references `NetStandardPasswordSDK.dll` from a local CP install) is now documented in `Development_Host_Setup_Guide.docx`'s Prerequisites list, including how to override the install path via `App/Api/BlueTrack.Api.csproj.user` (git-ignored, a template already exists there) instead of editing the tracked `.csproj`.

## 2026-10-10 -- A one-element array from `if` isn't an array when splatted to a native command

**What happened:** `$trustArgs = if ($trust) { @('-C') } else { @() }` then `& sqlcmd ... @trustArgs ...` failed with `Sqlcmd: ' ': Unknown Option`. PowerShell unrolls a one-element array returned from an `if` block, so `$trustArgs` held the string `-C`, and splatting a string to a native command doesn't pass it as one argument. The D-197 change shipped this into `Db.AppPoolAccess` and `Db.NightlyJob`; the deploy test hadn't run those steps.

**Lesson:** type the variable, `[string[]]$args = if (...) { @('-C') } else { @() }`, and run every installer step a change touches, not only the ones the feature is about.

## 2026-10-12 -- An intermittent "1 of 2 accounts changed" was a lock timeout of 0

`AccountDeletionTests.DeleteThenUndelete_...` once changed 1 of 2 accounts, then passed on every rerun. Nothing ran beside it: xUnit parallelism is off, no CI run overlapped, and the hosted services don't touch locks or accounts. With `web.app_config.LockTimeoutMinutes = 0` it failed 11 of 15 runs with the same message. `TryAcquireAsync` inserts the lock with `SYSUTCDATETIME()`, then reads it back with a separate `SYSUTCDATETIME()`. At 0 minutes, the lock counts as abandoned whenever the clock ticked between the two statements, so the account is skipped as "being edited". Nothing stopped 0 from being saved.

**Lesson:** a setting that feeds a time window needs a lower bound in the API, not only in the form. When a bulk-result test fails on a count, assert on the skipped list first so the failure says why.

## 2026-10-12 -- Windows PowerShell pipes a JSON array from `Invoke-RestMethod` as one object

In Windows PowerShell 5.1, `Invoke-RestMethod -Uri $api | Where-Object providerType -eq 'SAML'` fails with "The input name 'providerType' cannot be resolved to a property": the parsed JSON array goes down the pipeline as a single object, not one item per element. Assigning it first (`$rows = Invoke-RestMethod ...`) or wrapping the call in parentheses unrolls it.

**Lesson:** in `Deploy/` scripts and lab helpers, write `(Invoke-RestMethod ...) | Where-Object ...`.

## 2026-10-12 -- API tests read the live database at startup

`BlueTrackWebApplicationFactory` set `ConnectionStrings:BlueTrackDb` with `ConfigureAppConfiguration`, which applies only after `Program.cs` has run its top-level code. `AddBlueTrackAuthentication` reads the OIDC row while the host is being built, so in tests that read went to `appsettings.json`'s live `BlueTrack` database. Enabling OIDC on the dev site made `LoginOidc_NotConfigured_ReturnsServiceUnavailable` fail. The factory now also sets it with `builder.UseSetting(...)`, which `Program.cs` sees.

**Lesson:** any setting `Program.cs` reads before `Build()` must be overridden in tests with `UseSetting`, not `ConfigureAppConfiguration`.

## 2026-10-13 -- `.gitignore`'s `Secrets/` hid new source files, and merging a stacked PR closed the next one

- The aPeTemplate rule `Secrets/` ignores every folder named Secrets, including `App/Api/Secrets/`. Its existing files were tracked, so nothing looked wrong; two new files there were never committed, and the tests passed locally while CI failed to build. `.gitignore` now has `!App/Api/Secrets/`. After adding files, check `git status --short --ignored`.
- Merging a PR with `--delete-branch` **closed** the PR stacked on it (based on the deleted branch) instead of retargeting it, and a closed PR's base can't be changed. Recovery: push the old branch back, reopen, `gh pr edit <n> --base main`, delete the branch again. Before merging a stacked PR, retarget the next one to `main` first. A retarget alone doesn't start CI (no `pull_request` event); a push, or closing and reopening the PR, does.

## 2026-10-13 -- IIS keeps Windows sign-in on the connection, so sign-out can't end it

After `POST /api/auth/logout` cleared every BlueTrack cookie, the next `/api/auth/session` on the same keep-alive connection was still authenticated as the Windows user, with no `Authorization` header: IIS ties Windows authentication (NTLM, and Kerberos by default) to the TCP connection. The app can't sign a Windows user out of that connection, only stop treating it as a session: `GetSession` now counts a `WindowsIdentity` only while Windows sign-in is wanted (D-205).

**Lesson:** test sign-out in a real browser against IIS, not with a fresh client per request; Kestrel tests and new connections hide this.

## 2026-10-13 -- First real SSO round trip: three bugs the placeholder tests couldn't see

- **ITfoxtec's ACS needs the form.** `Request.ToGenericHttpRequestAsync(readBodyAsString: true)` leaves `Form` empty, and `Saml2PostBinding.Read` then throws a `NullReferenceException` looking for `SAMLResponse`: a 500 after every SAML sign-in. Use `ToGenericHttpRequestAsync(validate: true)` for the POST binding. A malformed or failing response now returns a 400.
- **Don't load rights on a direct SSO address.** `App.vue` loads rights on every page; with Windows as the default, `/login/saml` called `/api/me`, whose 401 made a browser outside the intranet zone show a Windows prompt over the SSO redirect. The rights store skips `/api/me` on `/login/oidc` and `/login/saml`.
- **Skip blank claims.** Authentik sends `"name": ""` for a user with no full name; BlueTrack stored an empty display name. `CurrentUserResolver.DisplayNameFor` takes the first non-blank of `name`, given name, `preferred_username`, then the identifier.

**Lesson:** an SSO integration isn't proven until a real browser completes a sign-in against the real IdP; metadata and request checks passed while the ACS always failed. Automating the round trip with a lab account (password from the Credential Provider, never printed) found two of these in minutes.

## 2026-10-13 -- `END CATCH` then `THROW` is a syntax error (D-224)

Script 21 first failed in the Migrator with "Incorrect syntax near 'THROW'": the statement before `THROW` must end with a semicolon, and a nested `BEGIN TRY ... END CATCH` inside a `CATCH` block doesn't, so write `END CATCH;` (or `END;`) before a re-raising `THROW;`. A bare `THROW;` after that nested block still re-raises the outer `CATCH`'s error, not the nested one (`DailySnapshotTests` checks it).

## 2026-10-13 -- `<span> {{ t('x') }}</span>` drops the space (D-227)

Converting text to vue-i18n, `<span v-if="n"> ({{ n }} on this page)</span>` became `<span v-if="n"> {{ t('onThisPage', ...) }}</span>`, and a unit test caught "3 selected(1 on this page)". Vue's template compiler removes a whitespace-only text node that is an element's first or last child; before, the space was part of a text node with words in it, so it survived. Same at the end: `{{ t('x') }} </template>`.

**Lesson:** when a converted string had a leading or trailing space inside its element, write it into the expression (`{{ ' ' + t('x') }}`); never move it into the message. `Design_Localization.md` ("Keeping English byte-identical").

## 2026-10-14 -- Msg 7301 also means the CSV has a different number of columns (D-228)

The nightly import failed at Users with `Cannot obtain the required interface ("IID_IColumnsInfo") from OLE DB provider "BULK"` (Msg 7301), the same message as the 2026-09-04 line-ending bug above. This time the line endings were fine: Privilege Cloud had changed the Users export from 8 columns to 10, and `BULK INSERT ... FORMAT = 'CSV'` was loading into an 8-column table. A reproduction with synthetic files showed 7301 whenever the **header row's** column count differs from the target table, even though `FIRSTROW = 2` skips that row. A **data** row with the wrong count gives Msg 7330 ("Cannot fetch a row") instead. The import now reads columns by header name and re-raises both errors with a message naming the file (script 22).

The Data Sources **Test** said every file was fine, because it checked only that each file existed. **Lesson:** a check that a file is usable has to open it. Read at least the header and compare it with what the import needs, from the same list the import uses (`web.cyberark_import_column`), so the two can't drift.

## 2026-10-14 -- `.gitignore` ignores `*.csv`, so new CSV test fixtures never reach CI (D-228)

D-228's import tests passed locally and failed in CI with "could not be opened ... error code 3": the template's `.gitignore` ignores every `*.csv` (so a real CyberArk export can never be committed), and `git add -A` had quietly skipped the 11 synthetic fixtures. **Lesson:** after adding CSV fixtures, check `git ls-files` for them. Synthetic fixtures go under `App/Api.Tests/Fixtures/`, the only path `.gitignore` lets through (`!App/Api.Tests/Fixtures/**/*.csv`); never widen that exception to real data.

## 2026-10-14 -- The installer's `appsettings.<Environment>.json` was never loaded (D-230)

The installer wrote the connection string, `Security:EnableHsts` and `FileAccess:AllowedRoots` to `appsettings.<Environment>.json`, but nothing set `ASPNETCORE_ENVIRONMENT` (not `web.config`, the App Pool or the machine), so under IIS the API always ran as **Production** and loaded only `appsettings.json` and `appsettings.Production.json`. On the dev site the connection worked only because the repo's `appsettings.json` pointed at the same database; HSTS and the allowed folders were silently off, and the Deployment page said "Production". Setting the variable to `Development` isn't a fix: it turns on the dev-only sign-in, DevFakeAuth, OpenAPI and `BlueTrack:DisableNegotiate`. Fix: `appsettings.Site.json`, loaded in every non-Development environment. Lesson: a settings file named after an environment is read only when ASP.NET Core's environment matches; check `IHostEnvironment.EnvironmentName` on the real host, not the installer's answer.

## 2026-10-14 -- The Entitlements export and the Users/Groups exports use different IDs for the same principal (D-232)

D-145 read the unresolved entitlement members' GUIDs and role-style IDs as a separate identifier space nothing else exported. On the real data every one of them was a user or group the Users/Groups exports have, under another ID, with the same name. Check the name before deciding an ID "can't be resolved". In the load, a staging row's new key is captured with `MERGE ... ON 1 = 0 ... OUTPUT inserted.Key, src.LoadId` (unlike `INSERT ... OUTPUT`, `MERGE` can output source columns), not by rejoining on a natural key that a name match can duplicate. Temp-table string columns compared with database columns need `COLLATE DATABASE_DEFAULT`, or a server whose tempdb collation differs fails with a collation conflict.

## 2026-10-14 -- A `<label>` wrapping a `<select>` doesn't match `getByLabel` exactly (D-233)

On the account classification E2E spec, `page.getByLabel('Class', { exact: true }).selectOption(...)` waited until the test timed out: the form's pattern is `<label><span>Class</span> <select>...</select></label>`, and Playwright's label text for that is the whole label's text, options included ("Class Admin Secondary Primary"), so the exact match found nothing (a non-exact `getByLabel('Operator')` only worked as a substring). Use `getByRole('combobox', { name: 'Class', exact: true })`: the select's accessible name is just the label text. Separately, happy-dom (Vitest) rejects an attribute selector with escaped quotes (`button[aria-label="Delete \"x\""]`); find the button by `attributes('aria-label')` instead.

## 2026-10-14 -- An IDENTITY key isn't a safe "sent up to here" watermark (D-234)

For SIEM forwarding, "send every `audit_event` row with a key above the last one sent" would lose rows: IDENTITY values are handed out at insert, not commit, so a transaction holding key 10 can commit after key 11 was read and sent, and 10 is never looked at again (`usp_Link_FeedAccounts` writes audit rows inside the nightly load's long transaction). A settle delay on `OccurredAt` doesn't fix it either, since that's also set at insert.

**Lesson:** to read a table incrementally, add a `ROWVERSION` column and read only rows below `MIN_ACTIVE_ROWVERSION()`; every row there is committed and nothing new can appear below it. Write a parent row and its child rows in one transaction, or the reader can see the parent first. Tested by `SiemForwarderTests.ARowCommittedAfterALaterOneWasWritten_IsNotSkipped` (an open transaction on another connection).

## 2026-10-14 -- A range filter doesn't stop a scan from waiting on locks (D-234)

The SIEM sender reads `audit_event` rows below `MIN_ACTIVE_ROWVERSION()`, so it never needs an uncommitted row; it passed locally but timed out in CI ("Lock request time out period exceeded") with a transaction held open, because on CI's freshly built database the optimizer scanned the clustered index and stopped at the open transaction's locked row. **Lesson:** when a query must not wait on in-flight rows, make it seek past them: force the index the range is on (`WITH (INDEX(...))`) and index every other table it reads by its join key (here `audit_field_change.AuditEventKey`). Don't use `READPAST` where skipping a locked committed row would lose data.

## 2026-10-17 -- One slow E2E attempt became three failures, because it left its data changed

The delete-and-undelete E2E test ("Admin deletes an account ... undeletes it in bulk") failed in CI twice in one evening, each time on all three attempts. The first attempt ran into the default 30-second test timeout; the timeout also cancelled its `finally` clean-up request (`undelete`), so TestAccount01 stayed deleted. Each retry then waited the full 30 seconds for a row the list doesn't show, and failed with "waiting for locator ... TestAccount01". Re-running the run alone passed, which looked like a flake.

**Lesson:** a test that changes shared data and cleans up in `finally` can't rely on that clean-up when the failure is the test's own timeout; a retry then starts from the damaged state and fails for a different reason than the first attempt did. Make such a test repair its starting state first (here `restoreTestAccount`: find TestAccount01 under Deleted: Only and undelete it), and give a long flow its own `test.setTimeout`. When all retries fail, read the first attempt's error, not the last. The repair was checked by leaving the account deleted through the API and running the test.

## 2026-10-18 -- A list page's slow earlier reply overwrote a newer one (the flake behind the "undeletes it in bulk" E2E failure)

After the E2E test was given more time (2026-10-17), the same test still failed once in a full local run, at "Deleted accounts: Only" showing no deleted row, though it passed 8 of 8 on its own. The cause was in the app: `AccountProgressList.vue`'s `load()` runs on every filter, search, sort and page change and assigns the rows when its reply arrives, with nothing to stop an older, slower reply from landing after a newer one. Typing a search and straight away choosing "Only deleted" made two requests; when the search's reply came last, the list showed the search's rows under the Only filter. The other list pages with filters (Targets, Access Groups, Risk Exceptions, Audit Log, Discovered Accounts) had the same shape.

**Lesson:** a flake that vanishes when a test runs alone and reappears under load is worth reading as a race in the app before blaming the host. Any page that refetches on input needs to ignore replies to requests that are no longer the newest: `useLatestRequest` (`App/Web/src/composables/`) gives each load a number, and the page drops the reply, the error and the loading flag of any but the newest. The unit test holds one reply back and releases it last; it fails without the guard.

## 2026-10-19 -- Reading the same Vault two ways: REST and the EVD agree on keys, differ in what they hide (D-248)

Found by pulling the lab PVWA's REST API and the EVD database for the same Vault and comparing row by row (a throwaway test fed the captured REST JSON through the mapper and compared with `CyberArkSH`):

- **Keys line up, so staging can be filled in the EVD's shape.** A REST account id `59_3` is `SafeNumber_FileId`, the EVD's `CAFSafeID` and `CAFFileID`; REST user and group ids are the EVD's `CAUUserID` and `CAGGroupID`; timestamps are UTC in both.
- **A group's member list names a nested group exactly as it names a user**, with no type. The EVD flags those rows `CAGMMemberIsGroup = YES`. Users and groups share one id space, so a member whose id is a group's is a group. The first mapping wrote `NO` for all and would have treated three directory groups as users.
- **Visibility differs.** PVWA returns only the Safes (and so accounts, members, users) the service user can see: 40 of 57 Safes here, the 17 internal Vault Safes among those hidden. The EVD sees everything. Compare counts with the last good pull, never with a fixed number.
- **The EVD's retention columns are defaults, not the Safe's setting**: `CASYearlyVersions` is 0 and the days column 7 even for a Safe that keeps 5 versions; REST says versions or days, the other null.
- **The REST user list has no email**; each user's details do. The permissions are 22 named booleans, and the ambiguous ones (`addAccounts` and `updateAccountProperties` both matched two EVD columns in the data) were settled by what they mean, then checked on 88 members.
- **The app's database account can't TRUNCATE** (it has no ALTER, `Database/Manual/02`): the staging write that runs inside the API uses `DELETE`; only the SQL Agent job's procedures truncate.
- **Tests that put `web.cyberark_source_config` back with `INSERT ... SELECT *` from `OPENJSON ... WITH (...)` break whenever a column is added**: they now name the columns, so a later column needs adding to the list in `EtlRunLogTests`, `DailySnapshotTests` and `CyberArkSourcesControllerTests`.

## 2026-10-19 -- First live use of Self-Hosted Direct: three things the fake and the captured data hid (D-249)

- **`Users?ExtendedDetails=true` and `Users` disagree on this PVWA**: the extended list leaves out the built-in `Master` user (id 0) while both report `Total` 44, so a strict "list shorter than Total" check failed every pull. A spike that only printed the extended list's count (43) hid it. Read the plain list, and treat a leftover difference as a warning. Master's `Users/0/` details call returns a 500, so built-in and component users aren't asked for details.
- **CyberArk CP refuses an empty Folder** (`APPPR502E`), but the credential form let it be saved blank. The first CP lookup in this project always had a folder typed in. CP and CCP now send `Root`.
- **A test that drives a provider with a stub never sees the real SDK's input rules.** The CCP stub test now checks the URL it sends, and `SecretQuery.WithCyberArkFolder` has its own unit test, but the CP SDK call itself is only checked live.

## 2026-10-19 -- A Vue test passed alone and failed in the file: the page edited the fixture it was given (D-251)

A page test returned the same fixture object from every mocked fetch (`jsonResponse(group)`), and the page, which edits the object it loads (`v-model`, a `watch` that writes back), mutated that shared fixture. The next test then loaded the already-edited object: "Found On Target" came back empty only when the whole file ran, and a Notifications select that should have reverted after a refused change looked as if it hadn't. Hand each load a copy (`jsonResponse({ ...group })`, `types.map(t => ({ ...t }))`). Also: in jsdom an `<option>` with no `value` attribute reports its text as its value, so check `selectedIndex` for a "none" option; and `Combobox` has its own polite `role="status"` live region, so a test or a page that looks for "the" status paragraph needs its own class.

## 2026-10-19 -- A UI change that adds a confirmation or a message breaks the E2E specs that click through it (D-251)

Adding a confirm dialog to Revoke, Make active and Ignore, and a status line after Extend, passed every Vitest test and failed five Playwright specs on CI: a click that now opens a dialog times out waiting for its effect, `getByText(date)` found the new status line as well as the detail, `getByText('Revoked')` matched "The exception was revoked." (case-insensitive substring), and a button whose accessible name gained a row label no longer matched `{ name: 'Link', exact: true }`. Before pushing a UI change, run the specs that touch the page (`npx playwright test tests/<file>.spec.js -g "<title>"` in `App/E2E`, 20 seconds for a few tests), not only Vitest. Use `confirmDelete(page, label)` from `tests/confirmDialog.js` for a new confirm, and a role or tag (`dd`, `[role=status]`) rather than bare text for a value that now appears twice.

## 2026-10-21 -- An LDAP bind credential from CyberArk failed with the right password

AD Account Discovery with an explicit bind (a CyberArk CP credential) failed with "The user name or password is incorrect", although the credential's own Test passed. The Vault object's user name was `Automation_Admin_SaaS`, but AD cuts the logon name (sAMAccountName) at 20 characters, so the account is `Automation_Admin_Saa`; its UPN is `Automation_Admin_SaaS@Company.com`. A Negotiate bind accepted the 20-character name and the UPN, and refused the long name. The credential Test only fetches from the Vault, so it can't catch this. For a bind credential, the Vault object's user name must be the sAMAccountName or the UPN. Since D-274 BlueTrack builds the UPN from the account's `LogonDomain` (a DNS name), so the long name works. Two CP SDK traps found while building it: setting `RequiredProperties` makes the CP return only those properties, with `UserName` and `Address` empty; and `GetAttribute` throws for a property the account doesn't have, so read `PasswordProperties` instead.

## 2026-10-21 -- `Install-BlueTrack.ps1 -Force` recreated the app pool and dropped its gMSA identity

A redeploy run with `-Force` (to get past a step's "already exists") failed only its smoke test: "The App Pool account can't use the SP certificate's private key". `-Force` also reaches `Iis.AppPool`, where `New-BlueTrackAppPool` deletes and recreates an existing pool with the default `ApplicationPoolIdentity`, so the site lost its gMSA identity, and `Db.AppPoolAccess` then granted a SQL login to `IIS APPPOOL\BlueTrack-AppPool`. Fixed by setting the pool back to the gMSA (IIS keeps earlier `applicationHost.config` copies in `C:\inetpub\history`, which showed the old `processModel`). Don't pass `-Force` for a redeploy over a site with a custom App Pool identity.

## 2026-10-21 -- `| Select-Object -First 1` on a native command left a failing `$LASTEXITCODE` (D-295)

`$x = (& sqlcmd ... | Select-Object -First 1); if ($LASTEXITCODE -ne 0) { throw }` threw although the query worked: `Select-Object -First 1` stops the pipeline once it has its item, which stops `sqlcmd` early and leaves a non-zero exit code. Collect the output first (`$output = @(& sqlcmd ...)`), check `$LASTEXITCODE`, then take the first line. Seen in `Install-BlueTrackSqlServerAudit`.

## 2026-10-21 -- `powershell -File script.ps1 -Flag $false` passes the text "$false" to a `[bool]` parameter

Running `Install-BlueTrack.ps1 -InstallSqlServerAudit $false` through `powershell -File` failed parameter binding ("Cannot convert value System.String to type System.Boolean"): with `-File`, every argument is a string. Use a small wrapper script that calls the installer with `& .\Deploy\Install-BlueTrack.ps1 ... -InstallSqlServerAudit $false`, or `-Command`. Nothing ran, since binding failed first.

## 2026-10-21 -- Live Playwright checks: `page.request` didn't trust the lab CA that Chromium did

Against the deployed dev site, `page.request.get(...)` failed with "unable to verify the first certificate" while the browser pages loaded fine: Playwright's request client runs in Node, which doesn't use the Windows certificate store the browser trusts. In `App/E2E/live`, call the API from inside the page (`page.evaluate(() => fetch(...))`). Windows sign-in needs `--auth-server-allowlist=<host>` in the browser's launch arguments.


## 2026-10-22 -- secedit lists a domain account by its bare name, so a SID or UPN check missed it (D-295)

`Db.SqlServerAudit` checked whether the SQL Server account already held "Generate security audits" by looking for `*<SID>` or the account as SQL reports it (`MSSQL_Service@Company.com`) in `secedit /export`. After a grant, secedit wrote it back as `MSSQL_Service`, so every re-run said "Granted" again and wrongly flagged a SQL Server restart. Compare SIDs: translate each listed name to its SID (`NTAccount.Translate`) before matching.

## 2026-11-04 -- Background services in an IIS-hosted API stop when the app pool goes idle (D-332)

The dev site's 01:30 Self-Hosted Direct pull hadn't run for two weeks, and the 02:00 Import failed every night with "pull more than 20 hours old". The pull is an ASP.NET Core `BackgroundService`, and IIS's default idle time-out (20 minutes) shut the worker process down overnight: the System log showed WAS event 5186 ("shutdown due to inactivity") every 20 minutes. `startMode=AlwaysRunning` on its own only starts an empty worker process; the app isn't loaded until a request arrives unless the Application has `preloadEnabled` and IIS Application Initialization (`Web-AppInit`) is installed. Anything scheduled inside the API (pull, AD discovery, data feeds, notifications) needs all three: AlwaysRunning, `idleTimeout` 0 and preload. Check with `appcmd list apppool <pool> /text:*` and `appcmd list app "<site>/BlueTrack" /text:preloadEnabled`.

## 2026-11-05 -- A monitoring query waited behind the very thing it was watching (D-337)

`dbo.usp_Get_EtlSessionActivity` reports what a running load's SQL session waits on. In a test that held a lock in `etl_run_log` to block a session, the procedure itself read `etl_run_log` with the default READ COMMITTED, so it queued behind the same lock and reported the session only after the blocker had gone: a lock wait looked like a 17-second page latch with no blocker. A query that reports on a run must never wait on that run: read its log tables `WITH (NOLOCK)` (the Load writes `etl_run_step` inside its own transaction, so the app reads that table the same way), and test the blocked case with the lock on a different table, as a real stuck load would be.

## 2026-11-05 -- SQL Server 2025 refuses the session views without VIEW SERVER STATE (D-337)

The procedure was first written expecting a caller without VIEW SERVER STATE to get only its own rows from `sys.dm_exec_sessions` and `sys.dm_exec_requests`. On SQL Server 2025 (17.0) the query failed instead, with error 371 naming `VIEW SERVER PERFORMANCE STATE`. A procedure that should degrade quietly has to check `HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER STATE')` first and not touch the views without it. Inside a certificate-signed procedure that check returns 1 when the certificate's login holds the permission (tested with a login that holds nothing at server level).

## 2026-11-05 -- A list that wrote its search box to the address on every keystroke reloaded itself

Accounts wrote each keystroke to the address with `router.replace`, and treated an address change it didn't expect as Back/Forward (put the address back into the controls and reload). Typing quickly, the replace for an earlier keystroke landed after a later one; the page saw an address that differed from the box, took it for Back/Forward, put the older text back and reloaded: the user saw the whole page refresh and lose characters. Write typed boxes to the address only after the typing pause (with the search itself), and remember the last address the page wrote so its own late write is never taken for navigation. Then settle a pending pause when the user leaves (`onBeforeRouteLeave`, not unmount): a pause ending while a navigation is under way writes the list's address and cancels the navigation (an E2E clicking Bulk edit right after typing caught it).

## 2026-11-12 -- A 500-row page asked SQL Server for a 98 MB memory grant (D-355)

Reports > DNA Accounts sorted and paged `web.dna_account` with every column in the `SELECT` (about 30 NVARCHAR columns up to 2,000 wide). SQL Server sizes a sort's memory grant from the declared widths of what it carries, not the data: on 5,083 rows it granted 98 MB and used 3 MB, on a customer server whose SQL Server already had little memory. Sort and page the keys (plus the sort columns) in a derived table, then join back for the page's wide columns; the grant fell to 6 MB, same rows, same speed. Look at `max_grant_kb` in `sys.dm_exec_query_stats` (or `Get-BlueTrackResourceUsage.ps1`) for any list over a wide table.

## 2026-11-12 -- A number box's v-model sent a number to a text field, so the rule was refused

Progress Rules and DNA tracking rules show a condition's value in a text box, a Yes/No list, or a number box for a number of days, all bound with `v-model` to the same `value`. Vue's `v-model` on `<input type="number">` makes the value a **number** (as `.number` would), and the API's `Value` is a `string`: System.Text.Json refuses a number for a string, so saving or testing the rule failed. It looked like the box "remembered" the earlier field, because a value typed into a text box and carried into the days box stayed text and saved. Send such values as text (`String(value)`), or give the API a numeric property; and clear the value when a condition's field changes to another kind of box.

## 2026-11-18 -- A pull that never starts leaves no trace (D-361 to D-367)

A customer's nightly pull stopped for four nights after their worker's 29-hour recycle; the only sign was the 02:00 Import failing with "pull more than 20 hours old", and they couldn't find logs because the API logs nothing below Warning where an admin can read it. D-332's settings (AlwaysRunning, idle time-out 0, preload, `Web-AppInit`) brought the dev site back after every recycle, so the cause on their server is still open. Lesson: anything the API schedules needs its own evidence of not running, not just of failing. Now there is `web.api_run` (API starts, gaps), the scheduler's last check on Data Sources, the missed-pull health check and email, and an Import error that says the API starts the pull. `User_Docs/Admin_OperationsGuide.md`, "A Nightly Pull Didn't Run", is the checklist.

## 2026-11-18 -- Reads divided by rows equals the table's page count: a scan per row (D-368, D-369)

The customer's report showed 8.26 million reads for 16,524 accounts in the Load's pivot, and 3.96 million for 14,323 in the pull's clean-up. Divide reads by rows: about 500 and 276 pages, the size of the joined staging table. So SQL Server scanned it once per row (a nested loop with nothing to seek), most likely with a plan compiled while staging was nearly empty. Locally the same queries got a hash join and were cheap, which hid it; forcing `OPTION (LOOP JOIN)` reproduced it (16 million reads, 85 s). Give staging tables an index on the columns they're joined on, even if today's plan doesn't need it.

## 2026-12-01 -- Test runs wrote into the dev host's real Application log (D-377)

The API's test hosts are the real Program, so D-374's event-log settings applied to them too: a CI run on the shared dev host added about 130 "BlueTrack API started" lines and test pulls' outcomes to the Windows Application log within a minute, among the dev site's own lines, which made the site's log unreadable when checking a deploy. Anything an installed site writes outside its own database (the event log, files, email) also happens in every test host unless the environment turns it off; here Development drops the EventLog provider.

## 2026-12-16 -- An app pool that doesn't load its profile keeps Data Protection keys only in memory (D-381)

ASP.NET Core keeps its Data Protection keys in the user profile, or for an IIS app pool in the registry, and if neither is available it uses an "ephemeral key repository" and logs a warning at each start. The installer leaves `loadUserProfile` off, so at the customer every recycle signed everyone out. Configure key storage explicitly (here the database, with DPAPI for the machine) rather than relying on where the framework finds room; search the start-up log for "ephemeral" after a deploy.

## 2026-12-16 -- A setting the save copies field by field was never stored (D-379)

D-327 added `IncludeBuiltInSafes` to the settings model, the page, the repository and the pull, and its tests passed, but `CyberArkSourceValidation.Normalize` builds a new settings object field by field and didn't copy it, so every save stored false. No test saved the setting and read it back. When a save goes through a copy like `Normalize`, test that every property survives it; a reflection test over all properties catches the next one too.

## 2026-12-16 -- Preload doesn't start the API when Anonymous is off or Require SSL is on (D-378)

A customer's API stayed down after each IIS recycle although the pool was AlwaysRunning, preload was on and Application Initialization was installed. On the dev site, turning Anonymous Authentication off, or Require SSL on, for `/BlueTrack` did the same: preload's warm-up request is anonymous and not over SSL, so IIS rejects it before it reaches the API (inferred; not in Microsoft's documentation). An anonymous request then gets a 401 and doesn't load the API either; a request with Windows sign-in over HTTPS does, even as SYSTEM. When "keep it loaded" settings all look right, check the authentication and SSL settings of the application they're meant to load.

## 2026-12-18 -- Get-ScheduledTaskInfo reported the minutes as the seconds (D-417)

On the dev host (Windows Server 2019, build 17763), `Get-ScheduledTaskInfo` gave LastRunTime 22:45:45 for a run that the Task Scheduler history logged at 22:45:01, and NextRunTime 22:50:50 for a run due at 22:50:00: the seconds were always the minutes. The COM API (`New-Object -ComObject Schedule.Service`, then `GetFolder(...).GetTask(...).LastRunTime`) gave the logged times. The installer's keep-alive check compared the wrong time with the time it registered the task, and warned about a run that had worked. Don't compare task times from `Get-ScheduledTaskInfo` to the second; when a time looks wrong, check it against the Microsoft-Windows-TaskScheduler/Operational log.

## 2026-12-21 -- Vitest "failed to find the runner" on every file was the drive letter's case

`npx vitest run` in `App/Web` failed all 126 files with "Vitest failed to find the runner" at `src/test/setup.js`, and `npm ci` changed nothing. It was run from a shell whose working directory was `c:\Code\...` (lowercase drive letter). The same command from `C:\Code\BlueTrack\App\Web` (PowerShell `Set-Location 'C:\...'`) passed, so the drive letter's case is the trigger; the likely mechanism (two copies of `vitest` loaded under the two spellings) wasn't confirmed. Before reinstalling packages for that error, check the drive letter of the working directory. (PowerShell's `*>` writes UTF-16; use `*>&1 | Out-File -Encoding utf8` for a log other tools read.)
