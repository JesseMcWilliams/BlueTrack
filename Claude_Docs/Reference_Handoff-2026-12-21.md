# BlueTrack: Handoff, 2026-12-21

> **Stage: Reference (point-in-time snapshot).** Written on 2026-12-21 for whoever picks the project up next (a person or another Claude session). Supersedes `Archive_Reference_Handoff-2026-12-19.md`, which, with the earlier `Archive_Reference_Handoff-*.md` files, stays the record of what came before.

## 1. Where things stand

- **Released: v1.5.6** (2026-12-18). No release since. Release numbers go up by 0.0.1 only; the next is **1.5.7**. Ask before making one.
- **Unreleased on `main`:** D-417 to D-434 (PRs #377 to #394): the installer's keep-alive check and the feature gaps plan's **steps 1 to 11**. `User_Docs/Release_Notes.md` (Unreleased) lists them; its Upgrading section names scripts 93 to 100 and what changes on upgrade: the Auditor role gains read access, the health endpoint is on, the new notification types are off, every role keeps seeing all data, and existing API keys keep their rights.
- **Dev site:** still **1.5.6** as far as this session knows: nothing was deployed on 2026-12-19 to 2026-12-21, and the site wasn't checked. Notifications SMTP is not configured there.
- **Updated 2026-12-22:** steps 12 (D-435, PR #396), 13a (D-436, PR #397), 13b (D-437, owner emails), 14 (D-438, D-439, dashboard filters, comparison and breakdown), 15 (D-440, D-441, saved views and the column chooser, scripts 104 and 105), 16 (D-442, a record's History, script 106), 17 (D-443, program goals, script 107) and 18 (D-444, scheduled reports, script 108; D-445, retry back-off, script 109) were built after this snapshot; the Unreleased notes name scripts 93 to 109. **Next: steps 19 and 20 wait on a Privilege Cloud lab tenant and the customer's answers.**
- **Counters (2026-12-22):** decision register last **D-445**, next **D-446**. Database scripts last **`109`**, next **`110`** (three digits from now on; the Migrator runs scripts by number, D-433). Test seeds last `08`. Manual scripts last `10`.
- **`main` is the only branch**, locally and on GitHub. No open PRs. Merge with `gh pr merge N --merge --delete-branch`.
- **Tests:** API 1,809, Vitest 1,144, E2E 117, all passing. The dependency check was last run for 1.5.6 (no packages were added since: the webhook channel uses plain `HttpClient`).

## 2. What happened on 2026-12-21

| PR | Piece | Decisions |
|---|---|---|
| #386 | Plan step 6: Risk Exception approvals, 0 to 3 (default 1); Pending and Rejected; editable until approved (edits clear approvals); the Approval Worklist lists what waits for *your* approval. | D-426 |
| #387 | Plan step 7: reminders before the review date (30, 7, 1 days by default) and the action at expiry (*Notify only* by default, or reject after a grace period and set linked accounts' status). | D-427 |
| #388 | Plan step 8: per-key API permissions, read-only by default for a new key (option C); existing keys keep their rights until edited. | D-428 |
| #389 | Plan step 9: scoping by Safe membership with SQL Server row-level security (`web.SafeScopePolicy`); a role's **Data this role sees**; every existing role keeps All data; the Auditor reads everything. | D-429 |
| #390 | Plan step 10a: eight notification types (DataFeedFailed, BackupFailed, AdDiscoveryFailed, RiskExceptionRequested/Decided/Edited, RemediationOverdue, SafeAccessPolicyFailing). | D-430 |
| #391 | Plan step 10b: a notification recipient can be limited to chosen Applications: only the Application-related emails, with only their rows; no system emails. | D-431 |
| #392 | Plan step 10c: webhooks: Microsoft Teams (Workflows webhook, Adaptive Card 1.2), Slack (incoming webhook) or JSON, each with its own types; the URL is a stored credential's password. Formats checked against Microsoft's and Slack's docs on 2026-12-21. | D-432 |
| #393 | The Migrator orders scripts by number (DbUp's default sorted names as text, so `100_` would have run before `11_`). Only the sorter changed; the journal still matches exact names. Checked with a throwaway script 100 on an upgrade and a fresh install. | D-433 |
| #394 | Plan step 11: anonymous `GET /api/health` (Healthy 200 / Unhealthy 503, on by default); a Scheduled Backup check (failed, or none for 25 hours); BackupMissing email; **Verify each scheduled backup** (RESTORE VERIFYONLY, off). | D-434 |

## 3. Next: the feature gaps plan, step 12

`Planning_Feature-Gaps.md` (D-418) has the order, each item's design and a Status column. **Steps 1 to 11 are done. Step 12, a schedule per data feed (item 19), is next:** each feed gets its own time (or times, or an interval), and `DataFeedRunTime` stays the default for feeds without one. Ask the user its open choices first (the project's rule: ask, don't assume). After it: owners from the directory (13), dashboard filters (14), saved views (15), record history (16), goals and forecast (17), scheduled reports (18), the source pages, Privilege Cloud Direct and Bulk Onboarding (19, blocked: a lab tenant and the customer's answer), Safe Access Policy combining (20, blocked: the customer's example).

**Follow-ups of step 9, not yet built** (listed in the plan under item 3): scope Pending Accounts, Discovered Accounts, Targets and Access Groups, DNA reports, Trends and the Audit Log; read-only settings pages for the Auditor; whether an API key can be scoped (a scoped key sees nothing today); matching OIDC/SAML users by UPN; scheduled reports running with the subscriber's scope.

## 4. Open items

The backlog (`Planning_Backlog.md`) has the full list. Items 1 to 6 are carried from the 2026-12-19 handoff and weren't rechecked.

1. **Built, but not tried against the real thing (2026-12-21):** webhooks to a real Teams channel and a real Slack channel (the Teams maximum card version and both vendors' exact success codes aren't in their docs: 1.2 and any 2xx are used); `/api/health` behind a real load balancer, and with SQL Server stopped (should answer 503; the test could only make the endpoint's own read fail, because the test host needs the database to start); RESTORE VERIFYONLY on the customer's backup size.
2. **Waiting on the customer:** Safe Access Policy combining needs their example Safe.
3. **Questions for the customer, drafted 2026-12-16, not sent** (the user sends them): their version; the example Safe and whether every matching policy should apply; what "unlink from Application" means; what a Bulk Onboarding Template import should do; for discovery by OU, which OUs, object types and counts. Also from 2026-12-09: Anonymous Authentication and SSL Settings on the `/BlueTrack` application. (Anonymous Authentication matters more now: `/api/health` needs it on, which the installer sets.)
4. **After 1.5.6 reaches the customer:** whether the "CPM activity not read (302)" warnings stop (D-380); their worker memory with D-376; what Database Usage (D-392) shows and which retention values they set (D-393).
5. **Flaky tests, cause unknown:** `NotificationChecksTests.AuditChainBroken_...` (once in CI, D-400) and `AdAccountDiscoveryMultiDomainTests` (once locally). Neither failed on 2026-12-21. If one fails, read its message before rerunning.
6. **Build server housekeeping:** the Vault's `stats.log` and the shared C: drive (29 GB free on 2026-12-18).

## 5. Conventions that are easy to get wrong

All are in `CLAUDE.md` or the docs it links; the archived handoffs' lists still apply. New or confirmed on 2026-12-21:

- **Working rule:** after each coding step, without asking: full tests, commit, push, PR, merge once CI passes (`gh pr checks N --watch --interval 30` after `test` is listed; `gh pr merge N --merge --delete-branch`), then `git checkout main && git pull && git fetch --prune`. Don't run local E2E while CI runs. Still ask before a release, a deploy, or a message to a customer.
- **Database scripts are now three digits** (`104_BlueTrack_*.sql` next, 2026-12-22). Don't pad with zeros: the journal knows each script by its exact name.
- **i18n coverage test** (`src/i18n/keyCoverage.test.js`): no keys built at run time (`` t(`a.${x}`) `` fails: map each value to a literal `t('a.b')`), no `{` or `}` in a message (vue-i18n reads them as placeholders), and no three-form plurals.
- **Vitest and `<select>` with numeric `:value`:** `setValue(3)` leaves the model unset; use `option.setSelected()`.
- **Integration tests with a broken database:** the test host needs the real database to start, so replace one repository (e.g. `AppConfigRepository` with an unreachable connection factory), not `IDbConnectionFactory`.
- **Notifications:** a result goes to webhooks only when it is for the type's whole audience (`Recipients` null, or `ToWebhooks`); emails to particular people never are. A limited recipient's copy has DedupKey `<base>|recipient:<key>`, a webhook post `<base>|webhook:<key>`; code that asks "was this named?" matches `<base>|%`.
- **Row-level security (D-429):** background runners must call `DataScope.Clear()`; an endpoint that must see all data goes in `SafeScopeResolver.AllDataPermissions`.
- **Line endings:** the working copy is CRLF. Edit with Python that keeps CRLF or the Edit tool. (`sed -i` writes LF; git normalises it, so it's harmless but noisy.)
- **Git Bash** rewrites `/api/...` arguments: `export MSYS_NO_PATHCONV=1`. Public repository: no customer or lab data in tracked files.

## 6. How to work here (commands)

| Task | Command |
|---|---|
| API tests | `dotnet build App/Api.Tests -v q -nologo`, then `dotnet test App/Api.Tests --no-build` (one class: `--filter "FullyQualifiedName~Name"`) against `BlueTrackTest_Local`; rebuild it with `powershell.exe -NoProfile -ExecutionPolicy Bypass -File Tools/Reset-BlueTrackLocalTestDb.ps1` after a new script. Redirect output to a file and read the summary. |
| Web tests | From PowerShell with `Set-Location 'C:\Code\BlueTrack\App\Web'` (an upper-case drive letter, or Vitest can't find its runner): `npm run test`, or `npx vitest run <file>`. |
| E2E | `npm test` in `App/E2E` (not while CI runs: check `gh run list --limit 1`). |
| Live checks of dev | In `App/E2E`, with `BLUETRACK_LIVE_URL` set: `npm run test:live`. |
| Dependency check | `powershell -NoProfile -ExecutionPolicy Bypass -File Tools/Test-BlueTrackDependencies.ps1` |
| Deploy to the dev site (ask first) | From a clean, up-to-date `main`: `powershell -NoProfile -ExecutionPolicy Bypass -File Deploy/Install-BlueTrack.ps1 -ConfigFile Deploy/State/answers.BlueTrack.json`. |
| Release (ask first) | `Tools/New-BlueTrackRelease.ps1 -Version 1.5.7 -Push`, merge the PR after CI, then `-Version 1.5.7 -Tag -Push`. |

## 7. Where to look

- **The plan being built:** `Claude_Docs/Planning_Feature-Gaps.md` (D-418).
- Exception approvals and expiry (D-426, D-427): `Design_Risk-Exception-Tracking.md`.
- API key permissions (D-428): `Design_API-Access.md`, `App/Api/ApiAccess/ApiAccessRules.cs`.
- Scoping by Safe (D-429): `Design_Authorization-Model.md`; `Database/96_BlueTrack_SafeScoping.sql`, `App/Api/Auth/SafeScopeResolver.cs`, `App/Api/Data/DataScope.cs`.
- Notifications (D-430 to D-432): `Design_Notifications.md`; `App/Api/Notifications/` (`RunFailedChecks.cs`, `RiskExceptionEventChecks.cs`, `DigestChecks.cs`, `ApplicationRecipients.cs`, `Webhooks/`), `NotificationCheckBackgroundService.DeliverAsync`.
- Script order (D-433): `App/Migrator/NumberedScriptOrder.cs`.
- Monitoring (D-434): `Design_Admin-Deployment-Management.md` (3.2, 3.5, 3.7); `App/Api/Controllers/HealthController.cs`, `App/Api/Backups/ScheduledBackupStatus.cs`, `App/Api/HealthChecks/ScheduledBackupHealthCheck.cs`.
- Rules and folder map: `CLAUDE.md`. Architecture: `Design_Architecture.md`. Packages: `Design_Dependencies-And-External-Integrations.md`.
